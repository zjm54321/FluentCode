using System;
using System.Threading.Tasks;
using FluentCode.Services.Appearance;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode.Pages.OpenCode;

internal sealed class OpenCodeAutomationEditorDialog
{
    private ContentDialog? _dialog;
    internal void Hide() => _dialog?.Hide();

    internal async Task ShowAsync(XamlRoot root, OpenCodeAutomationForm initial, OpenCodeAutomationInfo? original,
        Func<OpenCodeAutomationForm, Task<string?>> save)
    {
        if (_dialog is not null) return;
        var edit = original is not null;
        var body = new StackPanel { Spacing = 12, MinWidth = 320, MaxWidth = 640 };
        TextBox Input(string label, string value, string hint = "", bool multiline = false)
        {
            var input = new TextBox { Header = label, Text = value, PlaceholderText = hint, AcceptsReturn = multiline,
                TextWrapping = TextWrapping.Wrap, MinHeight = multiline ? 140 : 0 };
            AutomationProperties.SetAutomationId(input, "OpenCodeAutomationEditor." + label);
            body.Children.Add(input); return input;
        }
        ComboBox Choice(string label, string[] names, string[] values, string selected)
        {
            var combo = new ComboBox { Header = label, HorizontalAlignment = HorizontalAlignment.Stretch };
            for (var i = 0; i < names.Length; i++) combo.Items.Add(new ComboBoxItem { Content = names[i], Tag = values[i] });
            combo.SelectedIndex = Math.Max(0, Array.IndexOf(values, selected));
            AutomationProperties.SetAutomationId(combo, "OpenCodeAutomationEditor." + label);
            body.Children.Add(combo); return combo;
        }
        var name = Input("名称", initial.Name);
        var directory = Input("目录", initial.Directory, "默认使用当前会话或主页目录");
        var session = Input("关联会话 (sessionID)", initial.SessionId, "可选会话 ID");
        directory.IsReadOnly = session.IsReadOnly = edit;
        var isEvent = initial.TriggerType == "event";
        var trigger = Choice("触发方式", isEvent ? new[] { "MCP 事件（只读）" } : new[] { "一次性时间", "固定间隔", "Cron 表达式" },
            isEvent ? new[] { "event" } : new[] { "at", "every", "cron" }, initial.TriggerType);
        trigger.IsEnabled = !isEvent;
        var triggerValue = Input("触发参数", isEvent ? OpenCodeAutomationPresentation.Trigger(original!.Trigger, original.Tz)
            : initial.TriggerValue, "in 10 minutes / 10 minutes / 0 * * * *");
        triggerValue.IsReadOnly = isEvent;
        var timezone = Input("时区 (tz)", initial.TimeZone, "可选，例如 Asia/Shanghai");
        timezone.IsReadOnly = isEvent;
        var action = Choice("动作类型", new[] { "提示词", "Code Mode", "Shell" }, new[] { "prompt", "code", "shell" }, initial.ActionType);
        var text = Input("动作内容", initial.ActionText, "提示词 / JavaScript / Shell 命令", multiline: true);
        var target = Input("目标会话", initial.TargetSessionId, "提示词必须指定目标会话或子智能体");
        var subagent = Input("子智能体", initial.TargetSubagent);
        var model = Input("模型", initial.TargetModel, "可选 provider/model#variant");
        var args = Input("JSON args", initial.ArgsJson, "可选，例如 {\"count\":1}", multiline: true);
        void DynamicInputs()
        {
            var kind = (action.SelectedItem as ComboBoxItem)?.Tag as string;
            target.Visibility = subagent.Visibility = model.Visibility = kind == "prompt" ? Visibility.Visible : Visibility.Collapsed;
            args.Visibility = kind == "code" ? Visibility.Visible : Visibility.Collapsed;
            text.Header = kind == "code" ? "JavaScript 脚本" : kind == "shell" ? "Shell 命令" : "提示词";
            if (kind == "prompt") text.ClearValue(Control.FontFamilyProperty);
            else AppFonts.Apply(text, AppFontSlot.Monospace);
        }
        action.SelectionChanged += (_, _) => DynamicInputs();
        DynamicInputs();
        var timeout = Input("超时 (timeout)", initial.Timeout, "可选，例如 10 minutes；编辑时留空即清除");
        var expires = Input("过期时间 (expires)", initial.Expires, "可选，ISO 日期时间或 in 8 hours；留空即清除");
        var reset = new CheckBox { Content = "重置已保存 state", Visibility = edit ? Visibility.Visible : Visibility.Collapsed };
        body.Children.Add(reset);
        var validation = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Error, IsOpen = false };
        body.Children.Add(validation);
        var dialog = _dialog = ThemeResources.CreateDialog(root);
        dialog.Title = edit ? "编辑自动化（保留历史与状态）" : "新建自动化";
        dialog.Content = new ScrollViewer { Content = body, MaxHeight = 600, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        dialog.PrimaryButtonText = edit ? "保存修改" : "创建";
        dialog.CloseButtonText = "取消";
        dialog.DefaultButton = ContentDialogButton.None;
        dialog.PrimaryButtonClick += async (sender, e) =>
        {
            var deferral = e.GetDeferral();
            e.Cancel = true;
            dialog.IsPrimaryButtonEnabled = false;
            foreach (var control in body.Children) if (control is Control input) input.IsEnabled = false;
            try
            {
                var form = initial with
                {
                    Name = name.Text, Directory = directory.Text, SessionId = session.Text,
                    TriggerType = (string)((ComboBoxItem)trigger.SelectedItem).Tag, TriggerValue = triggerValue.Text, TimeZone = timezone.Text,
                    ActionType = (string)((ComboBoxItem)action.SelectedItem).Tag, ActionText = text.Text,
                    TargetSessionId = target.Text, TargetSubagent = subagent.Text, TargetModel = model.Text, ArgsJson = args.Text,
                    Timeout = timeout.Text, Expires = expires.Text, ResetState = reset.IsChecked == true,
                };
                var valid = edit ? OpenCodeAutomationPresentation.TryUpdate(form, original!, out _, out var error)
                    : OpenCodeAutomationPresentation.TryCreate(form, out _, out error);
                if (valid) error = await save(form);
                validation.Message = error;
                validation.IsOpen = error is not null;
                e.Cancel = error is not null;
            }
            catch (Exception error) { validation.Message = OpenCodeAutomationPresentation.Failure(error); validation.IsOpen = true; }
            finally
            {
                foreach (var control in body.Children) if (control is Control input) input.IsEnabled = true;
                trigger.IsEnabled = !isEvent;
                dialog.IsPrimaryButtonEnabled = true; deferral.Complete();
            }
        };
        using var airspace = NativeUiAirspace.Begin(root.Content);
        try { await dialog.ShowAsync(); }
        finally { _dialog = null; }
    }
}
