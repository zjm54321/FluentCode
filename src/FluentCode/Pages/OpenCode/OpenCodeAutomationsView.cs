using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FluentCode.Services.Appearance;
using FluentCode.Services.Background;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;

namespace FluentCode.Pages.OpenCode;

internal enum OpenCodeAutomationOperation { Run, Pause, Resume, Edit, Delete, OpenSession, ShowHome }

/// <summary>Quiet, Home-aligned automations list hosted in-place inside Home's centered reading column.</summary>
internal sealed class OpenCodeAutomationsView : UserControl
{
    private const double CompactBreakpoint = 640;

    private readonly Grid _topBar;
    private readonly AutoSuggestBox _search = new()
    {
        PlaceholderText = "搜索名称、目录、触发器或动作",
        QueryIcon = new SymbolIcon(Symbol.Find),
        HorizontalAlignment = HorizontalAlignment.Stretch,
        MinHeight = 36,
    };
    private readonly Button _create;
    private readonly Button _refresh;
    private readonly Grid _subHeader = new() { ColumnSpacing = 12, RowSpacing = 6 };
    private readonly StackPanel _filters = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly Button _overflow;
    private readonly ToggleMenuFlyoutItem _showDoneToggle;
    private readonly HyperlinkButton _wakeButton;
    private readonly TextBlock _wakeText;
    private readonly InfoBar _message = new() { IsClosable = false, Visibility = Visibility.Collapsed };
    private readonly ListView _list = new() { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true };
    private readonly TextBlock _empty = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(12, 16, 12, 16) };

    private readonly Dictionary<OpenCodeAutomationFilter, ToggleButton> _filterPills = new();
    private readonly List<(TextBlock Text, Func<string> Format)> _times = new();
    private readonly List<FrameworkElement> _directoryColumns = new();

    private IReadOnlyList<OpenCodeAutomationInfo> _items = Array.Empty<OpenCodeAutomationInfo>();
    private OpenCodeAutomationFilter _filter = OpenCodeAutomationFilter.Active;
    private bool _includeDone;
    private bool _busy;
    private bool _compact;

    private IReadOnlyList<OpenCodeAutomationInfo> _renderedItems = Array.Empty<OpenCodeAutomationInfo>();
    private OpenCodeAutomationFilter _renderedFilter = OpenCodeAutomationFilter.Active;
    private bool _renderedIncludeDone;
    private string? _renderedQuery;
    private bool _renderedBusy;

    internal FrameworkElement TopBar => _topBar;

    internal event Action? RefreshRequested;
    internal event Action? CreateRequested;
    internal event Action? WakeSettingsRequested;
    internal event Action<OpenCodeAutomationInfo>? DetailRequested;
    internal event Action<OpenCodeAutomationInfo, OpenCodeAutomationOperation>? OperationRequested;

    internal OpenCodeAutomationsView()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        AutomationProperties.SetAutomationId(this, "OpenCodeAutomationsView");
        AutomationProperties.SetName(this, "自动化列表");

        // ---- Top bar (mounted in Home's Row 0 so switching Home ↔ Automations keeps exact alignment) ----
        _topBar = new Grid();
        _topBar.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        _topBar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        _topBar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        AutomationProperties.SetAutomationId(_search, "OpenCodeAutomations.Search");
        AutomationProperties.SetName(_search, "搜索名称、目录、触发器或动作");
        _search.TextChanged += (_, _) => RenderList();
        _topBar.Children.Add(_search);

        _create = new Button
        {
            Content = IconText("\uE710", "新建"),
            MinHeight = 36,
            Margin = new Thickness(10, 0, 0, 0),
            Style = OpenCodeInteractionUi.TryStyle("AccentButtonStyle"),
        };
        AutomationProperties.SetAutomationId(_create, "OpenCodeAutomations.Create");
        AutomationProperties.SetName(_create, "新建自动化");
        ToolTipService.SetToolTip(_create, "新建自动化");
        _create.Click += (_, _) => CreateRequested?.Invoke();
        Grid.SetColumn(_create, 1);
        _topBar.Children.Add(_create);

        _refresh = new Button
        {
            Content = new FontIcon { Glyph = "\uE72C", FontSize = 14 },
            MinWidth = 36,
            MinHeight = 36,
            Padding = new Thickness(8),
            Margin = new Thickness(6, 0, 0, 0),
            Style = OpenCodeInteractionUi.TryStyle("SubtleButtonStyle"),
        };
        AutomationProperties.SetAutomationId(_refresh, "OpenCodeAutomations.Refresh");
        AutomationProperties.SetName(_refresh, "刷新自动化");
        ToolTipService.SetToolTip(_refresh, "刷新");
        _refresh.Click += (_, _) => RefreshRequested?.Invoke();
        Grid.SetColumn(_refresh, 2);
        _topBar.Children.Add(_refresh);

        // ---- Body ----
        var root = new Grid { RowSpacing = 8, MaxWidth = OpenCodeHomeView.CenterMaxWidth, HorizontalAlignment = HorizontalAlignment.Stretch };
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });

        // Row 0: quiet filter pills + overflow (include done) + clickable wake caption.
        _subHeader.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        _subHeader.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        _subHeader.RowDefinitions.Add(new() { Height = GridLength.Auto });
        _subHeader.RowDefinitions.Add(new() { Height = GridLength.Auto });

        foreach (var filter in new[] { OpenCodeAutomationFilter.Active, OpenCodeAutomationFilter.Paused, OpenCodeAutomationFilter.All })
        {
            var pill = new ToggleButton
            {
                Content = FilterLabel(filter, 0),
                Tag = filter,
                IsChecked = filter == _filter,
                CornerRadius = new CornerRadius(15),
                MinHeight = 30,
                Padding = new Thickness(12, 4, 12, 5),
            };
            AutomationProperties.SetAutomationId(pill, "OpenCodeAutomations.Filter." + filter);
            pill.Click += (_, _) =>
            {
                _filter = filter;
                SyncFilterPills();
                RenderList();
            };
            _filterPills[filter] = pill;
            _filters.Children.Add(pill);
        }

        _showDoneToggle = new ToggleMenuFlyoutItem { Text = "显示已完成", IsChecked = false };
        AutomationProperties.SetAutomationId(_showDoneToggle, "OpenCodeAutomations.ShowDone");
        _showDoneToggle.Click += (_, _) =>
        {
            _includeDone = _showDoneToggle.IsChecked;
            if (_includeDone && _filter != OpenCodeAutomationFilter.All)
            {
                _filter = OpenCodeAutomationFilter.All;
                SyncFilterPills();
            }
            RenderList();
        };
        var wakeMenuItem = new MenuFlyoutItem { Text = "唤醒设置…", Icon = new FontIcon { Glyph = "\uE713" } };
        wakeMenuItem.Click += (_, _) => WakeSettingsRequested?.Invoke();
        var overflowMenu = new MenuFlyout();
        overflowMenu.Items.Add(_showDoneToggle);
        overflowMenu.Items.Add(new MenuFlyoutSeparator());
        overflowMenu.Items.Add(wakeMenuItem);
        ThemeResources.BindFlyoutTheme(overflowMenu);

        _overflow = new Button
        {
            Content = new FontIcon { Glyph = "\uE712", FontSize = 14 },
            CornerRadius = new CornerRadius(15),
            MinHeight = 30,
            MinWidth = 30,
            Padding = new Thickness(8, 4, 8, 4),
            Style = OpenCodeInteractionUi.TryStyle("SubtleButtonStyle"),
            Flyout = overflowMenu,
        };
        AutomationProperties.SetAutomationId(_overflow, "OpenCodeAutomations.Overflow");
        AutomationProperties.SetName(_overflow, "更多筛选选项");
        ToolTipService.SetToolTip(_overflow, "更多筛选选项");
        _filters.Children.Add(_overflow);

        var filterScroll = new ScrollViewer
        {
            Content = _filters,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        _subHeader.Children.Add(filterScroll);

        _wakeText = new TextBlock
        {
            Text = "唤醒 · 未连接",
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Style = OpenCodeToolTheme.Text(OpenCodeToolTheme.TextTertiary, "CaptionTextBlockStyle"),
        };
        _wakeButton = new HyperlinkButton
        {
            Content = _wakeText,
            Padding = new Thickness(4, 2, 4, 2),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        AutomationProperties.SetAutomationId(_wakeButton, "OpenCodeAutomations.WakeSettings");
        AutomationProperties.SetName(_wakeButton, "自动化唤醒状态与设置");
        ToolTipService.SetToolTip(_wakeButton, "打开唤醒设置");
        _wakeButton.Click += (_, _) => WakeSettingsRequested?.Invoke();
        Grid.SetColumn(_wakeButton, 1);
        _subHeader.Children.Add(_wakeButton);
        root.Children.Add(_subHeader);

        // Row 1: optional InfoBar (collapsed when closed so it takes zero space).
        Grid.SetRow(_message, 1);
        root.Children.Add(_message);

        // Row 2: slim frameless ListView + quiet empty hint overlay.
        ScrollViewer.SetHorizontalScrollMode(_list, ScrollMode.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.ItemClick += (_, args) =>
        {
            var container = args.ClickedItem as ListViewItem ?? _list.ContainerFromItem(args.ClickedItem) as ListViewItem;
            var item = container?.Tag as OpenCodeAutomationInfo
                ?? (args.ClickedItem as FrameworkElement)?.Tag as OpenCodeAutomationInfo;
            if (item is not null) DetailRequested?.Invoke(item);
        };
        OpenCodeToolTheme.Apply(_empty, OpenCodeToolTheme.Text(OpenCodeToolTheme.TextSecondary, "CaptionTextBlockStyle"));

        var listHost = new Grid();
        listHost.Children.Add(_list);
        listHost.Children.Add(_empty);
        Grid.SetRow(listHost, 2);
        root.Children.Add(listHost);

        Content = root;
        SizeChanged += (_, _) => ApplyResponsiveLayout();
    }

    internal void FocusSearch() => _search.Focus(FocusState.Programmatic);

    internal void Render(IReadOnlyList<OpenCodeAutomationInfo> items, bool busy, string? message, bool available, bool refreshing = false)
    {
        _items = items;
        _busy = busy;
        _message.Message = message;
        _message.IsOpen = message is not null;
        _message.Visibility = message is not null ? Visibility.Visible : Visibility.Collapsed;
        _create.IsEnabled = available && !busy;
        _refresh.IsEnabled = !busy && !refreshing;
        UpdateFilterCounts();
        RenderList();
    }

    internal void RenderWake(AutomationWakeStatus status)
    {
        var label = status.Mode switch
        {
            AutomationWakeMode.ShortKeepAwake => "短定时保活中",
            AutomationWakeMode.ActiveWork => "任务执行中，保持唤醒",
            AutomationWakeMode.WakeTimerArmed => "已设置 S3 定时",
            AutomationWakeMode.WakeGrace => "已唤醒，等待启动",
            AutomationWakeMode.WakeTimerFailed => "唤醒定时失败",
            AutomationWakeMode.Disabled => "已关闭",
            AutomationWakeMode.Idle => "空闲",
            _ => "未连接",
        };
        var due = status.NextDueAt is { } next ? " · " + OpenCodeAutomationPresentation.RelativeTime(next) : "";
        _wakeText.Text = "唤醒 · " + label + due;
        ToolTipService.SetToolTip(_wakeButton, "自动化唤醒：" + label
            + (status.NextDueAt is { } d ? "\n下次运行 " + OpenCodeAutomationPresentation.Time(d) : "")
            + (status.WakeAt is { } w ? "\n计划唤醒 " + OpenCodeAutomationPresentation.Time(w) : "")
            + "\n点击打开唤醒设置");
    }

    private void ApplyResponsiveLayout()
    {
        var compact = ActualWidth > 0 && ActualWidth < CompactBreakpoint;
        if (compact == _compact) return;
        _compact = compact;
        Grid.SetRow(_wakeButton, compact ? 1 : 0);
        Grid.SetColumn(_wakeButton, compact ? 0 : 1);
        _wakeButton.HorizontalAlignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        var dirVisibility = compact ? Visibility.Collapsed : Visibility.Visible;
        foreach (var dir in _directoryColumns) dir.Visibility = dirVisibility;
    }

    private void SyncFilterPills()
    {
        foreach (var (filter, pill) in _filterPills) pill.IsChecked = filter == _filter;
    }

    private void UpdateFilterCounts()
    {
        var active = _items.Count(i => i.Status != "done" && (i.Running || i.Status == "active"));
        var paused = _items.Count(i => i.Status == "paused" && !i.Running);
        var unfinished = active + paused;
        var done = _items.Count(i => i.Status == "done");
        _filterPills[OpenCodeAutomationFilter.Active].Content = FilterLabel(OpenCodeAutomationFilter.Active, active);
        _filterPills[OpenCodeAutomationFilter.Paused].Content = FilterLabel(OpenCodeAutomationFilter.Paused, paused);
        _filterPills[OpenCodeAutomationFilter.All].Content = FilterLabel(OpenCodeAutomationFilter.All, _includeDone ? unfinished + done : unfinished);
        _showDoneToggle.Text = done > 0 ? $"显示已完成 ({done})" : "显示已完成";
    }

    private string FilterLabel(OpenCodeAutomationFilter filter, int count)
    {
        var name = filter switch
        {
            OpenCodeAutomationFilter.Active => "活跃",
            OpenCodeAutomationFilter.Paused => "已暂停",
            _ => _includeDone ? "全部" : "全部未完成",
        };
        return count > 0 ? $"{name} {count}" : name;
    }

    private void RenderList()
    {
        if (_renderedQuery == _search.Text && _renderedFilter == _filter && _renderedIncludeDone == _includeDone
            && _renderedBusy == _busy && _renderedItems.SequenceEqual(_items))
        {
            foreach (var (text, format) in _times) text.Text = format();
            return;
        }
        _renderedItems = _items;
        _renderedFilter = _filter;
        _renderedIncludeDone = _includeDone;
        _renderedQuery = _search.Text;
        _renderedBusy = _busy;
        UpdateFilterCounts();

        _times.Clear();
        _directoryColumns.Clear();
        _list.Items.Clear();

        var matched = _items
            .Where(item => OpenCodeAutomationPresentation.MatchesHome(item, _filter, _includeDone, _search.Text))
            .ToArray();

        var activeGroup = matched.Where(i => i.Status != "done" && (i.Running || i.Status == "active"))
            .OrderByDescending(i => i.Running).ThenBy(i => i.NextDueAt ?? DateTimeOffset.MaxValue)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var pausedGroup = matched.Where(i => i.Status == "paused" && !i.Running)
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var doneGroup = _includeDone
            ? matched.Where(i => i.Status == "done").OrderByDescending(i => i.LastRunAt ?? i.UpdatedAt).ToArray()
            : Array.Empty<OpenCodeAutomationInfo>();

        void AddSection(string title, OpenCodeAutomationInfo[] rows)
        {
            if (rows.Length == 0) return;
            _list.Items.Add(HeaderItem(title, rows.Length));
            foreach (var row in rows) _list.Items.Add(RowItem(row));
        }

        AddSection("活跃", activeGroup);
        AddSection("已暂停", pausedGroup);
        AddSection("已完成", doneGroup);

        if (matched.Length == 0)
        {
            _empty.Text = _items.Count == 0
                ? "暂无自动化。点击右上角「新建」创建第一条定时任务。"
                : !_includeDone && _items.All(i => i.Status == "done")
                    ? "当前没有未完成的自动化。可在「···」中开启「显示已完成」查看历史记录。"
                    : "当前筛选下没有匹配的自动化。";
            _empty.Visibility = Visibility.Visible;
        }
        else
        {
            _empty.Visibility = Visibility.Collapsed;
        }
    }

    private static ListViewItem HeaderItem(string title, int count)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var label = new TextBlock { Text = title, Style = OpenCodeInteractionUi.TryStyle("BodyStrongTextBlockStyle") };
        AutomationProperties.SetHeadingLevel(label, AutomationHeadingLevel.Level2);
        header.Children.Add(label);
        var countText = new TextBlock
        {
            Text = count.ToString(CultureInfo.InvariantCulture),
            VerticalAlignment = VerticalAlignment.Center,
            Style = OpenCodeToolTheme.Text(OpenCodeToolTheme.TextTertiary, "CaptionTextBlockStyle"),
        };
        header.Children.Add(countText);
        var item = new ListViewItem
        {
            Content = header,
            IsHitTestVisible = false,
            IsTabStop = false,
            Padding = new Thickness(12, 12, 12, 4),
        };
        AutomationProperties.SetName(item, $"{title}，{count} 项自动化");
        return item;
    }

    private ListViewItem RowItem(OpenCodeAutomationInfo item)
    {
        var grid = new Grid { Tag = item, ColumnSpacing = 12, Padding = new Thickness(0, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(24) });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto, MaxWidth = 160 });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        // Col 0: status glyph / dot / progress ring.
        var indicator = CreateStatusIndicator(item);
        indicator.HorizontalAlignment = HorizontalAlignment.Center;
        indicator.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(indicator);

        // Col 1: Name + compact trigger & action caption.
        var isPausedOrDone = item.Status is "paused" or "done" && !item.Running;
        var isEmphasis = item.Running || item.LastOutcome == "failed";
        var textStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock
        {
            Text = item.Name,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Style = isPausedOrDone
                ? OpenCodeToolTheme.Text(OpenCodeToolTheme.TextSecondary, "BodyTextBlockStyle")
                : OpenCodeInteractionUi.TryStyle(isEmphasis ? "BodyStrongTextBlockStyle" : "BodyTextBlockStyle"),
        };
        textStack.Children.Add(title);

        var summary = OpenCodeAutomationPresentation.Trigger(item.Trigger, item.Tz)
            + " · " + OpenCodeAutomationPresentation.ActionType(item.Action.Type);
        var subtitle = new TextBlock
        {
            Text = summary,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Style = OpenCodeToolTheme.Text(OpenCodeToolTheme.TextSecondary, "CaptionTextBlockStyle"),
        };
        textStack.Children.Add(subtitle);
        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);

        // Col 2: directory short name (auto-hidden when compact).
        var dirText = new TextBlock
        {
            Text = OpenCodeAutomationPresentation.ShortDirectory(item.Directory),
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = _compact ? Visibility.Collapsed : Visibility.Visible,
            Style = OpenCodeToolTheme.Text(OpenCodeToolTheme.TextTertiary, "CaptionTextBlockStyle"),
        };
        AppFonts.Apply(dirText, AppFontSlot.Monospace);
        _directoryColumns.Add(dirText);
        Grid.SetColumn(dirText, 2);
        grid.Children.Add(dirText);

        // Col 3: concise next-run relative time.
        var timeText = new TextBlock
        {
            Text = OpenCodeAutomationPresentation.CompactNextRun(item),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Style = OpenCodeToolTheme.Text(
                item.Running ? OpenCodeToolTheme.Accent : isPausedOrDone ? OpenCodeToolTheme.TextTertiary : OpenCodeToolTheme.TextSecondary,
                "CaptionTextBlockStyle"),
        };
        _times.Add((timeText, () => OpenCodeAutomationPresentation.CompactNextRun(item)));
        Grid.SetColumn(timeText, 3);
        grid.Children.Add(timeText);

        // Col 4: hover/focus-revealed subtle icon actions (Opacity=0 at rest).
        var hoverActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0,
        };
        Button SubtleIconButton(string glyph, string name, string automationId, bool enabled, Action onClick)
        {
            var btn = new Button
            {
                Content = new FontIcon { Glyph = glyph, FontSize = 12 },
                Width = 28,
                Height = 28,
                Padding = new Thickness(0),
                IsEnabled = enabled,
                Style = OpenCodeInteractionUi.TryStyle("SubtleButtonStyle"),
            };
            AutomationProperties.SetAutomationId(btn, automationId);
            AutomationProperties.SetName(btn, name);
            ToolTipService.SetToolTip(btn, name);
            btn.Click += (_, _) => onClick();
            return btn;
        }

        if (item.Status != "done" && item.Trigger.Type != "event")
        {
            hoverActions.Children.Add(SubtleIconButton("\uE768", "立即运行",
                $"OpenCodeAutomations.{item.Id}.Run", !_busy && !item.Running,
                () => OperationRequested?.Invoke(item, OpenCodeAutomationOperation.Run)));
        }
        if (item.Status == "active")
        {
            hoverActions.Children.Add(SubtleIconButton("\uE769", "暂停",
                $"OpenCodeAutomations.{item.Id}.Pause", !_busy,
                () => OperationRequested?.Invoke(item, OpenCodeAutomationOperation.Pause)));
        }
        else if (item.Status == "paused")
        {
            hoverActions.Children.Add(SubtleIconButton("\uE768", "恢复",
                $"OpenCodeAutomations.{item.Id}.Resume", !_busy,
                () => OperationRequested?.Invoke(item, OpenCodeAutomationOperation.Resume)));
        }
        var moreButton = SubtleIconButton("\uE712", "更多操作", $"OpenCodeAutomations.{item.Id}.More", true, () => { });
        moreButton.Flyout = CreateRowMenu(item);
        hoverActions.Children.Add(moreButton);
        Grid.SetColumn(hoverActions, 4);
        grid.Children.Add(hoverActions);

        var row = new ListViewItem
        {
            Tag = item,
            Content = grid,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            MinHeight = 44,
            Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(4),
            ContextFlyout = CreateRowMenu(item),
        };
        var pointerOver = false;
        var hasFocus = false;
        void SyncReveal() => hoverActions.Opacity = pointerOver || hasFocus ? 1 : 0;
        row.PointerEntered += (_, _) => { pointerOver = true; SyncReveal(); };
        row.PointerExited += (_, _) => { pointerOver = false; SyncReveal(); };
        row.GotFocus += (_, _) => { hasFocus = true; SyncReveal(); };
        row.LostFocus += (_, _) => { hasFocus = false; SyncReveal(); };

        var statusLabel = item.Running ? "执行中" : OpenCodeAutomationPresentation.Status(item.Status);
        AutomationProperties.SetAutomationId(row, "OpenCodeAutomations.Row." + item.Id);
        AutomationProperties.SetName(row, $"{item.Name}，{statusLabel}，{summary}");
        ToolTipService.SetToolTip(row, item.Name + " · " + statusLabel
            + "\n" + summary
            + "\n下次 " + OpenCodeAutomationPresentation.Time(item.NextDueAt)
            + (string.IsNullOrWhiteSpace(item.Directory) ? "" : "\n目录 " + item.Directory));
        return row;
    }

    private static FrameworkElement CreateStatusIndicator(OpenCodeAutomationInfo item)
    {
        if (item.Running)
            return new ProgressRing { Width = 16, Height = 16, IsActive = true };
        if (item.Status == "done")
        {
            var doneIcon = new FontIcon { Glyph = "\uE73E", FontSize = 12 };
            OpenCodeToolTheme.Apply(doneIcon, OpenCodeToolTheme.Icon(OpenCodeToolTheme.TextSecondary));
            return doneIcon;
        }
        if (item.Status == "active" && item.LastOutcome == "failed")
        {
            var warnIcon = new FontIcon { Glyph = "\uE7BA", FontSize = 13 };
            OpenCodeToolTheme.Apply(warnIcon, OpenCodeToolTheme.Icon(OpenCodeToolTheme.Caution));
            return warnIcon;
        }
        var brush = item.Status == "paused" ? "TextFillColorTertiaryBrush" : "SystemFillColorSuccessBrush";
        return (Border)XamlReader.Load(
            "<Border xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" "
            + "Width=\"7\" Height=\"7\" CornerRadius=\"3.5\" Background=\"{ThemeResource " + brush + "}\" />");
    }

    private FlyoutBase CreateRowMenu(OpenCodeAutomationInfo item)
        => OpenCodeContextMenu.Create(_ =>
        {
            var canRun = !_busy && !item.Running && item.Trigger.Type != "event";
            var runReason = item.Running ? "自动化正在执行" : item.Trigger.Type == "event" ? "MCP 事件自动化不支持手动运行"
                : _busy ? "自动化操作进行中" : null;
            var commands = new List<OpenCodeContextCommand?>
            {
                new("立即运行", "\uE768", () => OperationRequested?.Invoke(item, OpenCodeAutomationOperation.Run))
                {
                    Enabled = canRun,
                    Description = runReason,
                    AutomationId = $"OpenCodeAutomations.{item.Id}.MenuRun",
                },
            };
            if (item.Status == "active")
            {
                commands.Add(new("暂停", "\uE769", () => OperationRequested?.Invoke(item, OpenCodeAutomationOperation.Pause))
                {
                    Enabled = !_busy,
                    AutomationId = $"OpenCodeAutomations.{item.Id}.MenuPause",
                });
            }
            else if (item.Status == "paused")
            {
                commands.Add(new("恢复", "\uE768", () => OperationRequested?.Invoke(item, OpenCodeAutomationOperation.Resume))
                {
                    Enabled = !_busy,
                    AutomationId = $"OpenCodeAutomations.{item.Id}.MenuResume",
                });
            }
            commands.Add(null);
            commands.Add(new("查看详情", "\uE946", () => DetailRequested?.Invoke(item))
            {
                AutomationId = $"OpenCodeAutomations.{item.Id}.MenuDetail",
            });
            if (item.SessionId is not null || item.Action.TargetSessionId is not null)
            {
                commands.Add(new("打开关联会话", "\uE8A7", () => OperationRequested?.Invoke(item, OpenCodeAutomationOperation.OpenSession))
                {
                    AutomationId = $"OpenCodeAutomations.{item.Id}.MenuOpenSession",
                });
            }
            commands.Add(new("编辑", "\uE70F", () => OperationRequested?.Invoke(item, OpenCodeAutomationOperation.Edit))
            {
                Row = true,
                Enabled = !_busy,
                AutomationId = $"OpenCodeAutomations.{item.Id}.MenuEdit",
            });
            commands.Add(new("删除", "\uE74D", () => OperationRequested?.Invoke(item, OpenCodeAutomationOperation.Delete))
            {
                Row = true,
                Critical = true,
                Enabled = !_busy,
                AutomationId = $"OpenCodeAutomations.{item.Id}.MenuDelete",
            });
            return commands;
        });

    private static StackPanel IconText(string glyph, string text)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new FontIcon { Glyph = glyph, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }
}
