// Inert WinUI objects model identity, focus/viewport ownership and popup lifetime only. The
// actual Home reconciliation, row setters, menu commands, calendar and badge policy are extracted.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using FluentCode.Pages.OpenCode;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Windows.Foundation
{
    public readonly record struct Point(double X = 0, double Y = 0);
}
namespace Windows.System
{
    public enum VirtualKey { F2, Delete, Left, Right, Home, End }
}
namespace FluentCode.Services.Appearance
{
    internal enum AppFontSlot { Monospace }
    internal static class AppFonts { internal static void Apply(FrameworkElement element, AppFontSlot slot) { } }
}
namespace FluentCode.Motion
{
    internal static class FluentMotion { internal static void Settle(FrameworkElement element) { } }
}
namespace Microsoft.UI.Xaml
{
    public enum HorizontalAlignment { Left, Center, Right, Stretch }
    public enum VerticalAlignment { Top, Center, Bottom, Stretch }
    public enum FocusState { Unfocused, Pointer, Keyboard, Programmatic }
    public enum GridUnitType { Pixel, Star, Auto }
    public enum TextWrapping { NoWrap, Wrap }
    public enum TextTrimming { None, CharacterEllipsis }
    public readonly record struct Thickness(double Left, double Top, double Right, double Bottom)
    {
        public Thickness(double uniform) : this(uniform, uniform, uniform, uniform) { }
    }
    public readonly record struct CornerRadius(double TopLeft, double TopRight, double BottomRight, double BottomLeft)
    {
        public CornerRadius(double uniform) : this(uniform, uniform, uniform, uniform) { }
    }
    public readonly record struct GridLength(double Value, GridUnitType Unit = GridUnitType.Pixel)
    {
        public static GridLength Auto => new(0, GridUnitType.Auto);
    }
    public class Style { internal string Key = ""; }
    public class DependencyObject
    {
        internal DependencyObject? Parent;
        internal string? AutomationId, AutomationName;
        internal object? Tooltip;
    }
    public class FrameworkElement : DependencyObject
    {
        public object? Tag { get; set; }
        public object? XamlRoot { get; set; } = new object();
        public bool IsLoaded { get; set; } = true;
        public bool IsHitTestVisible { get; set; } = true;
        public bool IsTabStop { get; set; }
        public Visibility Visibility { get; set; } = Visibility.Visible;
        public double Width { get; set; }
        public double Height { get; set; }
        public double MinHeight { get; set; }
        public double MaxHeight { get; set; }
        public double MaxWidth { get; set; }
        public double ActualHeight { get; set; } = 40;
        internal double Top;
        public HorizontalAlignment HorizontalAlignment { get; set; }
        public VerticalAlignment VerticalAlignment { get; set; }
        public Thickness Padding { get; set; }
        public CornerRadius CornerRadius { get; set; }
        public Style? Style { get; set; }
        internal string? ThemeKey;
        public event Action<object, RoutedEventArgs>? Loaded { add { } remove { } }
        public event Action<object, RoutedEventArgs>? Unloaded { add { } remove { } }
        public event Action<object, Input.TappedRoutedEventArgs>? Tapped;
        internal bool Tap()
        {
            var args = new Input.TappedRoutedEventArgs();
            Tapped?.Invoke(this, args);
            return args.Handled;
        }
        public virtual void UpdateLayout() { }
        public Microsoft.UI.Xaml.Media.FakeTransform TransformToVisual(FrameworkElement target)
            => new(() => Top - (target is ScrollViewer scroll ? scroll.VerticalOffset : 0));
    }
}
namespace Microsoft.UI.Xaml.Input
{
    public sealed class KeyRoutedEventArgs : EventArgs
    {
        public Windows.System.VirtualKey Key; public bool Handled;
        public KeyStatus KeyStatus { get; } = new();
    }
    public sealed class KeyStatus { public bool IsMenuKeyDown; }
    public sealed class TappedRoutedEventArgs : EventArgs { public bool Handled; }
    public static class FocusManager
    {
        internal static DependencyObject? Current;
        public static object? GetFocusedElement(object root) => Current;
        internal static void Set(Control control, FocusState state)
        {
            if (Current is Control previous) previous.FocusState = FocusState.Unfocused;
            Current = control; control.FocusState = state;
        }
    }
}
namespace Microsoft.UI.Xaml.Media
{
    public sealed class FakeTransform(Func<double> top) { public Windows.Foundation.Point TransformPoint(Windows.Foundation.Point point) => new(point.X, top()); }
    public static class VisualTreeHelper { public static DependencyObject? GetParent(DependencyObject element) => element.Parent; }
}
namespace Microsoft.UI.Xaml.Automation.Peers { public enum AutomationHeadingLevel { Level2 } }
namespace Microsoft.UI.Xaml.Automation
{
    public static class AutomationProperties
    {
        public static void SetAutomationId(DependencyObject element, string value) => element.AutomationId = value;
        public static void SetName(DependencyObject element, string value) => element.AutomationName = value;
        public static void SetHeadingLevel(DependencyObject element, Peers.AutomationHeadingLevel value) { }
    }
}
namespace Microsoft.UI.Xaml.Controls
{
    public class Control : FrameworkElement
    {
        public FocusState FocusState { get; set; }
        public bool Focus(FocusState state) { Input.FocusManager.Set(this, state); return true; }
    }
    public class ContentControl : Control
    {
        private object? _content;
        public object? Content { get => _content; set { _content = value; if (value is DependencyObject child) child.Parent = this; } }
        public HorizontalAlignment HorizontalContentAlignment { get; set; }
        public VerticalAlignment VerticalContentAlignment { get; set; }
        public FlyoutBase? Flyout { get; set; }
    }
    public class UserControl : ContentControl
    {
        public Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; } = new() { Deferred = true };
    }
    public sealed class ColumnDefinition { public GridLength Width; public double MaxWidth; }
    public sealed class ElementCollection(FrameworkElement owner) : Collection<FrameworkElement>
    {
        protected override void InsertItem(int index, FrameworkElement item) { item.Parent = owner; base.InsertItem(index, item); }
        public void Move(uint from, uint to) { var item = this[(int)from]; RemoveAt((int)from); Insert((int)to, item); }
    }
    public class Grid : FrameworkElement
    {
        public Grid() => Children = new(this);
        public double ColumnSpacing { get; set; }
        public List<ColumnDefinition> ColumnDefinitions { get; } = new();
        public ElementCollection Children { get; }
        public static void SetColumn(FrameworkElement element, int value) { }
    }
    public enum Orientation { Horizontal, Vertical }
    public class StackPanel : FrameworkElement
    {
        public StackPanel() => Children = new(this);
        public Orientation Orientation { get; set; }
        public double Spacing { get; set; }
        public ElementCollection Children { get; }
        public event Action<object, Input.KeyRoutedEventArgs>? KeyDown;
        internal void RaiseKey(Input.KeyRoutedEventArgs args) => KeyDown?.Invoke(this, args);
    }
    public class Border : FrameworkElement { public FrameworkElement? Child { get; set; } }
    public class ProgressRing : Control { public bool IsActive { get; set; } }
    public class FontIcon : FrameworkElement { public string Glyph { get; set; } = ""; public double FontSize { get; set; } }
    public class HyperlinkButton : Button
    {
        public new event EventHandler? Click;
        internal new void RaiseClick() => Click?.Invoke(this, EventArgs.Empty);
    }
    public class AutoSuggestBox : Control { public string Text { get; set; } = ""; public string PlaceholderText { get; set; } = ""; }
    public class MenuFlyout : FlyoutBase { public Collection<object> Items { get; } = new(); }
    public class MenuFlyoutItem : Button
    {
        public string Text { get; set; } = "";
        public FontIcon? Icon { get; set; }
        public new event EventHandler? Click;
        internal new void RaiseClick() => Click?.Invoke(this, EventArgs.Empty);
    }
    public class MenuFlyoutSeparator { }
    public class ListViewItem : ContentControl
    {
        public FlyoutBase? ContextFlyout { get; set; }
        public event EventHandler<Input.KeyRoutedEventArgs>? KeyDown { add { } remove { } }
    }
    public sealed class ItemCollection(ListView owner) : Collection<object>
    {
        protected override void InsertItem(int index, object item)
        {
            if (item is FrameworkElement element) { element.Parent = owner; element.IsLoaded = true; }
            base.InsertItem(index, item);
        }
        protected override void RemoveItem(int index)
        {
            if (this[index] is FrameworkElement element)
            {
                if (ReferenceEquals(Input.FocusManager.Current, element)) owner.Focus(FocusState.Keyboard);
                if (element is ListViewItem { ContextFlyout: { IsOpen: true } menu }) menu.Hide();
                element.Parent = null; element.IsLoaded = false;
            }
            base.RemoveItem(index);
        }
    }
    public class ListView : Control
    {
        public ListView() => Items = new(this);
        public ItemCollection Items { get; }
        private object? _selectedItem;
        public object? SelectedItem
        {
            get => _selectedItem;
            set { if (ReferenceEquals(_selectedItem, value)) return; _selectedItem = value; SelectionChanged?.Invoke(this, EventArgs.Empty); }
        }
        public event EventHandler? SelectionChanged;
        public object? Footer { get; set; }
        internal ScrollViewer? Scroller;
        internal int Layouts;
        public override void UpdateLayout()
        {
            Layouts++;
            for (var index = 0; index < Items.Count; index++)
                if (Items[index] is FrameworkElement element) element.Top = index * 40;
            if (Scroller is { } scroller) scroller.ExtentHeight = Items.Count * 40;
        }
    }
    public class ScrollViewer : Control
    {
        public double VerticalOffset { get; set; }
        public double ViewportHeight { get; set; } = 80;
        public double ExtentHeight { get; set; }
        internal int ViewChanges;
        public bool ChangeView(double? horizontal, double? vertical, float? zoom, bool disableAnimation)
        { if (vertical is { } value) VerticalOffset = value; ViewChanges++; return true; }
    }
    public static class ToolTipService { public static void SetToolTip(DependencyObject element, object? value) => element.Tooltip = value; }
}
namespace Microsoft.UI.Xaml.Controls.Primitives
{
    public class ToggleButton : Button
    {
        public bool? IsChecked { get; set; }
        public new event EventHandler? Click;
        internal new void RaiseClick() { IsChecked = !IsChecked; Click?.Invoke(this, EventArgs.Empty); }
        internal bool RaiseKey(Windows.System.VirtualKey key)
        {
            var args = new Microsoft.UI.Xaml.Input.KeyRoutedEventArgs { Key = key };
            if (Parent is StackPanel panel) panel.RaiseKey(args);
            return args.Handled;
        }
    }
    public class FlyoutBase
    {
        internal Func<FlyoutBase, OpenCodeContextCommand?[]>? Builder;
        internal OpenCodeContextCommand?[] Commands = [];
        internal bool IsOpen;
        private DependencyObject? _previousFocus;
        public event EventHandler<object>? Opened;
        public event EventHandler<object>? Closed;
        internal void Show()
        {
            _previousFocus = Microsoft.UI.Xaml.Input.FocusManager.Current;
            Microsoft.UI.Xaml.Input.FocusManager.Set(new Control(), FocusState.Programmatic);
            Commands = Builder?.Invoke(this) ?? []; IsOpen = true; Opened?.Invoke(this, new());
        }
        public void Hide()
        {
            if (!IsOpen) return;
            IsOpen = false; Microsoft.UI.Xaml.Input.FocusManager.Current = _previousFocus; Closed?.Invoke(this, new());
        }
    }
}
namespace FluentCode.Pages.OpenCode
{
    public sealed record OpenCodeContextCommand(string Label, string Glyph, Action Execute)
    {
        public bool Enabled { get; init; } = true;
        public bool Row { get; init; }
        public bool Critical { get; init; }
        public string? Accelerator { get; init; }
        public string? AutomationId { get; init; }
        public string? Description { get; init; }
    }
    internal static class OpenCodeContextMenu
    {
        internal static FlyoutBase Create(Func<FlyoutBase, OpenCodeContextCommand?[]> builder) => new() { Builder = builder };
    }
    internal static class OpenCodeInteractionUi { internal static Style TryStyle(string key) => new() { Key = key }; }
    internal static class OpenCodeToolTheme
    {
        internal const string Caution = "caution", Accent = "accent", Success = "success", Critical = "critical", TextSecondary = "secondary", TextTertiary = "tertiary", SubtleSecondary = "subtle";
        internal static string Ring(string key) => key;
        internal static string Icon(string key) => key;
        internal static string Border(string key) => key;
        internal static string Text(string key, string style) => key;
        internal static void Apply(FrameworkElement element, string key) => element.ThemeKey = key;
    }
    public sealed partial class OpenCodeHomeView : UserControl
    {
        private const string AttentionKey = "attention", PinnedKey = "pinned", AllProjectsTag = "all-projects", ArchivedViewTag = "archived-view",
            AutomationsViewTag = "automations-view", LoadingMoreKey = "load-more:loading", LoadMoreFailedKey = "load-more:failed";
        private OpenCodeHomeSnapshot _snapshot = new(0, [], []);
        private IReadOnlyList<string> _pinnedSessionIds = Array.Empty<string>();
        private readonly ListView _sessions = new();
        private readonly ListView _projects = new();
        private readonly AutoSuggestBox _search = new();
        private readonly Button _createSession = new();
        private readonly ContentControl _automationsTopBarHost = new() { Visibility = Visibility.Collapsed };
        private readonly ContentControl _automationsBodyHost = new() { Visibility = Visibility.Collapsed };
        private readonly StackPanel _footer = new();
        private readonly TextBlock _message = new();
        private readonly Button _clearFilters = new();
        private bool HasTransientFilters => IsArchivedSelected || IsAutomationsSelected || SelectedProject is not null || !string.IsNullOrWhiteSpace(_search.Text);
        private readonly ProgressRing _loading = new();
        private readonly StackPanel _chips = new();
        private readonly Button _projectOverflow = new();
        private bool _projectMenuOpen, _projectChipsPending;
        private readonly HashSet<ListViewItem> _removingSessions = new(), _openSessionMenus = new();
        private bool _allowRowExits, _reconcilingSessions, _refreshing;
        private int _rowExitGeneration = 0;
        private Microsoft.UI.Dispatching.DispatcherQueueTimer? _rowExitTimer = null;
        private long _requestedRevision = -1;
        private (double Offset, double Viewport, double Extent) _scroll;
        private readonly Dictionary<object, TextBlock> _headerCounts = new();
        private readonly Dictionary<OpenCodeHomeProjectKey, (ProgressRing Ring, TextBlock Count)> _projectBadges = new();
        private TextBlock? _allProjectsCount;
        private ListViewItem? _allProjectsItem;
        private TextBlock? _archivedCount;
        private ListViewItem? _archivedItem;
        private TextBlock? _automationsCount;
        private ListViewItem? _automationsItem;
        private readonly ScrollViewer _listScroller = new();
        private DateTime _calendarDay = DateTime.Today;
        private string _calendarZone = TimeZoneInfo.Local.Id;
        public OpenCodeHomeProjectKey? SelectedProject { get; set; }
        public bool IsArchivedSelected { get; private set; }
        public bool IsAutomationsSelected { get; private set; }
        public event EventHandler<OpenCodeHomeContextEventArgs>? AddProject;
        public event EventHandler<OpenCodeHomeContextEventArgs>? ProjectSelected;
        public event EventHandler<OpenCodeHomeContextEventArgs>? ArchivedSelected;
        public event EventHandler? AutomationsRequested;
        public event EventHandler? AutomationsVisibilityChanged;
        public event EventHandler<OpenCodeHomeContextEventArgs>? LoadMore;
        public event EventHandler<OpenCodeHomeContextEventArgs>? LoadMoreArchived;
        public event EventHandler<OpenCodeHomeContextEventArgs>? RefreshArchived;
        internal Func<long, OpenCodeHomeSession, OpenCodeHomeSessionAction, bool>? CanRequestSessionAction;
        internal event EventHandler<OpenCodeHomeSessionActionEventArgs>? SessionActionRequested;
        private static Style ThemeStyle(string type, (string Property, string Key) setter) => new() { Key = setter.Key };
        internal OpenCodeHomeView()
        {
            _sessions.Scroller = _listScroller;
            _sessions.Parent = _listScroller;
            _projects.SelectionChanged += (_, _) => GetType().GetMethod("OnProjectSelectionChanged",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.Invoke(this, null);
            _chips.KeyDown += (sender, args) => GetType().GetMethod("OnChipKeyDown",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.Invoke(this, new object[] { sender, args });
            _allowRowExits = true;
            _clearFilters.Click += (_, _) => ClearTransientFilters();
        }
        internal void TestSnapshot(OpenCodeHomeSnapshot snapshot, IReadOnlyList<string>? pinnedSessionIds = null)
        {
#if HOME_BASE_REGRESSION
            SetSnapshot(snapshot);
#else
            SetSnapshot(snapshot, pinnedSessionIds);
#endif
            DispatcherQueue.Drain();
            _sessions.UpdateLayout(); // Native layout also occurs for the base implementation, which has no explicit anchor pass.
        }
        internal ListViewItem TestItem(string id) => _sessions.Items.OfType<ListViewItem>().Single(item => item.Tag is OpenCodeHomeSessionRow row && row.Session.Info.Id == id);
        internal int TestItems => _sessions.Items.Count;
        internal string[] TestHeaders => _sessions.Items.OfType<ListViewItem>()
            .Where(item => item.Tag is not OpenCodeHomeSessionRow && item.Content is StackPanel)
            .Select(item => ((StackPanel)item.Content!).Children.OfType<TextBlock>().First().Text).ToArray();
        internal int TestLayouts => _sessions.Layouts;
        internal void TestSearch(string query) { _search.Text = query; RefreshSessions(); }
        internal ListViewItem[] TestNavigation => _projects.Items.OfType<ListViewItem>().ToArray();
        internal ToggleButton[] TestChips => _chips.Children.OfType<ToggleButton>().ToArray();
        internal string[] TestRowIds => _sessions.Items.OfType<ListViewItem>().Where(item => item.Tag is OpenCodeHomeSessionRow)
            .Select(item => ((OpenCodeHomeSessionRow)item.Tag!).Session.Info.Id!).ToArray();
        internal object? TestFooter => _sessions.Footer;
        internal string TestArchivedCount => _archivedCount?.Text ?? "";
        internal bool TestAutomationsVisible => _automationsBodyHost.Visibility == Visibility.Visible && _automationsTopBarHost.Visibility == Visibility.Visible
            && _sessions.Visibility == Visibility.Collapsed && _search.Visibility == Visibility.Collapsed && _createSession.Visibility == Visibility.Collapsed;
        internal bool TestSessionsVisible => _sessions.Visibility == Visibility.Visible && _search.Visibility == Visibility.Visible && _createSession.Visibility == Visibility.Visible
            && _automationsBodyHost.Visibility == Visibility.Collapsed && _automationsTopBarHost.Visibility == Visibility.Collapsed;
        internal string TestMessage => _message.Text;
        internal Button TestClearFilters => _clearFilters;
        internal string TestQuery => _search.Text;
        internal void TestReturnHome() => ResetTransientFiltersOnHomeReturn();
        internal void TestFinishExits() => _rowExitTimer?.Fire();
        internal bool TestLoading => _loading.IsActive;
        internal string TestSearchPlaceholder => _search.PlaceholderText;
        internal string? TestSessionsName => _sessions.AutomationName;
        internal void TestSelectNavigation(int index) => _projects.SelectedItem = _projects.Items[index];
        internal HyperlinkButton? TestRetry => _sessions.Items.OfType<ListViewItem>().Select(item => item.Content)
            .OfType<StackPanel>().SelectMany(panel => panel.Children.OfType<HyperlinkButton>()).SingleOrDefault();
        internal bool TestMoreLoading => _sessions.Items.OfType<ListViewItem>().Any(item => Equals(item.Tag, LoadingMoreKey));
        internal void TestScroll(double offset, double viewport, double extent) => OnListScrolled(offset, viewport, extent);
        internal bool TestProjectSelection(OpenCodeHomeProjectKey project, ListViewItem expected)
            => !_refreshing && SelectedProject == project && ReferenceEquals(_projects.SelectedItem, expected);
        internal ListViewItem TestProjectItem(OpenCodeHomeProjectKey key) => _projects.Items.OfType<ListViewItem>()
            .Single(item => item.Tag is OpenCodeHomeProject project && project.Key == key);
        internal void TestSelectProject(OpenCodeHomeProjectKey key)
        {
            var method = GetType().GetMethod("SelectProject", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (method is not null) method.Invoke(this, new object?[] { key, false });
            else { SelectedProject = key; _projects.SelectedItem = SelectedItemFor(key); }
        }
        internal double TestOffset { get => _listScroller.VerticalOffset; set => _listScroller.VerticalOffset = value; }
        internal double TestTop(ListViewItem item) => item.TransformToVisual(_listScroller).TransformPoint(new()).Y;
        internal bool TestProjectWorking(OpenCodeHomeProjectKey project)
        {
            _projectBadges[project] = (new(), new()); RefreshProjectBadges(); return _projectBadges[project].Ring.IsActive;
        }
        internal void TestCalendarRollover()
        {
            _calendarDay = DateTime.Today.AddDays(-1);
            GetType().GetMethod("RefreshCalendar")?.Invoke(this, null);
            DispatcherQueue.Drain();
        }
        internal void TestActions(Func<long, OpenCodeHomeSession, OpenCodeHomeSessionAction, bool> current, Action<OpenCodeHomeSessionActionEventArgs> requested)
        { CanRequestSessionAction = current; SessionActionRequested += (_, args) => requested(args); }
    }
}
