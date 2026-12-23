using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using FluentCode.Services.OpenCode;

namespace FluentCode.Pages.OpenCode;

/// <summary>Compact session-scoped automation rows. Binding and request lifetime belong to the page.</summary>
internal sealed class OpenCodeRightPanelAutomationsSection : UserControl
{
    private readonly TextBlock _title = OpenCodeAutomationsView.Label("本会话自动化", "BodyStrongTextBlockStyle");
    private readonly StackPanel _rows = new() { Spacing = 8 };
    private readonly TextBlock _error = OpenCodeAutomationsView.Label("", "CaptionTextBlockStyle");
    private readonly StackPanel _body = new() { Spacing = 8 };
    internal event Action? CreateRequested;
    internal event Action? WorkbenchRequested;
    internal event Action<OpenCodeAutomationInfo, OpenCodeAutomationOperation>? OperationRequested;

    internal OpenCodeRightPanelAutomationsSection()
    {
        _body.Children.Add(_title);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        buttons.Children.Add(OpenCodeAutomationsView.Button("+ 新建", () => CreateRequested?.Invoke()));
        buttons.Children.Add(OpenCodeAutomationsView.Button("工作台", () => WorkbenchRequested?.Invoke()));
        _body.Children.Add(buttons);
        _body.Children.Add(_error);
        _body.Children.Add(new ScrollViewer { Content = _rows, MaxHeight = 240, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = _body;
        AutomationProperties.SetAutomationId(this, "OpenCodeRightPanelAutomationsSection");
    }

    internal void Render(IReadOnlyList<OpenCodeAutomationInfo> items)
    {
        _title.Text = $"本会话自动化 · {items.Count}";
        _rows.Children.Clear(); ShowError(null);
        foreach (var item in items)
        {
            var row = new StackPanel { Spacing = 4 };
            row.Children.Add(OpenCodeAutomationsView.Label(item.Name + " · " +
                (item.Running ? "执行中" : OpenCodeAutomationPresentation.Status(item.Status)), "BodyStrongTextBlockStyle"));
            row.Children.Add(OpenCodeAutomationsView.Label(OpenCodeAutomationPresentation.Trigger(item.Trigger, item.Tz), "CaptionTextBlockStyle"));
            row.Children.Add(OpenCodeAutomationsView.Label("下次 " + OpenCodeAutomationPresentation.Time(item.NextDueAt), "CaptionTextBlockStyle"));
            // Two rows keep every action reachable at the dock's minimum width.
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            void Add(StackPanel panel, string title, OpenCodeAutomationOperation operation, bool enabled = true)
            {
                var button = OpenCodeAutomationsView.Button(title, () => OperationRequested?.Invoke(item, operation));
                button.IsEnabled = enabled;
                panel.Children.Add(button);
            }
            Add(actions, "立即运行", OpenCodeAutomationOperation.Run, !item.Running && item.Trigger.Type != "event");
            if (item.Status == "active") Add(actions, "暂停", OpenCodeAutomationOperation.Pause);
            if (item.Status == "paused") Add(actions, "恢复", OpenCodeAutomationOperation.Resume);
            Add(tools, "编辑", OpenCodeAutomationOperation.Edit);
            Add(tools, "工作台", OpenCodeAutomationOperation.Workbench);
            row.Children.Add(actions); row.Children.Add(tools); _rows.Children.Add(row);
        }
        if (items.Count == 0) _rows.Children.Add(OpenCodeAutomationsView.Label("暂无自动化", "CaptionTextBlockStyle"));
    }

    internal void ShowError(string? message)
    { _error.Text = message ?? ""; _error.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible; }
    internal void SetBusy(bool busy) => IsEnabled = !busy;
}
