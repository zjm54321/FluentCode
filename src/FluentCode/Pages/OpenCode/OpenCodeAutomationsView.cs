using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentCode.Services.Background;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace FluentCode.Pages.OpenCode;

internal enum OpenCodeAutomationOperation { Run, Pause, Resume, Edit, Delete, OpenSession, Workbench }

/// <summary>Full-width workbench. The page owns I/O, admission and visible-only refresh.</summary>
internal sealed class OpenCodeAutomationsView : UserControl
{
    private readonly TextBlock _summary = Label("");
    private readonly TextBlock _wake = Label("");
    private readonly TextBox _search = new() { PlaceholderText = "搜索名称、目录、触发器、动作或会话", MinWidth = 240 };
    private readonly StackPanel _cards = new() { Spacing = 12 };
    private readonly InfoBar _message = new() { IsClosable = false };
    private readonly StackPanel _filters = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly Button _create;
    private readonly Button _refresh;
    private IReadOnlyList<OpenCodeAutomationInfo> _items = Array.Empty<OpenCodeAutomationInfo>();
    private OpenCodeAutomationFilter _filter;
    private bool _busy;
    private IReadOnlyList<OpenCodeAutomationInfo> _renderedItems = Array.Empty<OpenCodeAutomationInfo>();
    private OpenCodeAutomationFilter _renderedFilter;
    private string? _renderedQuery;
    private bool _renderedBusy;
    private readonly List<(TextBlock Text, Func<string> Format)> _times = new();
    private readonly Dictionary<string, bool> _outputExpanded = new(StringComparer.Ordinal);

    internal event Action? RefreshRequested;
    internal event Action? CreateRequested;
    internal event Action? WakeSettingsRequested;
    internal event Action<OpenCodeAutomationInfo, OpenCodeAutomationOperation>? OperationRequested;

    internal OpenCodeAutomationsView()
    {
        var root = new Grid { Padding = new Thickness(24), RowSpacing = 16 };
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        var header = new StackPanel { Spacing = 12 };
        var title = new Grid { ColumnSpacing = 12 };
        title.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        title.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var heading = new StackPanel { Spacing = 4 };
        heading.Children.Add(Label("自动化工作台", "TitleTextBlockStyle"));
        heading.Children.Add(_summary);
        title.Children.Add(heading);
        _create = Button("+ 新建自动化", () => CreateRequested?.Invoke());
        _create.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        AutomationProperties.SetAutomationId(_create, "OpenCodeAutomations.Create");
        Grid.SetColumn(_create, 1); title.Children.Add(_create);
        header.Children.Add(title);
        var controls = new Grid { ColumnSpacing = 12, RowSpacing = 8 };
        controls.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        controls.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        controls.RowDefinitions.Add(new() { Height = GridLength.Auto });
        controls.RowDefinitions.Add(new() { Height = GridLength.Auto });
        foreach (var filter in Enum.GetValues<OpenCodeAutomationFilter>())
        {
            var pill = new ToggleButton { Content = filter switch { OpenCodeAutomationFilter.All => "全部",
                OpenCodeAutomationFilter.Active => "运行中", OpenCodeAutomationFilter.Paused => "已暂停", _ => "已完成" },
                Tag = filter, IsChecked = filter == _filter, CornerRadius = new CornerRadius(16), Padding = new Thickness(12, 4, 12, 4) };
            pill.Click += (_, _) =>
            {
                _filter = filter;
                foreach (var p in _filters.Children.OfType<ToggleButton>()) p.IsChecked = Equals(p.Tag, filter);
                RenderCards();
            };
            _filters.Children.Add(pill);
        }
        var filterScroll = new ScrollViewer { Content = _filters, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Disabled };
        Grid.SetColumnSpan(filterScroll, 2); controls.Children.Add(filterScroll);
        Grid.SetRow(_search, 1); controls.Children.Add(_search);
        _search.TextChanged += (_, _) => RenderCards();
        AutomationProperties.SetAutomationId(_search, "OpenCodeAutomations.Search");
        _refresh = Button("刷新", () => RefreshRequested?.Invoke());
        Grid.SetRow(_refresh, 1); Grid.SetColumn(_refresh, 1); controls.Children.Add(_refresh);
        header.Children.Add(controls); root.Children.Add(header);
        var wake = new Grid { ColumnSpacing = 8 };
        wake.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        wake.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        wake.Children.Add(_wake);
        var settings = Button("唤醒设置", () => WakeSettingsRequested?.Invoke());
        Grid.SetColumn(settings, 1); wake.Children.Add(settings);
        Grid.SetRow(wake, 1); root.Children.Add(wake);
        Grid.SetRow(_message, 2); root.Children.Add(_message);
        var scroll = new ScrollViewer { Content = _cards, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(scroll, 3); root.Children.Add(scroll);
        Content = root;
    }

    internal void Render(IReadOnlyList<OpenCodeAutomationInfo> items, bool busy, string? message, bool available, bool refreshing = false)
    {
        _items = items; _busy = busy;
        _summary.Text = $"共 {items.Count} 项 · {items.Count(x => x.Status == "active")} 运行中 · {items.Count(x => x.Status == "paused")} 已暂停 · {items.Count(x => x.Status == "done")} 已完成";
        _message.Message = message; _message.IsOpen = message is not null;
        _create.IsEnabled = available && !busy; _refresh.IsEnabled = !busy && !refreshing;
        RenderCards();
    }

    internal void RenderWake(AutomationWakeStatus status)
    {
        _wake.Text = "自动化唤醒 · " + (status.Mode switch
        {
            AutomationWakeMode.ShortKeepAwake => "短定时保活中",
            AutomationWakeMode.ActiveWork => "任务执行中，保持唤醒",
            AutomationWakeMode.WakeTimerArmed => "已设置 S3 唤醒定时器",
            AutomationWakeMode.WakeGrace => "已唤醒，等待任务启动",
            AutomationWakeMode.WakeTimerFailed => "唤醒定时器设置失败",
            AutomationWakeMode.Disabled => "已关闭",
            AutomationWakeMode.Idle => "空闲",
            _ => "未连接或服务不支持",
        }) + (status.NextDueAt is { } due ? " · 下次运行 " + OpenCodeAutomationPresentation.Time(due) : "")
            + (status.WakeAt is { } wake ? " · 唤醒 " + OpenCodeAutomationPresentation.Time(wake) : "");
    }

    private void RenderCards()
    {
        // Identical timer reads update only relative times: focus, output expansion and scrolling survive.
        if (_renderedQuery == _search.Text && _renderedFilter == _filter && _renderedBusy == _busy && _renderedItems.SequenceEqual(_items))
        { foreach (var (text, format) in _times) text.Text = format(); return; }
        _renderedItems = _items; _renderedFilter = _filter; _renderedQuery = _search.Text; _renderedBusy = _busy;
        _times.Clear();
        _cards.Children.Clear();
        foreach (var item in _items.Where(item => OpenCodeAutomationPresentation.Matches(item, _filter, _search.Text)))
            _cards.Children.Add(Card(item));
        if (_cards.Children.Count == 0) _cards.Children.Add(Label(_items.Count == 0 ? "暂无自动化。点击「新建自动化」开始。" : "没有匹配的自动化。"));
    }

    private FrameworkElement Card(OpenCodeAutomationInfo item)
    {
        var body = new StackPanel { Spacing = 10 };
        var heading = new Grid { ColumnSpacing = 12 };
        heading.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        heading.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        heading.Children.Add(Label(item.Name, "SubtitleTextBlockStyle"));
        var tags = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        tags.Children.Add(Label(OpenCodeAutomationPresentation.Status(item.Status)));
        tags.Children.Add(Label(OpenCodeAutomationPresentation.ActionType(item.Action.Type)));
        if (item.Running)
        {
            tags.Children.Add(new ProgressRing { Width = 16, Height = 16, IsActive = true });
            tags.Children.Add(Label("执行中"));
        }
        Grid.SetColumn(tags, 1); heading.Children.Add(tags); body.Children.Add(heading);
        body.Children.Add(Label(OpenCodeAutomationPresentation.Trigger(item.Trigger, item.Tz)));
        void TimeLabel(Func<string> format) { var text = Label(format()); _times.Add((text, format)); body.Children.Add(text); }
        TimeLabel(() => "下次运行 " + OpenCodeAutomationPresentation.Time(item.NextDueAt));
        TimeLabel(() => "上次运行 " + OpenCodeAutomationPresentation.Time(item.LastRunAt) + " · "
            + OpenCodeAutomationPresentation.Outcome(item.LastOutcome) + $" · 已运行 {item.RunCount} 次");
        if (item.Timeout is not null) body.Children.Add(Label("超时 " + OpenCodeAutomationPresentation.Duration(item.Timeout)));
        if (item.Expires is not null) TimeLabel(() => "过期 " + OpenCodeAutomationPresentation.Time(item.Expires));
        body.Children.Add(Label("目录 " + item.Directory, "CaptionTextBlockStyle"));
        body.Children.Add(Label(OpenCodeAutomationPresentation.Action(item.Action)));
        body.Children.Add(Preview(OpenCodeAutomationPresentation.ActionText(item.Action), item.Action.Type != "prompt"));
        if (item.Action.ArgsJson is not null) { body.Children.Add(Label("args")); body.Children.Add(Preview(item.Action.ArgsJson, true)); }
        if (item.StateJson is not null) { body.Children.Add(Label("state")); body.Children.Add(Preview(item.StateJson, true)); }
        if (item.LastOutput is not null)
        {
            var output = new Expander { Header = "上次输出", HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = Preview(item.LastOutput, true),
                IsExpanded = _outputExpanded.GetValueOrDefault(item.Id) };
            output.RegisterPropertyChangedCallback(Expander.IsExpandedProperty, (_, _) => _outputExpanded[item.Id] = output.IsExpanded);
            body.Children.Add(output);
        }
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        void Add(string text, OpenCodeAutomationOperation op, bool enabled = true)
        {
            var button = Button(text, () => OperationRequested?.Invoke(item, op)); button.IsEnabled = !_busy && enabled;
            AutomationProperties.SetAutomationId(button, $"OpenCodeAutomations.{item.Id}.{op}"); actions.Children.Add(button);
        }
        Add("立即运行", OpenCodeAutomationOperation.Run, !item.Running && item.Trigger.Type != "event");
        if (item.Status == "active") Add("暂停", OpenCodeAutomationOperation.Pause);
        if (item.Status == "paused") Add("恢复", OpenCodeAutomationOperation.Resume);
        Add("编辑", OpenCodeAutomationOperation.Edit);
        if (item.SessionId is not null || item.Action.TargetSessionId is not null) Add("打开会话", OpenCodeAutomationOperation.OpenSession);
        Add("删除", OpenCodeAutomationOperation.Delete);
        body.Children.Add(new ScrollViewer { Content = actions, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Disabled });
        var card = Surface(body, "CardBackgroundFillColorDefaultBrush");
        AutomationProperties.SetAutomationId(card, "OpenCodeAutomations.Card." + item.Id);
        return card;
    }

    internal static TextBlock Label(string text, string style = "BodyTextBlockStyle") => new()
    { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Style = (Style)Application.Current.Resources[style] };

    internal static Button Button(string text, Action action)
    {
        var button = new Button { Content = text, Padding = new Thickness(10, 5, 10, 5) };
        button.Click += (_, _) => action(); return button;
    }

    internal static FrameworkElement Preview(string text, bool code)
    {
        var label = Label(text);
        if (code) label.FontFamily = new FontFamily("Consolas");
        return Surface(label, "ControlFillColorSecondaryBrush");
    }

    internal static Border Surface(UIElement body, string brush)
    {
        var border = (Border)XamlReader.Load("<Border xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" "
            + "Padding=\"16\" CornerRadius=\"8\" BorderThickness=\"1\" BorderBrush=\"{ThemeResource CardStrokeColorDefaultBrush}\" "
            + "Background=\"{ThemeResource " + brush + "}\" />");
        border.Child = body; return border;
    }
}
