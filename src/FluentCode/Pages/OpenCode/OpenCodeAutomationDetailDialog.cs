using System;
using System.Threading.Tasks;
using FluentCode.Services.Appearance;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;

namespace FluentCode.Pages.OpenCode;

/// <summary>Unified lightweight Fluent detail dialog shared by the left sidebar and Home automations list.</summary>
internal sealed class OpenCodeAutomationDetailDialog
{
    private ContentDialog? _dialog;
    internal void Hide() => _dialog?.Hide();

    internal async Task<OpenCodeAutomationOperation?> ShowAsync(XamlRoot root, OpenCodeAutomationInfo item, bool busy)
    {
        if (_dialog is not null) return null;
        OpenCodeAutomationOperation? chosen = null;
        var dialog = _dialog = ThemeResources.CreateDialog(root);
        dialog.CloseButtonText = "关闭";
        dialog.DefaultButton = ContentDialogButton.Close;

        // Title header with compact theme-native status pill.
        var titleRow = new Grid { ColumnSpacing = 10 };
        titleRow.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        titleRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var titleText = new TextBlock
        {
            Text = item.Name,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Style = OpenCodeInteractionUi.TryStyle("SubtitleTextBlockStyle"),
        };
        titleRow.Children.Add(titleText);
        var statusPill = CreateStatusPill(item);
        Grid.SetColumn(statusPill, 1);
        titleRow.Children.Add(statusPill);
        dialog.Title = titleRow;

        var body = new StackPanel { Spacing = 14, MinWidth = 340, MaxWidth = 540 };

        // Two-column metadata table.
        var meta = new Grid { ColumnSpacing = 14, RowSpacing = 6 };
        meta.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        meta.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        void MetaRow(string label, UIElement value)
        {
            var rowIndex = meta.RowDefinitions.Count;
            meta.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var key = new TextBlock
            {
                Text = label,
                VerticalAlignment = VerticalAlignment.Top,
                Style = OpenCodeToolTheme.Text(OpenCodeToolTheme.TextSecondary, "CaptionTextBlockStyle"),
            };
            Grid.SetRow(key, rowIndex);
            Grid.SetColumn(key, 0);
            meta.Children.Add(key);
            Grid.SetRow((FrameworkElement)value, rowIndex);
            Grid.SetColumn((FrameworkElement)value, 1);
            meta.Children.Add(value);
        }
        TextBlock MetaText(string text, bool monospace = false)
        {
            var block = new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                Style = OpenCodeInteractionUi.TryStyle("CaptionTextBlockStyle"),
            };
            if (monospace) AppFonts.Apply(block, AppFontSlot.Monospace);
            return block;
        }

        MetaRow("触发规则", MetaText(OpenCodeAutomationPresentation.Trigger(item.Trigger, item.Tz)));
        MetaRow("下次运行", MetaText(OpenCodeAutomationPresentation.Time(item.NextDueAt)));
        MetaRow("上次运行", MetaText(OpenCodeAutomationPresentation.Time(item.LastRunAt) + " · "
            + OpenCodeAutomationPresentation.Outcome(item.LastOutcome) + $" · 共 {item.RunCount} 次"));
        if (item.Timeout is not null) MetaRow("超时", MetaText(OpenCodeAutomationPresentation.Duration(item.Timeout)));
        if (item.Expires is not null) MetaRow("过期时间", MetaText(OpenCodeAutomationPresentation.Time(item.Expires)));

        var hasSession = item.SessionId is not null || item.Action.TargetSessionId is not null;
        if (!string.IsNullOrWhiteSpace(item.Directory) || hasSession)
        {
            var dirStack = new StackPanel { Spacing = 4 };
            if (!string.IsNullOrWhiteSpace(item.Directory)) dirStack.Children.Add(MetaText(item.Directory, monospace: true));
            if (hasSession)
            {
                var openSession = new HyperlinkButton
                {
                    Content = "打开关联会话",
                    Padding = new Thickness(0, 2, 0, 2),
                };
                AutomationProperties.SetAutomationId(openSession, "OpenCodeAutomationDetail.OpenSession");
                openSession.Click += (_, _) => { chosen = OpenCodeAutomationOperation.OpenSession; dialog.Hide(); };
                dirStack.Children.Add(openSession);
            }
            MetaRow("关联位置", dirStack);
        }
        body.Children.Add(meta);

        // Action content preview.
        var actionSection = new StackPanel { Spacing = 6 };
        actionSection.Children.Add(new TextBlock
        {
            Text = OpenCodeAutomationPresentation.Action(item.Action),
            TextWrapping = TextWrapping.Wrap,
            Style = OpenCodeToolTheme.Text(OpenCodeToolTheme.TextSecondary, "BodyStrongTextBlockStyle"),
        });
        actionSection.Children.Add(CodeSurface(OpenCodeAutomationPresentation.ActionText(item.Action), item.Action.Type != "prompt"));
        if (item.Action.ArgsJson is not null)
        {
            actionSection.Children.Add(new TextBlock
            {
                Text = "args",
                Style = OpenCodeToolTheme.Text(OpenCodeToolTheme.TextSecondary, "CaptionTextBlockStyle"),
            });
            actionSection.Children.Add(CodeSurface(item.Action.ArgsJson, monospace: true));
        }
        if (item.StateJson is not null)
        {
            actionSection.Children.Add(new TextBlock
            {
                Text = "state",
                Style = OpenCodeToolTheme.Text(OpenCodeToolTheme.TextSecondary, "CaptionTextBlockStyle"),
            });
            actionSection.Children.Add(CodeSurface(item.StateJson, monospace: true));
        }
        body.Children.Add(actionSection);

        // Collapsible last output (collapsed by default).
        if (item.LastOutput is not null)
        {
            var expander = new Expander
            {
                Header = "上次输出",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                IsExpanded = false,
                Content = CodeSurface(item.LastOutput, monospace: true),
            };
            body.Children.Add(expander);
        }

        // Action bar at the bottom of the dialog content.
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        Button ActionButton(string label, OpenCodeAutomationOperation op, bool enabled = true, bool accent = false, bool critical = false)
        {
            var button = new Button
            {
                Content = label,
                IsEnabled = !busy && enabled,
                Padding = new Thickness(12, 5, 12, 5),
            };
            if (accent && OpenCodeInteractionUi.TryStyle("AccentButtonStyle") is { } accentStyle)
                button.Style = accentStyle;
            else if (critical && OpenCodeToolTheme.Text(OpenCodeToolTheme.Critical) is { } critStyle)
                button.Content = new TextBlock { Text = label, Style = critStyle };
            AutomationProperties.SetAutomationId(button, $"OpenCodeAutomationDetail.{op}");
            button.Click += (_, _) => { chosen = op; dialog.Hide(); };
            return button;
        }

        var canRun = !item.Running && item.Trigger.Type != "event";
        actions.Children.Add(ActionButton("立即运行", OpenCodeAutomationOperation.Run, enabled: canRun, accent: canRun));
        if (item.Status == "active") actions.Children.Add(ActionButton("暂停", OpenCodeAutomationOperation.Pause));
        if (item.Status == "paused") actions.Children.Add(ActionButton("恢复", OpenCodeAutomationOperation.Resume));
        actions.Children.Add(ActionButton("编辑…", OpenCodeAutomationOperation.Edit));
        actions.Children.Add(ActionButton("删除", OpenCodeAutomationOperation.Delete, critical: true));
        body.Children.Add(new ScrollViewer
        {
            Content = actions,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollMode = ScrollMode.Disabled,
        });

        dialog.Content = new ScrollViewer
        {
            Content = body,
            MaxHeight = 560,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        using var airspace = NativeUiAirspace.Begin(root.Content);
        try { await dialog.ShowAsync(); }
        finally { _dialog = null; }
        return chosen;
    }

    private static FrameworkElement CreateStatusPill(OpenCodeAutomationInfo item)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        if (item.Running)
        {
            panel.Children.Add(new ProgressRing { Width = 12, Height = 12, IsActive = true, VerticalAlignment = VerticalAlignment.Center });
        }
        else
        {
            var dotBrush = item.Status switch
            {
                "active" => item.LastOutcome == "failed" ? OpenCodeToolTheme.Caution : OpenCodeToolTheme.Success,
                "paused" => OpenCodeToolTheme.TextTertiary,
                _ => OpenCodeToolTheme.TextSecondary,
            };
            var dot = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(3.5), VerticalAlignment = VerticalAlignment.Center };
            OpenCodeToolTheme.Apply(dot, OpenCodeToolTheme.Border(dotBrush));
            panel.Children.Add(dot);
        }
        var label = new TextBlock
        {
            Text = item.Running ? "执行中" : OpenCodeAutomationPresentation.Status(item.Status),
            VerticalAlignment = VerticalAlignment.Center,
            Style = OpenCodeToolTheme.Text(OpenCodeToolTheme.TextSecondary, "CaptionTextBlockStyle"),
        };
        panel.Children.Add(label);
        var pill = (Border)XamlReader.Load(
            "<Border xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" "
            + "Padding=\"8,3\" CornerRadius=\"10\" BorderThickness=\"1\" "
            + "BorderBrush=\"{ThemeResource CardStrokeColorDefaultBrush}\" "
            + "Background=\"{ThemeResource ControlFillColorSecondaryBrush}\" VerticalAlignment=\"Center\" />");
        pill.Child = panel;
        return pill;
    }

    private static Border CodeSurface(string text, bool monospace)
    {
        var block = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Style = OpenCodeInteractionUi.TryStyle("BodyTextBlockStyle"),
        };
        if (monospace) AppFonts.Apply(block, AppFontSlot.Monospace);
        var surface = (Border)XamlReader.Load(
            "<Border xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" "
            + "Padding=\"12,10\" CornerRadius=\"6\" BorderThickness=\"1\" "
            + "BorderBrush=\"{ThemeResource CardStrokeColorDefaultBrush}\" "
            + "Background=\"{ThemeResource ControlFillColorSecondaryBrush}\" />");
        surface.Child = block;
        return surface;
    }
}
