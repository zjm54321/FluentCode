using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using FluentCode.Services.Appearance;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace FluentCode.Pages.OpenCode;

public sealed class OpenCodeHomeContextEventArgs(long revision, OpenCodeHomeProjectKey? project) : EventArgs
{
    public long Revision { get; } = revision;
    public OpenCodeHomeProjectKey? Project { get; } = project;
}

public sealed class OpenCodeHomeSessionEventArgs(long revision, OpenCodeHomeSession session) : EventArgs
{
    public long Revision { get; } = revision;
    public OpenCodeHomeSession Session { get; } = session;
}

public sealed class OpenCodeHomeSearchEventArgs(long revision, OpenCodeHomeProjectKey? project, string query) : EventArgs
{
    public long Revision { get; } = revision;
    public OpenCodeHomeProjectKey? Project { get; } = project;
    public string Query { get; } = query;
}

/// <summary>
/// The pinned Home tab: a fixed page (never a drawer) on the same three-column grid as the session page.
/// Left floating card = projects (添加项目 + 全部项目 + 已归档); centre = search + 新建, pins/attention/date groups or archived sessions;
/// right floating card = OpenCode wordmark/version/connection identity (never directory quick access).
/// When the side cards do not fit, projects become chips; the tab bar already owns the connection indicator.
/// No client, settings store or navigation ownership. All methods are UI-thread-only; the page adapter must
/// revalidate echoed revision/source before acting.
/// </summary>
/// <summary>Infinite-scroll trigger for the Home session list (pure policy, no UI).</summary>
internal static class OpenCodeHomeInfiniteScroll
{
    /// <summary>Ask for the next page when the end of the list is within one viewport (this also covers a first
    /// page that does not fill the viewport), a next cursor exists, nothing is in flight and the last attempt
    /// did not fail (a failure waits for the user's retry; there is no automatic retry loop).</summary>
    public static bool ShouldLoad(double offset, double viewport, double extent, bool hasMore, bool loading, bool failed)
        => hasMore && !loading && !failed && viewport > 0 && extent - (offset + viewport) <= viewport;
}

public sealed class OpenCodeHomeView : UserControl
{
    // Same geometry as session layout D (OpenCodeSidebarLayout): 264epx floating cards inset 24epx from the edge
    // with an 8epx inner gap, so the cards and the centre column stay put when switching between 🏠 and a session.
    internal const double SideCardWidth = 264;
    internal const double SideMargin = 24;
    internal const double InnerGap = 8;
    internal const double SideColumnWidth = SideMargin + SideCardWidth + InnerGap; // 296 = OpenCodeSessionPaneLength
    internal const double CenterMaxWidth = 820;
    internal const double CenterPadding = 32;
    /// <summary>Same wide threshold as layout D (OpenCodeSidebarLayout.EnterWideWidth = 1444).</summary>
    internal const double WideThreshold = 2 * SideColumnWidth + CenterMaxWidth + CenterPadding;
    private const string AttentionKey = "attention";
    private const string PinnedKey = "pinned";
    private const string AllProjectsTag = "all-projects";
    private const string ArchivedViewTag = "archived-view";
    private const string AutomationsViewTag = "automations-view";
    private ListViewItem? _automationsItem;
    private TextBlock? _automationsCount;
    private readonly Button _createSession;
    private readonly ContentControl _automationsTopBarHost = new() { IsTabStop = false, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch, Visibility = Visibility.Collapsed };
    private readonly ContentControl _automationsBodyHost = new() { IsTabStop = false, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch, Visibility = Visibility.Collapsed };
    private readonly StackPanel _footer = new() { Spacing = 8, Padding = new Thickness(12, 0, 12, 16) };
    private Action? _focusAutomationsSearch;
    private const string LoadingMoreKey = "load-more:loading";
    private const string LoadMoreFailedKey = "load-more:failed";

    private OpenCodeHomeSnapshot _snapshot = new(0, Array.Empty<OpenCodeHomeProject>(), Array.Empty<OpenCodeHomeSession>());
    private IReadOnlyList<string> _pinnedSessionIds = Array.Empty<string>();
    private readonly ListView _projects = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly ListView _sessions = new() { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true };
    private readonly AutoSuggestBox _search = new() { PlaceholderText = "搜索会话、项目或 session ID", QueryIcon = new SymbolIcon(Symbol.Find), HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _clearFilters = new() { Content = "查看全部会话", Visibility = Visibility.Collapsed };
    private readonly ProgressRing _loading = new() { Width = 16, Height = 16, Visibility = Visibility.Collapsed };
    private readonly Border _leftCard = Card();
    private readonly Border _connectionCard = Card();
    private readonly Grid _right = new() { Width = SideCardWidth, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Stretch };
    private readonly Grid _center = new() { RowSpacing = 12, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly ContentControl _settingsHost = new() { IsTabStop = false, Visibility = Visibility.Collapsed, Margin = new Thickness(10, 0, 0, 0) };
    private Button? _wideSettingsButton;
    private readonly Border _wordmarkHost = new() { Height = 30, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly InfoBadge _connectedDot = ConnectedBadge();
    private readonly TextBlock _connectionText = new() { TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly ScrollViewer _chipScroller = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly Grid _chipRow = new() { ColumnSpacing = 8, Visibility = Visibility.Collapsed };
    private readonly Button _projectOverflow = new() { Content = "…", CornerRadius = new CornerRadius(15), MinHeight = 30, Padding = new Thickness(12, 4, 12, 5) };
    private readonly Dictionary<object, TextBlock> _headerCounts = new();
    private readonly Dictionary<OpenCodeHomeProjectKey, (ProgressRing Ring, TextBlock Count)> _projectBadges = new();
    private readonly HashSet<ListViewItem> _openSessionMenus = new();
    private bool _reconcilingSessions;
    private bool _projectMenuOpen;
    private bool _projectChipsPending;
    private DateTime _calendarDay = DateTime.Today;
    private string _calendarZone = TimeZoneInfo.Local.Id;
    private ListViewItem? _allProjectsItem;
    private TextBlock? _allProjectsCount;
    private ListViewItem? _archivedItem;
    private TextBlock? _archivedCount;
    private bool _refreshing;
    private bool _narrow;
    private readonly HashSet<ListViewItem> _removingSessions = new();
    private bool _allowRowExits;
    private int _rowExitGeneration;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _rowExitTimer;

    internal void AllowRowExits(bool allow)
    {
        _allowRowExits = allow;
        if (allow) return;
        _rowExitTimer?.Stop();
        _rowExitGeneration++;
        foreach (var item in _removingSessions)
        {
            FluentCode.Motion.FluentMotion.Settle(item); // Invalidate late Composition completion before native teardown.
            item.IsHitTestVisible = true;
        }
        _removingSessions.Clear();
    }

    private void CompletePendingRowExits()
    {
        _rowExitTimer?.Stop();
        var allow = _allowRowExits;
        var pending = _removingSessions.ToArray();
        AllowRowExits(false);
        foreach (var item in pending) _sessions.Items.Remove(item);
        AllowRowExits(allow);
        RefreshSessions();
    }
    private ScrollViewer? _listScroller;
    private (double Offset, double Viewport, double Extent) _scroll;
    /// <summary>Revision of the snapshot that produced the last automatic request, or -1. Blocks repeat requests
    /// until a later snapshot shows the page is no longer loading (the page owns the real single-flight guard).</summary>
    private long _requestedRevision = -1;

    public event EventHandler<OpenCodeHomeContextEventArgs>? AddProject;
    public event EventHandler<OpenCodeHomeContextEventArgs>? ProjectSelected;
    public event EventHandler<OpenCodeHomeSessionEventArgs>? SessionRequested;
    public event EventHandler<OpenCodeHomeContextEventArgs>? NewSession;
    public event EventHandler<OpenCodeHomeSearchEventArgs>? Search;
    public event EventHandler<OpenCodeHomeContextEventArgs>? LoadMore;
    public event EventHandler<OpenCodeHomeContextEventArgs>? ArchivedSelected;
    public event EventHandler? AutomationsRequested;
    public event EventHandler? AutomationsVisibilityChanged;
    public event EventHandler<OpenCodeHomeContextEventArgs>? LoadMoreArchived;
    public event EventHandler<OpenCodeHomeContextEventArgs>? RefreshArchived;
    public event EventHandler<OpenCodeHomeSessionActionEventArgs>? SessionActionRequested;
    public Func<long, OpenCodeHomeSession, OpenCodeHomeSessionAction, bool>? CanRequestSessionAction { get; set; }

    public OpenCodeHomeProjectKey? SelectedProject { get; private set; }
    public bool IsArchivedSelected { get; private set; }
    public bool IsAutomationsSelected { get; private set; }
    public string SearchText => _search.Text;
    public bool IsNarrow => _narrow;

    public OpenCodeHomeView()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        AutomationProperties.SetAutomationId(this, "OpenCodeHome");
        AutomationProperties.SetName(this, "主页");

        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // ---- Left floating card: 项目 ----
        var projects = new Grid { RowSpacing = 4 };
        projects.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        projects.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var projectHeader = new Grid { Padding = new Thickness(8, 0, 0, 0) };
        projectHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        projectHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        projectHeader.Children.Add(Label("项目", "BodyStrongTextBlockStyle"));
        var add = new HyperlinkButton { Content = IconText("\uE710", "添加项目", 12) };
        SetIdentity(add, "OpenCodeHomeAddProject", "添加项目");
        add.Click += (_, _) => AddProject?.Invoke(this, Context());
        Grid.SetColumn(add, 1);
        projectHeader.Children.Add(add);
        projects.Children.Add(projectHeader);
        SetIdentity(_projects, "OpenCodeHomeProjects", "项目");
        ScrollViewer.SetHorizontalScrollMode(_projects, ScrollMode.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(_projects, ScrollBarVisibility.Disabled);
        Grid.SetRow(_projects, 1);
        projects.Children.Add(_projects);
        _projects.SelectionChanged += (_, _) => OnProjectSelectionChanged();
        _leftCard.Child = projects;
        _leftCard.Padding = new Thickness(8, 12, 8, 8);
        _leftCard.Width = SideCardWidth;
        _leftCard.HorizontalAlignment = HorizontalAlignment.Left;
        _leftCard.VerticalAlignment = VerticalAlignment.Top;
        _leftCard.Margin = new Thickness(SideMargin, SideMargin, 0, SideMargin);
        AutomationProperties.SetAutomationId(_leftCard, "OpenCodeHomeProjectsCard");
        layout.Children.Add(_leftCard);

        // ---- Centre column ----
        _center.Margin = new Thickness(0, SideMargin, 0, 0);
        for (var i = 0; i < 4; i++) _center.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _center.RowDefinitions[2].Height = new GridLength(1, GridUnitType.Star);

        // Action margins preserve the 10px gaps without reserving a trailing gap for hidden settings in wide mode.
        var searchRow = new Grid();
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        SetIdentity(_search, "OpenCodeHomeSearch", "搜索会话、项目或 session ID");
        ToolTipService.SetToolTip(_search, "搜索（Ctrl+K）");
        var searchShortcut = new KeyboardAccelerator { Key = VirtualKey.K, Modifiers = VirtualKeyModifiers.Control };
        searchShortcut.Invoked += (_, e) => { if (IsAutomationsSelected && _focusAutomationsSearch is not null) _focusAutomationsSearch(); else _search.Focus(FocusState.Programmatic); e.Handled = true; };
        KeyboardAccelerators.Add(searchShortcut);
        _search.MinHeight = 36;
        searchRow.Children.Add(_search);
        _search.TextChanged += (_, _) =>
        {
            RefreshSessions();
            Search?.Invoke(this, new(_snapshot.Revision, SelectedProject, _search.Text));
        };
        var create = _createSession = new Button { Content = IconText("\uE710", "新建", 12), MinHeight = 36, Margin = new Thickness(10, 0, 0, 0), Style = OpenCodeInteractionUi.TryStyle("AccentButtonStyle") };
        SetIdentity(create, "OpenCodeHomeNewSession", "新建会话");
        ToolTipService.SetToolTip(create, "新建会话（/new）");
        create.Click += (_, _) => NewSession?.Invoke(this, Context());
        Grid.SetColumn(create, 1);
        searchRow.Children.Add(create);
        Grid.SetColumnSpan(_automationsTopBarHost, 2);
        searchRow.Children.Add(_automationsTopBarHost);
        Grid.SetColumn(_settingsHost, 2);
        searchRow.Children.Add(_settingsHost);
        Grid.SetRow(searchRow, 0);
        _center.Children.Add(searchRow);

        _chipScroller.Content = _chips;
        _chips.KeyDown += OnChipKeyDown;
        ScrollViewer.SetHorizontalScrollMode(_chipScroller, ScrollMode.Enabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(_chipScroller, ScrollBarVisibility.Hidden);
        ScrollViewer.SetVerticalScrollMode(_chipScroller, ScrollMode.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(_chipScroller, ScrollBarVisibility.Disabled);
        SetIdentity(_chipScroller, "OpenCodeHomeProjectChips", "按项目筛选");
        _chipRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _chipRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _chipRow.Children.Add(_chipScroller);
        SetIdentity(_projectOverflow, "OpenCodeHomeProjectOverflow", "更多项目和添加项目");
        Grid.SetColumn(_projectOverflow, 1);
        _chipRow.Children.Add(_projectOverflow);
        Grid.SetRow(_chipRow, 1);
        _center.Children.Add(_chipRow);

        SetIdentity(_sessions, "OpenCodeHomeSessions", "会话：已固定、需要你处理，然后按日期分组");
        ScrollViewer.SetHorizontalScrollMode(_sessions, ScrollMode.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(_sessions, ScrollBarVisibility.Disabled);
        _sessions.ItemClick += (_, args) =>
        {
            var container = args.ClickedItem as ListViewItem
                ?? _sessions.ContainerFromItem(args.ClickedItem) as ListViewItem;
            var contentTag = (args.ClickedItem as FrameworkElement)?.Tag;
            var row = OpenCodeHomeClick.Resolve(args.ClickedItem, container?.Tag, contentTag);
            if (row is not null)
                SessionRequested?.Invoke(this, new(_snapshot.Revision, row.Session));
        };
        Grid.SetRow(_sessions, 2);
        _center.Children.Add(_sessions);
        Grid.SetRow(_automationsBodyHost, 2);
        Grid.SetRowSpan(_automationsBodyHost, 2);
        _center.Children.Add(_automationsBodyHost);
        OpenCodeToolTheme.Apply(_message, OpenCodeToolTheme.Text(OpenCodeToolTheme.TextSecondary));
        var status = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        status.Children.Add(_loading);
        status.Children.Add(_message);
        _footer.Children.Add(status);
        SetIdentity(_clearFilters, "OpenCodeHomeClearFilters", "清除筛选，查看全部会话");
        _clearFilters.Click += (_, _) => ClearTransientFilters();
        _footer.Children.Add(_clearFilters);
        // Infinite scroll: no "load more" button. The list's own ScrollViewer drives the next-page request.
        _sessions.Loaded += (_, _) => AttachListScroller();
        Grid.SetRow(_footer, 3);
        _center.Children.Add(_footer);
        Grid.SetColumn(_center, 1);
        layout.Children.Add(_center);

        // ---- Right floating card: OpenCode identity only (H1/H2) ----
        _right.Margin = new Thickness(0, SideMargin, SideMargin, SideMargin);
        var identity = new StackPanel { Spacing = 10 };
        identity.Children.Add(_wordmarkHost);
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        line.Children.Add(_connectedDot);
        OpenCodeToolTheme.Apply(_connectionText, OpenCodeToolTheme.Text(OpenCodeToolTheme.TextSecondary, "CaptionTextBlockStyle"));
        line.Children.Add(_connectionText);
        identity.Children.Add(line);
        _connectionCard.Child = identity;
        _connectionCard.Padding = new Thickness(16, 18, 16, 14);
        _connectionCard.VerticalAlignment = VerticalAlignment.Top;
        AutomationProperties.SetAutomationId(_connectionCard, "OpenCodeHomeConnectionCard");
        _right.Children.Add(_connectionCard);
        Grid.SetColumn(_right, 2);
        layout.Children.Add(_right);

        Content = layout;
        SetConnection(null, false, null);
        SizeChanged += (_, _) => ApplyLayout();
        Loaded += (_, _) => { ApplyLayout(); RefreshSessions(); }; // Recompute local calendar groups after a cached view returns.
        Unloaded += (_, _) =>
        {
            _projectOverflow.Flyout?.Hide();
            foreach (var owner in _openSessionMenus.ToArray()) owner.ContextFlyout?.Hide();
            _openSessionMenus.Clear();
            AllowRowExits(false);
        };
        RebuildProjects();
        RefreshSessions();
        ApplyLayout();
    }

    /// <summary>Page-owned theme-aware wordmark (an Image of the OpenCode SVG); the view only places it.</summary>
    public void SetWordmark(UIElement wordmark) => _wordmarkHost.Child = wordmark;
    /// <summary>Page-owned settings entrances: search-row icon in narrow mode, bottom-right overlay in wide mode.</summary>
    public void SetSettingsButtons(Button narrowButton, Button wideButton)
    {
        _settingsHost.Content = narrowButton;
        _wideSettingsButton = wideButton;
        ApplySettingsButtonLayout();
    }

    public void SetAutomationsView(UIElement topBar, UIElement body, Action? focusSearch = null)
    {
        _automationsTopBarHost.Content = topBar;
        _automationsBodyHost.Content = body;
        _focusAutomationsSearch = focusSearch;
    }

    public void SetAutomationsCount(int count)
    {
        if (_automationsCount is not null)
            _automationsCount.Text = count > 0 ? count.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty;
    }

    /// <summary>Real connection facts only: server-reported version, live connected state, and the configured
    /// connection identity (e.g. "WSL · NixOS" / remote host). Unknown parts are omitted, never invented.</summary>
    /// <remarks><paramref name="version"/> is shown as given once it starts with a letter (the page passes
    /// "QoL v2.4.4" on OpenCode QoL: the wordmark above already says OpenCode); a bare number gets its "v".
    /// <paramref name="product"/> is the full product name for the tooltip and the narrator name.</remarks>
    public void SetConnection(string? version, bool connected, string? identity, string product = "OpenCode")
    {
        var parts = new List<string>();
        if (version is { Length: > 0 }) parts.Add(char.IsLetter(version[0]) ? version : "v" + version);
        if (identity is { Length: > 0 }) parts.Add(identity);
        if (!connected) parts.Add("未连接");
        var text = string.Join(" · ", parts);
        _connectionText.Text = text;
        var dot = connected ? Visibility.Visible : Visibility.Collapsed;
        _connectedDot.Visibility = dot;
        var name = product + " " + (connected ? "已连接" : "未连接") + (text.Length > 0 ? "，" + text : string.Empty);
        AutomationProperties.SetName(_connectionCard, name);
        ToolTipService.SetToolTip(_connectionCard, name);
    }

    public void SetSnapshot(OpenCodeHomeSnapshot snapshot, IReadOnlyList<string>? pinnedSessionIds = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var projectsChanged = !_snapshot.Projects.SequenceEqual(snapshot.Projects);
        // Own the collections, not the caller's mutable list containers. DTOs/records remain unchanged.
        _snapshot = snapshot with { Projects = snapshot.Projects.ToArray(), Sessions = snapshot.Sessions.ToArray(),
            ArchivedSessions = snapshot.ArchivedSessions?.ToArray() };
        _pinnedSessionIds = pinnedSessionIds?.ToArray() ?? Array.Empty<string>();
        if (SelectedProject is not null && !_snapshot.Projects.Any(project => project.Key == SelectedProject)) SelectedProject = null;
        if (projectsChanged) RebuildProjects();
        RefreshProjectBadges();
        RefreshSessions();
        if (_requestedRevision >= 0 && _snapshot.Revision > _requestedRevision
            && !(IsArchivedSelected ? _snapshot.ArchivedLoading : _snapshot.IsLoading)) _requestedRevision = -1;
        MaybeLoadMore();
    }

    /// <summary>The local calendar has no server event. Only the visible Home timer calls this.</summary>
    public void RefreshCalendar()
    {
        var day = DateTime.Today;
        var zone = TimeZoneInfo.Local.Id;
        if (day == _calendarDay && zone == _calendarZone) return;
        _calendarDay = day;
        _calendarZone = zone;
        RefreshSessions();
    }

    /// <summary>Latest list scroll metrics (from the ListView's ScrollViewer: view, size and extent changes).</summary>
    internal void OnListScrolled(double offset, double viewport, double extent)
    {
        _scroll = (offset, viewport, extent);
        MaybeLoadMore();
    }

    private void MaybeLoadMore()
    {
        if (IsAutomationsSelected || _reconcilingSessions || _openSessionMenus.Count > 0 || _requestedRevision >= 0 || !OpenCodeHomeInfiniteScroll.ShouldLoad(_scroll.Offset, _scroll.Viewport, _scroll.Extent,
            IsArchivedSelected ? _snapshot.HasMoreArchivedSessions : _snapshot.HasMoreSessions,
            IsArchivedSelected ? _snapshot.ArchivedLoading : _snapshot.IsLoading,
            IsArchivedSelected ? _snapshot.ArchivedLoadMoreFailed : _snapshot.LoadMoreFailed)) return;
        RequestMore();
    }

    private void RequestMore()
    {
        _requestedRevision = _snapshot.Revision;
        if (IsArchivedSelected) LoadMoreArchived?.Invoke(this, Context());
        else LoadMore?.Invoke(this, Context());
    }

    private void AttachListScroller()
    {
        if (_listScroller is null && FindScroller(_sessions) is { } scroller)
        {
            _listScroller = scroller;
            scroller.ViewChanged += (_, _) => ReadListScroller();
            scroller.SizeChanged += (_, _) => ReadListScroller();
            // Extent grows after layout when rows are appended; a short first page never raises ViewChanged.
            scroller.RegisterPropertyChangedCallback(ScrollViewer.ExtentHeightProperty, (_, _) => ReadListScroller());
        }
        ReadListScroller();
    }

    private void ReadListScroller()
    {
        if (_listScroller is { } scroller)
            OnListScrolled(scroller.VerticalOffset, scroller.ViewportHeight, scroller.ExtentHeight);
    }

    private static ScrollViewer? FindScroller(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer scroller) return scroller;
            if (FindScroller(child) is { } nested) return nested;
        }
        return null;
    }

    public void SetSelectedProject(OpenCodeHomeProjectKey? project) => SelectProject(project, notify: false);

    /// <summary>Keep useful Home searches, but repair stale zero-row filters after visiting another tab.</summary>
    internal void ResetTransientFiltersOnHomeReturn()
    {
        if (IsAutomationsSelected) { SelectProject(null, notify: true); return; }
        var rows = OpenCodeHomeProjection.Rows(_snapshot, SelectedProject, _search.Text,
            DateTimeOffset.UtcNow, TimeZoneInfo.Local, IsArchivedSelected, _pinnedSessionIds);
        if (rows.Count == 0 && HasTransientFilters) ClearTransientFilters();
    }

    private bool HasTransientFilters => IsArchivedSelected || IsAutomationsSelected || SelectedProject is not null || !string.IsNullOrWhiteSpace(_search.Text);

    private void ClearTransientFilters()
    {
        _search.Text = string.Empty;
        SelectProject(null, notify: true);
    }

    internal void FocusSearch()
    {
        if (IsAutomationsSelected && _focusAutomationsSearch is not null) _focusAutomationsSearch();
        else _search.Focus(FocusState.Programmatic);
    }

    /// <summary>Locate a loaded session without changing its data or the transcript's search behavior.</summary>
    internal void LocateSession(string sessionId, bool archived)
    {
        if (archived) SelectArchived();
        else SelectProject(null, notify: true);
        _search.Text = sessionId;
        RefreshSessions();
        FocusSearch();
    }

    private IEnumerable<OpenCodeHomeProject> DistinctProjects()
        => _snapshot.Projects.GroupBy(project => project.Key).Select(group => group.Last());

    private void RebuildProjects()
    {
        _refreshing = true;
        try
        {
            var existing = _projects.Items.OfType<ListViewItem>().Where(item => item.Tag is OpenCodeHomeProject)
                .ToDictionary(item => ((OpenCodeHomeProject)item.Tag!).Key);
            if (_allProjectsItem is null)
            {
                var (allItem, _, allCount) = ProjectItem(AllProjectsTag, "全部项目", null, "\uE8FD");
                _allProjectsItem = allItem;
                _allProjectsCount = allCount;
                SetIdentity(allItem, "OpenCodeHomeAllProjects", "全部项目");
            }
            if (_archivedItem is null)
            {
                var (archivedItem, _, archivedCount) = ProjectItem(ArchivedViewTag, "已归档", null, "\uE7B8");
                _archivedItem = archivedItem;
                _archivedCount = archivedCount;
                SetIdentity(archivedItem, "OpenCodeHomeArchived", "已归档");
            }
            if (_automationsItem is null)
            {
                var (automationsItem, _, automationsCount) = ProjectItem(AutomationsViewTag, "自动化", null, "\uE823");
                _automationsItem = automationsItem;
                _automationsCount = automationsCount;
                SetIdentity(_automationsItem, "OpenCodeHomeAutomations", "自动化");
            }
            var desired = new List<ListViewItem> { _allProjectsItem, _archivedItem, _automationsItem };
            var keys = new HashSet<OpenCodeHomeProjectKey>();
            foreach (var project in DistinctProjects())
            {
                keys.Add(project.Key);
                var name = ProjectName(project);
                if (!existing.TryGetValue(project.Key, out var item))
                {
                    var created = ProjectItem(project, name, project.Key.Directory, "\uE8B7");
                    item = created.Item;
                    _projectBadges[project.Key] = (created.Ring, created.Count);
                }
                else if (item.Content is Grid grid && grid.Children[1] is StackPanel labels)
                {
                    ((TextBlock)labels.Children[0]).Text = name;
                    if (labels.Children.Count > 1) AppFonts.Apply((TextBlock)labels.Children[1], AppFontSlot.Monospace);
                }
                item.Tag = project;
                AutomationProperties.SetName(item, name + "，" + project.Key.Directory);
                ToolTipService.SetToolTip(item, project.Key.Directory);
                desired.Add(item);
            }
            foreach (var key in _projectBadges.Keys.Where(key => !keys.Contains(key)).ToArray()) _projectBadges.Remove(key);
            for (var index = 0; index < desired.Count; index++)
            {
                var item = desired[index];
                var old = _projects.Items.IndexOf(item);
                if (old == index) continue;
                if (old >= 0) _projects.Items.RemoveAt(old);
                _projects.Items.Insert(index, item);
            }
            while (_projects.Items.Count > desired.Count) _projects.Items.RemoveAt(_projects.Items.Count - 1);
            _projects.SelectedItem = SelectedItemFor(SelectedProject);
        }
        finally { _refreshing = false; }
        RebuildChips();
    }

    private static string ProjectName(OpenCodeHomeProject project)
        => string.IsNullOrWhiteSpace(project.DisplayName) || project.DisplayName == project.Key.Directory
            ? OpenCodeHomeProjection.ShortName(project.Key.Directory) : project.DisplayName;

    private ListViewItem? SelectedItemFor(OpenCodeHomeProjectKey? key)
        => IsAutomationsSelected ? _automationsItem : IsArchivedSelected ? _archivedItem : key is null ? _allProjectsItem : _projects.Items.OfType<ListViewItem>()
            .FirstOrDefault(item => item.Tag is OpenCodeHomeProject project && project.Key == key);

    private static (ListViewItem Item, ProgressRing Ring, TextBlock Count) ProjectItem(object tag, string name, string? directory, string glyph)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tile = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center };
        OpenCodeToolTheme.Apply(tile, OpenCodeToolTheme.Border(OpenCodeToolTheme.SubtleSecondary));
        var icon = new FontIcon { Glyph = glyph, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        OpenCodeToolTheme.Apply(icon, OpenCodeToolTheme.Icon(OpenCodeToolTheme.TextSecondary));
        tile.Child = icon;
        grid.Children.Add(tile);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = Label(name, "BodyTextBlockStyle");
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.TextWrapping = TextWrapping.NoWrap;
        text.Children.Add(title);
        if (directory is not null)
        {
            var path = Label(directory, "CaptionTextBlockStyle");
            // 路径用用户选择的等宽字体（外观 › 等宽字体），不再写死族名；行随列表重建，取当前值即可。
            AppFonts.Apply(path, AppFontSlot.Monospace);
            path.TextTrimming = TextTrimming.CharacterEllipsis;
            path.TextWrapping = TextWrapping.NoWrap;
            OpenCodeToolTheme.Apply(path, OpenCodeToolTheme.Text(OpenCodeToolTheme.TextTertiary, "CaptionTextBlockStyle"));
            text.Children.Add(path);
        }
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var badges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var ring = new ProgressRing { Width = 12, Height = 12, IsActive = false, Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(ring, "有会话正在运行");
        var count = Label(string.Empty, "CaptionTextBlockStyle");
        OpenCodeToolTheme.Apply(count, OpenCodeToolTheme.Text(OpenCodeToolTheme.TextTertiary, "CaptionTextBlockStyle"));
        ToolTipService.SetToolTip(count, "已加载的会话数");
        badges.Children.Add(ring);
        badges.Children.Add(count);
        Grid.SetColumn(badges, 2);
        grid.Children.Add(badges);
        var item = new ListViewItem { Tag = tag, Content = grid, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 6, 8, 6) };
        return (item, ring, count);
    }

    private void RefreshProjectBadges()
    {
        var rows = OpenCodeHomeProjection.Rows(_snapshot, null, null, DateTimeOffset.Now, TimeZoneInfo.Local);
        if (_allProjectsCount is not null) _allProjectsCount.Text = rows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (_archivedCount is not null) _archivedCount.Text = !_snapshot.ArchivedLoaded ? string.Empty
            : (_snapshot.ArchivedSessions?.Count ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var (key, (ring, count)) in _projectBadges)
        {
            var own = rows.Where(row => row.Session.Project == key).ToArray();
            count.Text = own.Length == 0 ? string.Empty : own.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
            // Questions/protection may own the row's dominant glyph without cancelling its working fact.
            var working = own.Any(row => row.Session.Status?.Working == true);
            ring.IsActive = working;
            ring.Visibility = working ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>
    /// 窄宽度下的项目筛选：一行实心药丸（<see cref="ToggleButton"/>），选中的那一个整块填充强调色，其余为描边。
    /// 单选由这里维护：每次都按 <see cref="SelectedProject"/> 回填 <c>IsChecked</c>。
    /// 药丸按 key 就地复用（文字、顺序、选中态原地更新），实时刷新时键盘焦点留在原来的药丸上。
    /// 仍然只放一行：放不下的项目由右侧“…”原生菜单（含“添加项目”）兜住。
    /// </summary>
    private void RebuildChips()
    {
        if (_projectMenuOpen) { _projectChipsPending = true; return; }
        var projects = DistinctProjects().ToArray();
        // Keep the narrow filter to one compact row. Every remaining project stays reachable in the native menu.
        var visible = projects.Take(4).ToList();
        if (SelectedProject is not null && visible.All(project => project.Key != SelectedProject)
            && projects.FirstOrDefault(project => project.Key == SelectedProject) is { } selected)
        {
            if (visible.Count == 4) visible.RemoveAt(3);
            visible.Add(selected);
        }
        var desired = new List<(string Text, object Tag)> { ("全部", AllProjectsTag), ("已归档", ArchivedViewTag), ("自动化", AutomationsViewTag) };
        desired.AddRange(visible.Select(project => (ProjectName(project), (object)project.Key)));
        for (var index = 0; index < desired.Count; index++)
        {
            var (text, tag) = desired[index];
            var chip = _chips.Children.OfType<ToggleButton>().FirstOrDefault(existing => Equals(existing.Tag, tag));
            if (chip is null) { chip = Chip(tag); _chips.Children.Insert(index, chip); }
            else
            {
                var old = _chips.Children.IndexOf(chip);
                if (old != index) _chips.Children.Move((uint)old, (uint)index);
            }
            chip.Content = text;
            chip.IsChecked = IsSelectedTag(tag);
            AutomationProperties.SetName(chip, Equals(tag, AllProjectsTag) ? "全部项目" : text);
        }
        while (_chips.Children.Count > desired.Count) _chips.Children.RemoveAt(_chips.Children.Count - 1);
        var overflow = new MenuFlyout();
        foreach (var project in projects.Except(visible))
        {
            var entry = new MenuFlyoutItem { Text = ProjectName(project) };
            ToolTipService.SetToolTip(entry, project.Key.Directory);
            entry.Click += (_, _) => SelectProject(project.Key, notify: true);
            overflow.Items.Add(entry);
        }
        if (overflow.Items.Count > 0) overflow.Items.Add(new MenuFlyoutSeparator());
        var add = new MenuFlyoutItem { Text = "添加项目", Icon = new FontIcon { Glyph = "\uE710" } };
        add.Click += (_, _) => AddProject?.Invoke(this, Context());
        overflow.Items.Add(add);
        overflow.Opened += (_, _) => _projectMenuOpen = true;
        overflow.Closed += (_, _) =>
        {
            _projectMenuOpen = false;
            if (_projectChipsPending) { _projectChipsPending = false; RebuildChips(); }
        };
        _projectOverflow.Flyout = overflow;
    }

    private bool IsSelectedTag(object tag)
        => IsAutomationsSelected ? Equals(tag, AutomationsViewTag)
            : IsArchivedSelected ? Equals(tag, ArchivedViewTag)
            : SelectedProject is null ? Equals(tag, AllProjectsTag) : Equals(tag, SelectedProject);

    private ToggleButton Chip(object tag)
    {
        var chip = new ToggleButton { Tag = tag, CornerRadius = new CornerRadius(15), MinHeight = 30, Padding = new Thickness(12, 4, 12, 5) };
        if (tag is OpenCodeHomeProjectKey key) ToolTipService.SetToolTip(chip, key.Directory);
        if (Equals(tag, ArchivedViewTag)) SetIdentity(chip, "OpenCodeHomeArchivedChip", "已归档");
        if (Equals(tag, AutomationsViewTag)) SetIdentity(chip, "OpenCodeHomeAutomationsChip", "自动化");
        chip.Click += (_, _) =>
        {
            if (!IsSelectedTag(tag))
            {
                if (Equals(tag, AutomationsViewTag)) SelectAutomations();
                else if (Equals(tag, ArchivedViewTag)) SelectArchived();
                else SelectProject(tag as OpenCodeHomeProjectKey, notify: true);
            }
            // 单选：再点已选中的药丸不取消选中；选不了的项目（已不在快照里）也不留下选中外观。
            chip.IsChecked = IsSelectedTag(tag);
        };
        return chip;
    }

    /// <summary>左右方向键在药丸之间移动焦点，Home / End 到两端；Tab 逐个经过，回车 / 空格选择（按钮自带）。</summary>
    private void OnChipKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.KeyStatus.IsMenuKeyDown) return;
        var chips = _chips.Children.OfType<ToggleButton>().ToList();
        var current = chips.FindIndex(chip => chip.FocusState != FocusState.Unfocused);
        if (current < 0) return;
        var target = args.Key switch
        {
            VirtualKey.Left => current - 1,
            VirtualKey.Right => current + 1,
            VirtualKey.Home => 0,
            VirtualKey.End => chips.Count - 1,
            _ => -1,
        };
        if (target < 0 || target >= chips.Count) return;
        if (target != current) chips[target].Focus(FocusState.Keyboard);
        args.Handled = true;
    }

    private void SelectProject(OpenCodeHomeProjectKey? key, bool notify)
    {
        if (key is not null && !_snapshot.Projects.Any(project => project.Key == key)) return;
        var changedView = IsArchivedSelected || IsAutomationsSelected;
        IsArchivedSelected = false;
        IsAutomationsSelected = false;
        SelectedProject = key;
        RefreshSelection(changedView);
        if (notify) ProjectSelected?.Invoke(this, Context());
    }

    private void OnProjectSelectionChanged()
    {
        if (_refreshing) return;
        if (_projects.SelectedItem is ListViewItem { Tag: AutomationsViewTag }) SelectAutomations();
        else if (_projects.SelectedItem is ListViewItem { Tag: ArchivedViewTag }) SelectArchived();
        else if (_projects.SelectedItem is ListViewItem { Tag: OpenCodeHomeProject project }) SelectProject(project.Key, notify: true);
        else if (_projects.SelectedItem is ListViewItem { Tag: AllProjectsTag }) SelectProject(null, notify: true);
    }

    private void SelectArchived()
    {
        var changedView = !IsArchivedSelected || IsAutomationsSelected;
        IsArchivedSelected = true;
        IsAutomationsSelected = false;
        SelectedProject = null;
        RefreshSelection(changedView);
        ArchivedSelected?.Invoke(this, Context());
    }

    public void SelectAutomations(bool notify = true)
    {
        var changedView = !IsAutomationsSelected;
        IsAutomationsSelected = true;
        IsArchivedSelected = false;
        SelectedProject = null;
        RefreshSelection(changedView);
        if (notify) AutomationsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshSelection(bool changedView)
    {
        var automations = IsAutomationsSelected;
        _search.Visibility = automations ? Visibility.Collapsed : Visibility.Visible;
        _createSession.Visibility = automations ? Visibility.Collapsed : Visibility.Visible;
        _sessions.Visibility = automations ? Visibility.Collapsed : Visibility.Visible;
        _footer.Visibility = automations ? Visibility.Collapsed : Visibility.Visible;
        _automationsTopBarHost.Visibility = automations ? Visibility.Visible : Visibility.Collapsed;
        _automationsBodyHost.Visibility = automations ? Visibility.Visible : Visibility.Collapsed;
        if (changedView)
        {
            _requestedRevision = -1;
            _scroll = default;
            foreach (var owner in _openSessionMenus.ToArray()) owner.ContextFlyout?.Hide();
            var allow = _allowRowExits;
            AllowRowExits(false);
            AllowRowExits(allow);
            foreach (var item in _sessions.Items.OfType<ListViewItem>().Where(item => item.Tag is not OpenCodeHomeSessionRow).ToArray())
            {
                if (item.Tag is { } tag) _headerCounts.Remove(tag);
                _sessions.Items.Remove(item);
            }
        }
        _refreshing = true;
        try { _projects.SelectedItem = SelectedItemFor(SelectedProject); }
        finally { _refreshing = false; }
        RebuildChips();
        if (!automations) RefreshSessions();
        if (changedView)
        {
            if (!automations) _listScroller?.ChangeView(null, 0, null, true);
            AutomationsVisibilityChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private OpenCodeHomeContextEventArgs Context() => new(_snapshot.Revision, SelectedProject);

    private void ApplyLayout()
    {
        var width = ActualWidth;
        _narrow = width > 0 && width < WideThreshold;
        ApplySettingsButtonLayout();
        var side = _narrow ? Visibility.Collapsed : Visibility.Visible;
        _leftCard.Visibility = side;
        _right.Visibility = side;
        _chipScroller.Visibility = _narrow ? Visibility.Visible : Visibility.Collapsed;
        _chipRow.Visibility = _chipScroller.Visibility;
        _center.Width = width <= 0 ? CenterMaxWidth
            : Math.Max(0, _narrow ? width - 2 * 40 : Math.Min(CenterMaxWidth, width - 2 * SideColumnWidth - CenterPadding));
        var height = ActualHeight;
        if (height > 0) _leftCard.MaxHeight = Math.Max(0, height - 2 * SideMargin);
    }

    private void ApplySettingsButtonLayout()
    {
        if (_settingsHost.Content is not Button narrowButton || _wideSettingsButton is not { } wideButton) return;
        var shown = _narrow ? narrowButton : wideButton;
        var hidden = _narrow ? wideButton : narrowButton;
        var focusState = hidden.FocusState;
        hidden.Visibility = Visibility.Collapsed;
        hidden.IsTabStop = false;
        _settingsHost.Visibility = _narrow ? Visibility.Visible : Visibility.Collapsed;
        shown.Visibility = Visibility.Visible;
        shown.IsTabStop = true;
        // Keep keyboard/Narrator focus on the same action when resizing replaces its visual entrance.
        if (focusState != FocusState.Unfocused) shown.Focus(focusState);
    }

    private void RefreshSessions()
    {
        _search.PlaceholderText = IsArchivedSelected ? "搜索已归档会话、项目或 session ID" : "搜索会话、项目或 session ID";
        AutomationProperties.SetName(_search, _search.PlaceholderText);
        AutomationProperties.SetName(_sessions, IsArchivedSelected ? "已归档会话" : "会话：已固定、需要你处理，然后按日期分组");
        if (!_reconcilingSessions) PreserveSessionViewport(RefreshSessionsCore);
    }

    private void PreserveSessionViewport(Action update)
    {
        if (_reconcilingSessions) { update(); return; }
        var focused = XamlRoot is null ? null : FocusManager.GetFocusedElement(XamlRoot) as Control;
        var focusState = focused?.FocusState ?? FocusState.Unfocused;
        ListViewItem? anchor = null;
        var anchorTop = 0d;
        if (_listScroller is { } scroller)
            foreach (var item in _sessions.Items.OfType<ListViewItem>().Where(item => item.IsLoaded && item.Tag is OpenCodeHomeSessionRow))
            {
                var top = item.TransformToVisual(scroller).TransformPoint(new Windows.Foundation.Point()).Y;
                if (top + item.ActualHeight <= 0 || top >= scroller.ViewportHeight) continue;
                anchor = item;
                anchorTop = top;
                break;
            }
        _reconcilingSessions = true;
        try
        {
            update();
            _sessions.UpdateLayout();
            if (anchor is { IsLoaded: true } && _sessions.Items.Contains(anchor) && _listScroller is { } current)
            {
                var top = anchor.TransformToVisual(current).TransformPoint(new Windows.Foundation.Point()).Y;
                var delta = top - anchorTop;
                if (Math.Abs(delta) > 0.5) current.ChangeView(null, current.VerticalOffset + delta, null, true);
            }
            // Moving a native own-container item can clear its keyboard focus. Restore that exact
            // control only; never focus a different row or take focus from an open popup/search box.
            var currentFocus = XamlRoot is null ? null : FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
            if (focused is { IsLoaded: true, FocusState: FocusState.Unfocused } && focusState != FocusState.Unfocused
                && IsSessionFocus(focused) && (currentFocus is null || IsSessionFocus(currentFocus))) focused.Focus(focusState);
        }
        finally { _reconcilingSessions = false; }
    }

    private bool IsSessionFocus(DependencyObject element)
    {
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
            if (ReferenceEquals(current, _sessions)) return true;
        return false;
    }

    private void RefreshSessionsCore()
    {
        var now = DateTimeOffset.UtcNow;
        var rows = OpenCodeHomeProjection.Rows(_snapshot, SelectedProject, _search.Text, now, TimeZoneInfo.Local, IsArchivedSelected, _pinnedSessionIds);
        if (_openSessionMenus.Count > 0)
        {
            // Keep the popup's native owner in place until it closes. Its target metadata and live
            // indicators still update, and commands validate the latest source/catalog on invocation.
            foreach (var item in _sessions.Items.OfType<ListViewItem>())
                if (item.Tag is OpenCodeHomeSessionRow old
                    && rows.FirstOrDefault(row => SessionKey(row).Equals(SessionKey(old))) is { } row)
                    SessionItem(row, now, item);
            return;
        }
        // Real deletion/archive leaves the source snapshot; filters and search do not animate as deletions.
        // Reconcile only after the exit, so a concurrent SSE snapshot cannot pull the row out mid-animation.
        if (_removingSessions.Count > 0) return;
        var removed = _allowRowExits && IsLoaded ? _sessions.Items.OfType<ListViewItem>().Where(item => item.Tag is OpenCodeHomeSessionRow old
            && !_snapshot.Sessions.Concat(_snapshot.ArchivedSessions ?? Array.Empty<OpenCodeHomeSession>())
                .Any(session => session.Project.SourceId == old.Session.Project.SourceId && session.Info.Id == old.Session.Info.Id)).ToArray()
            : Array.Empty<ListViewItem>();
        var exitGeneration = _rowExitGeneration;
        foreach (var item in removed) _removingSessions.Add(item);
        foreach (var item in removed)
            FluentCode.Motion.ActionFeedback.AnimateOut(item, () =>
            {
                if (exitGeneration != _rowExitGeneration || !_allowRowExits) return;
                PreserveSessionViewport(() =>
                {
                    _sessions.Items.Remove(item);
                    _removingSessions.Remove(item);
                });
                if (_removingSessions.Count == 0)
                {
                    _rowExitTimer?.Stop();
                    DispatcherQueue.TryEnqueue(RefreshSessions);
                }
            });
        if (removed.Length > 0 && _removingSessions.Count > 0)
        {
            // A replaced/cancelled Composition animation need not deliver its callback.
            // Bound that wait so live snapshots can never wedge reconciliation forever.
            if (_rowExitTimer is null)
            {
                _rowExitTimer = DispatcherQueue.CreateTimer();
                _rowExitTimer.IsRepeating = false;
                _rowExitTimer.Interval = TimeSpan.FromSeconds(1);
                _rowExitTimer.Tick += (_, _) => CompletePendingRowExits();
            }
            _rowExitTimer.Start();
            return;
        }
        // Reconcile native item containers instead of clearing them on every SSE/status snapshot.
        // Equal rows retain their content/focus; pagination appends without resetting the list scroll.
        var desired = new List<(object Key, OpenCodeHomeSessionRow? Row)>();
        var counts = new Dictionary<object, int>();
        object? previous = null;
        foreach (var row in rows)
        {
            object section = IsArchivedSelected ? ArchivedViewTag : row.IsPinned ? PinnedKey : row.NeedsAttention ? AttentionKey : row.DateGroup;
            if (!Equals(section, previous))
            {
                desired.Add((section, null));
                previous = section;
            }
            counts[section] = counts.GetValueOrDefault(section) + 1;
            desired.Add((SessionKey(row), row));
        }
        // Inline tail row: a small ring while the next page loads, or a quiet failure row with an explicit retry.
        if (IsArchivedSelected)
        {
            if (_snapshot.ArchivedLoading && _snapshot.ArchivedLoaded) desired.Add((LoadingMoreKey, null));
            else if (!_snapshot.ArchivedLoading && (_snapshot.ArchivedLoadMoreFailed
                || !_snapshot.ArchivedLoaded && _snapshot.ArchivedMessage is not null)) desired.Add((LoadMoreFailedKey, null));
        }
        else if (_snapshot.IsLoadingMore) desired.Add((LoadingMoreKey, null));
        else if (_snapshot.LoadMoreFailed && _snapshot.HasMoreSessions) desired.Add((LoadMoreFailedKey, null));
        for (var index = 0; index < desired.Count; index++)
        {
            var (key, row) = desired[index];
            var existing = -1;
            for (var candidate = index; candidate < _sessions.Items.Count; candidate++)
                if (_sessions.Items[candidate] is ListViewItem item && Equals(ItemKey(item), key)) { existing = candidate; break; }
            ListViewItem current;
            if (existing >= 0)
            {
                current = (ListViewItem)_sessions.Items[existing];
                if (existing != index) { _sessions.Items.RemoveAt(existing); _sessions.Items.Insert(index, current); }
                if (row is not null && !Equals(current.Tag, row)) SessionItem(row, now, current);
            }
            else
            {
                current = row is not null ? SessionItem(row, now) : key is LoadingMoreKey or LoadMoreFailedKey ? TailItem(key) : HeaderItem(key);
                _sessions.Items.Insert(index, current);
            }
            if (row is null && _headerCounts.TryGetValue(key, out var count))
            {
                count.Text = counts[key].ToString(System.Globalization.CultureInfo.InvariantCulture);
                AutomationProperties.SetName(current, GroupLabel(key) + "，" + count.Text + " 个会话");
            }
            // One continuous attention card in the same scrolling/reconciled native list as the date groups.
            if (Equals(key, AttentionKey) || row is { NeedsAttention: true, IsPinned: false })
            {
                current.Style = ThemeStyle("ListViewItem", ("Background", "CardBackgroundFillColorDefaultBrush"));
                current.CornerRadius = Equals(key, AttentionKey) ? new CornerRadius(8, 8, 0, 0)
                    : index + 1 == desired.Count || desired[index + 1].Row?.NeedsAttention != true
                        ? new CornerRadius(0, 0, 8, 8) : new CornerRadius(0);
            }
            else { current.Style = null; current.CornerRadius = new CornerRadius(0); }
        }
        while (_sessions.Items.Count > desired.Count)
        {
            if (_sessions.Items[^1] is ListViewItem { Tag: { } tag } && tag is not OpenCodeHomeSessionRow) _headerCounts.Remove(tag);
            _sessions.Items.RemoveAt(_sessions.Items.Count - 1);
        }
        // The footer ring is for the catalog/first load; the next page shows its own inline tail row instead.
        var catalogLoading = _snapshot.IsLoading && !_snapshot.IsLoadingMore;
        if (IsArchivedSelected) catalogLoading = _snapshot.ArchivedLoading && !_snapshot.ArchivedLoaded;
        _loading.IsActive = catalogLoading;
        _loading.Visibility = catalogLoading ? Visibility.Visible : Visibility.Collapsed;
        _message.Text = IsArchivedSelected ? _snapshot.ArchivedMessage ?? (_snapshot.ArchivedLoading ? "正在读取已归档会话…"
            : rows.Count > 0 ? string.Empty : _search.Text.Trim().Length > 0 ? "没有匹配的已加载归档会话" : "暂无已归档会话")
            : _snapshot.StatusMessage ?? (rows.Count > 0 || _snapshot.IsLoadingMore ? string.Empty
            : _snapshot.IsLoading ? "正在加载会话…" : _search.Text.Length > 0 ? "没有匹配的已加载会话" : "暂无已加载会话");
        _message.Visibility = _message.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        var emptyFiltered = rows.Count == 0 && HasTransientFilters;
        _clearFilters.Visibility = emptyFiltered ? Visibility.Visible : Visibility.Collapsed;
        if (emptyFiltered && !catalogLoading && (IsArchivedSelected ? _snapshot.ArchivedMessage : _snapshot.StatusMessage) is null)
        {
            _message.Text = "当前筛选下没有会话。清除筛选可查看全部已加载会话。";
            _message.Visibility = Visibility.Visible;
        }
    }

    private ListViewItem HeaderItem(object key)
    {
        var attention = Equals(key, AttentionKey);
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var label = Label(GroupLabel(key), "BodyStrongTextBlockStyle");
        if (attention) OpenCodeToolTheme.Apply(label, OpenCodeToolTheme.Text(OpenCodeToolTheme.Caution, "BodyStrongTextBlockStyle"));
        // 分组标题的无障碍角色：原生分组容器见 A49 说明（本列表按 key 就地复用容器，换成分组数据源会丢焦点/滚动/退场动画，
        // 故保留现状）。这里退一步：把分组名标成二级标题（TextBlock 的 peer 会如实上报 HeadingLevel），
        // 再加上下面 RefreshSessions 里设的“今天，3 个会话”名称——讲述人读到的是分组名与数量，而不是一个可点击的会话。
        AutomationProperties.SetHeadingLevel(label, AutomationHeadingLevel.Level2);
        header.Children.Add(label);
        var count = Label(string.Empty, "CaptionTextBlockStyle");
        OpenCodeToolTheme.Apply(count, OpenCodeToolTheme.Text(OpenCodeToolTheme.TextTertiary, "CaptionTextBlockStyle"));
        header.Children.Add(count);
        _headerCounts[key] = count;
        var item = new ListViewItem { Tag = key, Content = header, IsHitTestVisible = false, IsTabStop = false, Padding = new Thickness(12, 14, 12, 4) };
        AutomationProperties.SetAutomationId(item, attention ? "OpenCodeHomeAttentionHeader"
            : Equals(key, ArchivedViewTag) ? "OpenCodeHomeArchivedHeader"
            : Equals(key, PinnedKey) ? "OpenCodeHomePinnedHeader" : "OpenCodeHomeDateHeader");
        return item;
    }

    private ListViewItem TailItem(object key)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        var item = new ListViewItem { Tag = key, Content = panel, IsTabStop = false, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(12, 10, 12, 14) };
        if (Equals(key, LoadingMoreKey))
        {
            // Native ProgressRing: honours the system reduced-motion setting on its own.
            panel.Children.Add(new ProgressRing { IsActive = true, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center });
            var text = Label("正在加载更多会话…", "CaptionTextBlockStyle");
            OpenCodeToolTheme.Apply(text, OpenCodeToolTheme.Text(OpenCodeToolTheme.TextSecondary, "CaptionTextBlockStyle"));
            panel.Children.Add(text);
            item.IsHitTestVisible = false;
            AutomationProperties.SetAutomationId(item, "OpenCodeHomeLoadingMore");
            AutomationProperties.SetName(item, "正在加载更多会话");
            return item;
        }
        var failed = Label("加载失败", "CaptionTextBlockStyle");
        OpenCodeToolTheme.Apply(failed, OpenCodeToolTheme.Text(OpenCodeToolTheme.TextSecondary, "CaptionTextBlockStyle"));
        panel.Children.Add(failed);
        var dot = Label("·", "CaptionTextBlockStyle");
        OpenCodeToolTheme.Apply(dot, OpenCodeToolTheme.Text(OpenCodeToolTheme.TextTertiary, "CaptionTextBlockStyle"));
        panel.Children.Add(dot);
        var reread = IsArchivedSelected && (!_snapshot.ArchivedLoaded || !_snapshot.HasMoreArchivedSessions);
        var retry = new HyperlinkButton { Content = reread ? "重新读取" : IsArchivedSelected ? "重试加载更多" : "重试",
            Padding = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        SetIdentity(retry, "OpenCodeHomeLoadMoreRetry", "重试加载更多会话");
        if (reread) SetIdentity(retry, "OpenCodeHomeArchivedRetry", "重新读取已归档会话");
        retry.Click += (_, _) =>
        {
            if (IsArchivedSelected && (!_snapshot.ArchivedLoaded || !_snapshot.HasMoreArchivedSessions)) RefreshArchived?.Invoke(this, Context());
            else RequestMore();
        }; // Explicit user retry only; failures never re-arm the automatic trigger.
        panel.Children.Add(retry);
        AutomationProperties.SetAutomationId(item, "OpenCodeHomeLoadMoreFailed");
        AutomationProperties.SetName(item, "加载更多会话失败");
        return item;
    }

    private static object SessionKey(OpenCodeHomeSessionRow row) => (row.Session.Project.SourceId, row.Session.Info.Id);
    private static object? ItemKey(ListViewItem item) => item.Tag is OpenCodeHomeSessionRow row ? SessionKey(row) : item.Tag;

    private ListViewItem SessionItem(OpenCodeHomeSessionRow row, DateTimeOffset now, ListViewItem? item = null)
    {
        if (item is not null)
        {
            UpdateSessionItem(row, now, item);
            return item;
        }
        var grid = new Grid { Tag = row, ColumnSpacing = 12, Padding = new Thickness(0, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MaxWidth = 200 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var working = row.Tone is OpenCodeHomeTone.Working or OpenCodeHomeTone.WorkingNeedsAction;
        FrameworkElement indicator;
        if (working)
        {
            var ring = new ProgressRing { IsActive = true, Width = 16, Height = 16 };
            if (row.Tone == OpenCodeHomeTone.WorkingNeedsAction) OpenCodeToolTheme.Apply(ring, OpenCodeToolTheme.Ring(OpenCodeToolTheme.Caution));
            indicator = ring;
        }
        else
        {
            var icon = new FontIcon { FontSize = 14, Glyph = row.Tone switch
            {
                OpenCodeHomeTone.Succeeded => "\uE73E", OpenCodeHomeTone.Failed => "\uEA39",
                OpenCodeHomeTone.Interrupted => "\uE711", OpenCodeHomeTone.NeedsAction => "\uE7BA",
                OpenCodeHomeTone.QuestionBlocked => "\uE897",
                OpenCodeHomeTone.Unread => "\uE8F2", _ => "\uE8A5",
            } };
            var brush = row.Tone switch
            {
                OpenCodeHomeTone.Succeeded => OpenCodeToolTheme.Success,
                OpenCodeHomeTone.Failed => OpenCodeToolTheme.Critical,
                OpenCodeHomeTone.NeedsAction or OpenCodeHomeTone.Interrupted or OpenCodeHomeTone.QuestionBlocked => OpenCodeToolTheme.Caution,
                _ => OpenCodeToolTheme.TextSecondary,
            };
            OpenCodeToolTheme.Apply(icon, OpenCodeToolTheme.Icon(brush));
            indicator = icon;
        }
        indicator.VerticalAlignment = VerticalAlignment.Center;
        var status = row.IsArchived ? "已归档" : ToneLabel(row.Tone) + (row.IsUnread ? "，未读" : row.Session.Status?.CompletedAt is not null ? "，已查看" : string.Empty);
        AutomationProperties.SetName(indicator, status);
        ToolTipService.SetToolTip(indicator, status);
        // One dominant indicator: unread replaces terminal outcome; questions/protection/spinners win.
        var badges = new Grid { ColumnSpacing = 4, VerticalAlignment = VerticalAlignment.Center };
        badges.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        indicator.HorizontalAlignment = HorizontalAlignment.Center;
        indicator.Visibility = row.ShowStatusIndicator ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetAutomationId(indicator, "OpenCodeHomeStatus");
        badges.Children.Add(new ContentControl { Content = indicator, Tag = "session-action-feedback", Width = 20, Height = 20,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center });
        var unread = Dot(OpenCodeToolTheme.Accent, 6);
        unread.HorizontalAlignment = HorizontalAlignment.Center;
        unread.Visibility = row.ShowUnreadIndicator ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetAutomationId(unread, "OpenCodeHomeUnread");
        AutomationProperties.SetName(unread, status);
        ToolTipService.SetToolTip(unread, status);
        badges.Children.Add(unread);
        grid.Children.Add(badges);
        var titleStyle = row.NeedsAttention ? "BodyStrongTextBlockStyle" : "BodyTextBlockStyle";
        var title = Label(row.Title, titleStyle);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.TextWrapping = TextWrapping.NoWrap;
        Grid.SetColumn(title, 1);
        grid.Children.Add(title);
        var project = Label(row.ProjectName + (row.IsArchived ? " · 已归档" : ""), "CaptionTextBlockStyle");
        project.TextTrimming = TextTrimming.CharacterEllipsis;
        project.TextWrapping = TextWrapping.NoWrap;
        OpenCodeToolTheme.Apply(project, OpenCodeToolTheme.Text(OpenCodeToolTheme.TextTertiary, "CaptionTextBlockStyle"));
        Grid.SetColumn(project, 2);
        grid.Children.Add(project);
        var time = Label("", "CaptionTextBlockStyle");
        var timestamp = new OpenCodeTimestampView(time);
        time.Tag = timestamp;
        var updated = row.IsArchived ? row.ArchivedAt : OpenCodeHomeProjection.DisplayTimestamp(row);
        timestamp.Bind(updated, now, updated is null ? OpenCodeHomeProjection.TimeLabel(row, now) : "");
        time.HorizontalAlignment = HorizontalAlignment.Right;
        OpenCodeToolTheme.Apply(time, OpenCodeToolTheme.Text(row.Tone == OpenCodeHomeTone.QuestionBlocked ? OpenCodeToolTheme.Caution
            : working ? OpenCodeToolTheme.Accent : OpenCodeToolTheme.TextTertiary, "CaptionTextBlockStyle"));
        AutomationProperties.SetAutomationId(time, "OpenCodeHomeTime");
        Grid.SetColumn(time, 3);
        grid.Children.Add(time);
        var pin = new FontIcon { Glyph = "\uE718", FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
            Visibility = row.IsPinned ? Visibility.Visible : Visibility.Collapsed };
        OpenCodeToolTheme.Apply(pin, OpenCodeToolTheme.Icon(OpenCodeToolTheme.TextSecondary));
        AutomationProperties.SetAutomationId(pin, "OpenCodeHomePinned");
        AutomationProperties.SetName(pin, "已固定");
        ToolTipService.SetToolTip(pin, "已固定");
        Grid.SetColumn(pin, 4);
        grid.Children.Add(pin);
        if (item is null)
        {
            item = new ListViewItem { HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 36, Padding = new Thickness(12, 4, 12, 4) };
            item.ContextFlyout = CreateSessionMenu(item);
            var owner = item;
            item.KeyDown += (_, e) =>
            {
                var action = e.Key switch { VirtualKey.F2 => OpenCodeHomeSessionAction.Rename, VirtualKey.Delete => OpenCodeHomeSessionAction.Delete, _ => (OpenCodeHomeSessionAction?)null };
                if (action is { } choice && owner.Tag is OpenCodeHomeSessionRow current
                    && CanRequestSessionAction?.Invoke(_snapshot.Revision, current.Session, choice) == true)
                {
                    SessionActionRequested?.Invoke(this, new(_snapshot.Revision, current.Session, choice));
                    e.Handled = true;
                }
            };
        }
        item.Tag = row;
        item.Content = grid;
        AutomationProperties.SetName(item, row.Title + "，" + row.ProjectName + "，" + status + (row.IsPinned ? "，已固定" : ""));
        ToolTipService.SetToolTip(item, row.Session.Project.Directory + Environment.NewLine + row.Session.Info.Id);
        return item;
    }

    private void UpdateSessionItem(OpenCodeHomeSessionRow row, DateTimeOffset now, ListViewItem item)
    {
        var grid = (Grid)item.Content!;
        var badges = (Grid)grid.Children[0];
        var feedback = (ContentControl)badges.Children[0];
        var working = row.Tone is OpenCodeHomeTone.Working or OpenCodeHomeTone.WorkingNeedsAction;
        // Retain the native row grid, labels, unread dot, feedback host and a running ring. Only
        // switch the indicator control when its kind changes, not on every refreshed DTO/status.
        if (working && feedback.Content is not ProgressRing)
            feedback.Content = new ProgressRing { Width = 16, Height = 16 };
        else if (!working && feedback.Content is not FontIcon)
            feedback.Content = new FontIcon { FontSize = 14 };
        var indicator = (FrameworkElement)feedback.Content!;
        if (indicator is ProgressRing ring)
        {
            ring.IsActive = true;
            OpenCodeToolTheme.Apply(ring, OpenCodeToolTheme.Ring(row.Tone == OpenCodeHomeTone.WorkingNeedsAction
                ? OpenCodeToolTheme.Caution : OpenCodeToolTheme.Accent));
        }
        else if (indicator is FontIcon icon)
        {
            icon.Glyph = row.Tone switch
            {
                OpenCodeHomeTone.Succeeded => "\uE73E", OpenCodeHomeTone.Failed => "\uEA39",
                OpenCodeHomeTone.Interrupted => "\uE711", OpenCodeHomeTone.NeedsAction => "\uE7BA",
                OpenCodeHomeTone.QuestionBlocked => "\uE897", OpenCodeHomeTone.Unread => "\uE8F2", _ => "\uE8A5",
            };
            OpenCodeToolTheme.Apply(icon, OpenCodeToolTheme.Icon(row.Tone switch
            {
                OpenCodeHomeTone.Succeeded => OpenCodeToolTheme.Success,
                OpenCodeHomeTone.Failed => OpenCodeToolTheme.Critical,
                OpenCodeHomeTone.NeedsAction or OpenCodeHomeTone.Interrupted or OpenCodeHomeTone.QuestionBlocked => OpenCodeToolTheme.Caution,
                _ => OpenCodeToolTheme.TextSecondary,
            }));
        }
        indicator.VerticalAlignment = VerticalAlignment.Center;
        indicator.HorizontalAlignment = HorizontalAlignment.Center;
        indicator.Visibility = row.ShowStatusIndicator ? Visibility.Visible : Visibility.Collapsed;
        var status = row.IsArchived ? "已归档" : ToneLabel(row.Tone) + (row.IsUnread ? "，未读" : row.Session.Status?.CompletedAt is not null ? "，已查看" : string.Empty);
        AutomationProperties.SetAutomationId(indicator, "OpenCodeHomeStatus");
        AutomationProperties.SetName(indicator, status);
        ToolTipService.SetToolTip(indicator, status);
        var unread = (Border)badges.Children[1];
        unread.Visibility = row.ShowUnreadIndicator ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(unread, status);
        ToolTipService.SetToolTip(unread, status);
        var title = (TextBlock)grid.Children[1];
        title.Text = row.Title;
        title.Style = OpenCodeInteractionUi.TryStyle(row.NeedsAttention ? "BodyStrongTextBlockStyle" : "BodyTextBlockStyle");
        ((TextBlock)grid.Children[2]).Text = row.ProjectName + (row.IsArchived ? " · 已归档" : "");
        var time = (TextBlock)grid.Children[3];
        var updated = row.IsArchived ? row.ArchivedAt : OpenCodeHomeProjection.DisplayTimestamp(row);
        ((OpenCodeTimestampView)time.Tag!).Bind(updated, now, updated is null ? OpenCodeHomeProjection.TimeLabel(row, now) : "");
        OpenCodeToolTheme.Apply(time, OpenCodeToolTheme.Text(row.Tone == OpenCodeHomeTone.QuestionBlocked ? OpenCodeToolTheme.Caution
            : working ? OpenCodeToolTheme.Accent : OpenCodeToolTheme.TextTertiary, "CaptionTextBlockStyle"));
        grid.Children[4].Visibility = row.IsPinned ? Visibility.Visible : Visibility.Collapsed;
        grid.Tag = row;
        item.Tag = row;
        AutomationProperties.SetName(item, row.Title + "，" + row.ProjectName + "，" + status + (row.IsPinned ? "，已固定" : ""));
        ToolTipService.SetToolTip(item, row.Session.Project.Directory + Environment.NewLine + row.Session.Info.Id);
    }

    // Shared context-menu shape: list 复制会话链接 · 归档此会话; bottom row 重命名 · 复制 ID · 删除 (short cell labels).
    internal void ShowRenameSuccess(string id)
    {
        var row = _sessions.Items.OfType<ListViewItem>().FirstOrDefault(item => item.Tag is OpenCodeHomeSessionRow session && session.Session.Info.Id == id);
        if (row?.Content is Grid grid && grid.Children.OfType<Grid>().FirstOrDefault() is { } badges
            && badges.Children.OfType<ContentControl>().FirstOrDefault(control => control.Tag is "session-action-feedback") is { } feedback)
            FluentCode.Motion.ActionFeedback.Success(feedback, "已保存会话名称");
        else FluentCode.Motion.ActionFeedback.Announce(this, "已保存会话名称");
    }

    // Fluent order confirmed by the user: edit actions first, destructive delete last (rightmost in the row).
    private FlyoutBase CreateSessionMenu(ListViewItem owner)
    {
        var menu = OpenCodeContextMenu.Create(_ =>
        {
            // Native context flyout does not activate/select the row. Resolve its reconciled current Tag,
            // not a previously captured row or hidden SessionList selection, and make no reads here.
            var target = (owner.Tag as OpenCodeHomeSessionRow)?.Session;
            var revision = _snapshot.Revision;
            OpenCodeContextCommand Command(OpenCodeHomeSessionAction action, string label, string glyph)
            {
                var enabled = target is not null && CanRequestSessionAction?.Invoke(revision, target, action) == true;
                return new(label, glyph, () =>
                {
                    // A cosmetic snapshot revision must not invalidate an open menu. Its exact
                    // source/project/session identity must still match; use the latest accepted row.
                    if (target is not null && owner.Tag is OpenCodeHomeSessionRow current
                        && current.Session.Project == target.Project && current.Session.Info.Id == target.Info.Id
                        && CanRequestSessionAction?.Invoke(_snapshot.Revision, current.Session, action) == true)
                        SessionActionRequested?.Invoke(this, new(_snapshot.Revision, current.Session, action));
                })
                {
                    Enabled = enabled, AutomationId = "OpenCodeHomeMenu" + action,
                    Description = enabled ? null : "会话忙碌或列表已变化",
                };
            }
            return new OpenCodeContextCommand?[]
            {
                Command(OpenCodeHomeSessionAction.CopyLink, "复制会话链接", "\uE71B"),
                Command(OpenCodeHomeSessionAction.TogglePin,
                    (owner.Tag as OpenCodeHomeSessionRow)?.IsPinned == true ? "取消固定" : "固定会话",
                    (owner.Tag as OpenCodeHomeSessionRow)?.IsPinned == true ? "\uE77A" : "\uE718"),
                Command(OpenCodeHomeSessionAction.Rename, "重命名", "\uE8AC") with { Row = true, Accelerator = "F2" },
                Command(OpenCodeHomeSessionAction.CopyId, "复制 ID", "\uE8C8") with { Row = true },
                Command(OpenCodeHomeSessionAction.Delete, "删除", "\uE74D") with { Row = true, Accelerator = "Del", Critical = true },
                target?.Info.IsArchived == true ? Command(OpenCodeHomeSessionAction.Unarchive, "取消归档", "\uE7B8")
                    : Command(OpenCodeHomeSessionAction.Archive, "归档此会话", "\uE7B8"),
            };
        });
        menu.Opened += (_, _) => _openSessionMenus.Add(owner);
        menu.Closed += (_, _) => { _openSessionMenus.Remove(owner); RefreshSessions(); };
        return menu;
    }

    private static string GroupLabel(object key) => key switch
    {
        AttentionKey => "需要你处理",
        PinnedKey => "已固定",
        ArchivedViewTag => "已归档",
        OpenCodeHomeDateGroup.Today => "今天", OpenCodeHomeDateGroup.Yesterday => "昨天",
        OpenCodeHomeDateGroup.ThisWeek => "本周", OpenCodeHomeDateGroup.Earlier => "更早",
        OpenCodeHomeDateGroup.Future => "其他日期", _ => "日期未知",
    };

    private static string ToneLabel(OpenCodeHomeTone tone) => tone switch
    {
        OpenCodeHomeTone.Working => "运行中", OpenCodeHomeTone.WorkingNeedsAction => "运行中，需要处理",
        OpenCodeHomeTone.NeedsAction => "需要处理", OpenCodeHomeTone.Succeeded => "已完成",
        OpenCodeHomeTone.QuestionBlocked => "等待回答问题",
        OpenCodeHomeTone.Failed => "失败", OpenCodeHomeTone.Interrupted => "已中断",
        OpenCodeHomeTone.Unread => "未读", _ => "状态未知",
    };

    /// <summary>Floating side card: card surface + stroke from theme resources (incl. high contrast),
    /// 8epx overlay radius and ThemeShadow elevation — the same treatment as the session page's side cards.</summary>
    private static Border Card()
    {
        var card = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
        OpenCodeToolTheme.Apply(card, OpenCodeToolTheme.Border("CardBackgroundFillColorDefaultBrush", OpenCodeToolTheme.CardStroke));
        card.Shadow = new ThemeShadow();
        card.Translation = new Vector3(0, 0, 16);
        return card;
    }

    /// <summary>
    /// 行 A50：“已连接”圆点是原生 InfoBadge（不设 Value，即圆点形态），8×8，绿色来自原生 SuccessDotInfoBadgeStyle
    /// 的 {ThemeResource SystemFillColorSuccessBrush}，与此前 Border 用的是同一个画刷键。模板只有一个带圆角的 Grid
    /// （无内边距、无描边），与圆角 Border 走同一条绘制路径。圆角在本地写成 4：控件默认取“实际高度的一半”，而实际高度在
    /// 非整数缩放下会被取整，写死才与此前的 Border 在任何缩放下一致。圆点没有名称，因此没有自动化对等项；连接状态由卡片的名称朗读。
    /// </summary>
    private static InfoBadge ConnectedBadge()
    {
        var badge = new InfoBadge { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center, Style = OpenCodeInteractionUi.TryStyle("SuccessDotInfoBadgeStyle") };
        AutomationProperties.SetAccessibilityView(badge, AccessibilityView.Raw);
        return badge;
    }

    private static Border Dot(string brush, double size)
    {
        var dot = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), VerticalAlignment = VerticalAlignment.Center };
        OpenCodeToolTheme.Apply(dot, OpenCodeToolTheme.Border(brush));
        return dot;
    }

    private static StackPanel IconText(string glyph, string text, double iconSize)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        panel.Children.Add(new FontIcon { Glyph = glyph, FontSize = iconSize, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }

    private static readonly Dictionary<string, Style?> ThemeStyles = new(StringComparer.Ordinal);

    // Foreground-only ThemeResource setter; the control keeps its default template and re-resolves on theme change.
    private static Style? ThemeStyle(string targetType, (string Property, string Key) setter)
    {
        var cacheKey = targetType + "|" + setter.Property + "|" + setter.Key;
        if (ThemeStyles.TryGetValue(cacheKey, out var cached)) return cached;
        Style? style = null;
        try
        {
            style = Microsoft.UI.Xaml.Markup.XamlReader.Load(
                "<Style xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" TargetType=\"" + targetType + "\">"
                + "<Setter Property=\"" + setter.Property + "\" Value=\"{ThemeResource " + setter.Key + "}\" /></Style>") as Style;
        }
        catch (Exception) { }
        ThemeStyles[cacheKey] = style;
        return style;
    }

    private static TextBlock Label(string text, string style) => new()
    {
        Text = text, Style = OpenCodeInteractionUi.TryStyle(style), VerticalAlignment = VerticalAlignment.Center,
    };

    private static void SetIdentity(DependencyObject element, string id, string name)
    {
        AutomationProperties.SetAutomationId(element, id);
        AutomationProperties.SetName(element, name);
        if (element is FrameworkElement framework) ToolTipService.SetToolTip(framework, name);
    }
}
