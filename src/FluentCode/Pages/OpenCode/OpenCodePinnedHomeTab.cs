using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace FluentCode.Pages.OpenCode;

/// <summary>
/// Keeps the Home tab at the left edge of the session tab strip, whatever the number of tabs and wherever the strip is
/// scrolled: the Home the user sees is not an item of the scrolling list.
/// </summary>
/// <remarks>
/// <para>How: a second stock <see cref="TabView"/> that shows only its tab row and holds one item, Home, sits in the
/// strip's <see cref="TabView.TabStripHeader"/>, which the stock template lays out left of the scrolling list. Nothing
/// of the list can be drawn over it or take its clicks, and no timer or scroll event keeps it in place.</para>
/// <para>The page's own Home item stays the first item of the strip as an invisible placeholder
/// (<see cref="PlaceholderWidth"/> wide, never hit, hidden from screen readers). So everything the page and the stock
/// control do with "the first tab" is unchanged: the selected item while the home page shows, the saved strip, the
/// Settings tab's fallback, Ctrl+Tab, the hairline and separator next to the first session tab. This class copies the
/// placeholder's state onto the visible Home and turns a click on the visible Home into the same selection.</para>
/// <para>Both are stock controls with their stock templates. A few named parts of those templates are adjusted so the
/// bar looks as it did when Home was an ordinary first item (see <see cref="FindParts"/>): only hairlines, paddings
/// and what a click passes through. Each adjustment is skipped when its part is not found; pinning does not depend on
/// any of them. The numbers below are the stock metrics of Windows App SDK 2.6.5; the tab-bar surface of
/// tests/card-probe measures the result against the bar of 1.2611.31.</para>
/// <para>The placeholder has a real width on purpose: a stock TabView whose selected first item is zero wide or
/// collapsed at the first layout leaves every tab without its width.</para>
/// </remarks>
internal sealed class OpenCodePinnedHomeTab
{
    /// <summary>Home's footprint, as when it was the first item of the strip.</summary>
    internal const double HomeWidth = 48;
    /// <summary>Whole device pixels at 100, 125, 150, 175 and 200 %.</summary>
    internal const double PlaceholderWidth = 4;
    /// <summary>Stock: what a tab row has left of its first item (2 + 2 + 4).</summary>
    private const double RowHead = 8;
    /// <summary>Stock: the list's own leading hairline, the header of its items.</summary>
    private const double ListHeader = 4;
    /// <summary>Stock: what the scrolling list has left of its first item.</summary>
    private const double ListHead = 2 + ListHeader;
    /// <summary>Stock: what the list has right of its last item.</summary>
    private const double ListTail = 4;
    /// <summary>From the list's left edge to Home's right edge, where the first session tab starts.</summary>
    private const double HomeEdgeInList = ListHead + PlaceholderWidth;
    private const int MaxFindAttempts = 8;

    private readonly TabView _strip;
    private readonly TabViewItem _placeholder;
    private readonly TabView _pin;
    private readonly TabViewItem _home;
    private readonly Action _queueReorderCleanup;
    private readonly DragEventHandler _drop;
    private readonly DragEventHandler _dragLeave;
    private bool _syncing;
    private bool _partsFound;
    private int _findAttempts;
    private ContentPresenter? _pinPresenter;
    private Control? _pinList;
    private FrameworkElement? _homeSeparator;
    private FrameworkElement? _placeholderSeparator;
    private FrameworkElement? _stripLine;
    private FrameworkElement? _viewerLine;
    private FrameworkElement? _headLine;
    private Border? _decreaseContainer;
    private Border? _increaseContainer;
    private ScrollViewer? _viewer;
    private ListViewBase? _list;
    private Button? _addButton;

    /// <param name="strip">The session tab strip.</param>
    /// <param name="placeholder">The page's Home item, the first item of <paramref name="strip"/>.</param>
    /// <param name="queueReorderCleanup">Schedules cleanup after the native list's drop or leave has finished.</param>
    internal OpenCodePinnedHomeTab(TabView strip, TabViewItem placeholder, Action queueReorderCleanup)
    {
        _strip = strip;
        _placeholder = placeholder;
        _queueReorderCleanup = queueReorderCleanup;
        _drop = (_, _) => _queueReorderCleanup();
        _dragLeave = (sender, args) =>
        {
            // Ignore leaves from an individual tab while the drag is still inside the list.
            if (ReferenceEquals(args.OriginalSource, sender)) _queueReorderCleanup();
        };

        placeholder.IsClosable = false;
        placeholder.MinWidth = 0;
        placeholder.MaxWidth = PlaceholderWidth;
        placeholder.Opacity = 0;
        placeholder.IsHitTestVisible = false;
        placeholder.IsTabStop = false; // Tab passes it; an arrow key that lands on it is handed to the visible Home.
        AutomationProperties.SetAccessibilityView(placeholder, AccessibilityView.Raw);

        _home = new TabViewItem
        {
            IsClosable = false,
            MinWidth = HomeWidth,
            MaxWidth = HomeWidth,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Header = new FontIcon
            {
                Glyph = "\uE80F",
                FontSize = 16,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        AutomationProperties.SetAutomationId(_home, "OpenCodeHomeTab");
        AutomationProperties.SetName(_home, "首页");
        AutomationProperties.SetPositionInSet(_home, 1);
        ToolTipService.SetToolTip(_home, "首页（/sessions）");

        _pin = new TabView
        {
            TabWidthMode = TabViewWidthMode.Equal,
            CanReorderTabs = false,
            CanDragTabs = false,
            AllowDropTabs = false,
            IsAddTabButtonVisible = false,
            Background = null, // Only Home itself takes a click.
            // The row's tail and the list's head overlap so the first session tab starts at Home's right edge.
            // WinUI rounds with floor(x * scale + 0.5) / scale, so +2 rounds up at 125%/175% while -14 rounds toward 0;
            // nudging by 0.01 DIP makes the overlap round symmetrically at every Windows DPI scale (100%..300%).
            Margin = new Thickness(0, 0, -(ListTail + HomeEdgeInList) - 0.01, 0),
        };
        // A TabView brings Ctrl+Tab, Ctrl+Shift+Tab and Ctrl+F4 with it. They stay the session strip's alone.
        _pin.KeyboardAccelerators.Clear();
        AutomationProperties.SetAccessibilityView(_pin, AccessibilityView.Raw); // Screen readers: Home is a tab of the session strip.
        _pin.TabItems.Add(_home);
        strip.TabStripHeader = _pin;

        _strip.SelectionChanged += Strip_SelectionChanged;
        _strip.TabItemsChanged += Strip_TabItemsChanged;
        _pin.SelectionChanged += Pin_SelectionChanged;
        _placeholder.GotFocus += Placeholder_GotFocus;
        _home.PreviewKeyDown += Home_PreviewKeyDown;
        _strip.Loaded += Part_Loaded;
        _pin.Loaded += Part_Loaded;
        _home.Loaded += Part_Loaded;
        _placeholder.Loaded += Part_Loaded;
        Sync();
    }

    /// <summary>The Home tab the user sees.</summary>
    internal TabViewItem Tab => _home;

    /// <summary>Stock template controls that may limit the non-interactive strip above the tabs.</summary>
    internal (Button? Add, Border? ScrollLeft, Border? ScrollRight) TitleBarButtons
        => (_addButton, _decreaseContainer, _increaseContainer);

    /// <summary>The "+" of the session strip (the pinned row has a hidden one of its own).</summary>
    internal Button? FindAddButton()
    {
        if (_addButton is null) FindParts(force: true);
        return _addButton;
    }

    /// <summary>Applies everything again; safe to call at any time.</summary>
    internal void Refresh()
    {
        if (!_partsFound) FindParts(force: true);
        Sync();
    }

    internal void EndDrag()
    {
        VisualStateManager.GoToState(_strip, "NormalBottomBorderLine", false);
        if (_stripLine is { } line && Grid.GetColumnSpan(line) > 1) Grid.SetColumnSpan(line, 1);
        ApplyStripLine();
        foreach (var item in _strip.TabItems)
        {
            if (item is not TabViewItem { IsLoaded: true } tab) continue;
            VisualStateManager.GoToState(tab, "NotDragging", false);
            VisualStateManager.GoToState(tab, "NoReorderHint", false);
        }
        Sync();
    }

    private void Part_Loaded(object sender, RoutedEventArgs e) => Refresh();
    private void Strip_SelectionChanged(object sender, SelectionChangedEventArgs e) => Sync();
    private void Strip_TabItemsChanged(TabView sender, Windows.Foundation.Collections.IVectorChangedEventArgs args) => Sync();

    private void Pin_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        // A click (or Enter / Space) on the visible Home: the selection the same click made when Home was an item of the strip.
        if (_pin.SelectedIndex == 0 && _pin.IsLoaded && !ReferenceEquals(_strip.SelectedItem, _placeholder)) _strip.SelectedItem = _placeholder;
        Sync(); // Whatever the page decided, the visible Home shows it.
    }

    // ---- state: the visible Home shows what the placeholder is ----------------------------------------------------

    private void Sync()
    {
        if (!_partsFound) FindParts(force: false);
        var first = _strip.TabItems.IndexOf(_placeholder);
        // Before the strip's first layout only the index is known.
        var selected = ReferenceEquals(_strip.SelectedItem, _placeholder) || (_strip.SelectedItem is null && first >= 0 && _strip.SelectedIndex == first);
        var wanted = selected ? 0 : -1;
        if (_pin.SelectedIndex != wanted)
        {
            _syncing = true;
            try { _pin.SelectedIndex = wanted; }
            finally { _syncing = false; }
        }
        _home.IsTabStop = selected; // As before: Tab enters the bar at the selected tab.
        AutomationProperties.SetSizeOfSet(_home, Math.Max(1, _strip.TabItems.Count));

        var overflow = _viewer?.ComputedHorizontalScrollBarVisibility == Visibility.Visible;
        // The hairline under Home and the separator at its right depend on the tab next to it; the stock control works
        // them out for the first item of the strip, which is the placeholder. When scroll buttons are shown, the left
        // scroll button sits right of Home rather than the first session tab.
        var nextSelected = !selected && !overflow && first >= 0 && _strip.SelectedIndex == first + 1;
        if (!selected) VisualStateManager.GoToState(_home, nextSelected ? "LeftOfSelectedTab" : "NormalBottomBorderLine", false);
        CopySeparator();
        if (_homeSeparator is not null && _placeholderSeparator is null) _homeSeparator.Opacity = selected || nextSelected ? 0 : 1;
        // The list shortens its leading hairline for a selected first item's rounded foot; the placeholder has none.
        if (_list is not null) VisualStateManager.GoToState(_list, "LeftBottomBorderLineNormal", false);
        // When Home is selected and scroll buttons are shown, the first session tab is no longer adjacent to Home's
        // rounded right foot, so keep its full bottom hairline across the scroll viewport.
        if (selected && first >= 0 && first + 1 < _strip.TabItems.Count && _strip.ContainerFromIndex(first + 1) is Control nextTab)
            VisualStateManager.GoToState(nextTab, overflow ? "NormalBottomBorderLine" : "RightOfSelectedTab", false);
        ApplyOverflow();
    }

    private void CopySeparator()
    {
        if (_homeSeparator is null) return;
        if (_viewer?.ComputedHorizontalScrollBarVisibility == Visibility.Visible)
        {
            _homeSeparator.Opacity = _pin.SelectedIndex == 0 ? 0 : 1;
            return;
        }
        if (_placeholderSeparator is not null) _homeSeparator.Opacity = _placeholderSeparator.Opacity;
    }

    private void PlaceholderSeparator_OpacityChanged(DependencyObject sender, DependencyProperty property) => CopySeparator();
    private void Viewer_OverflowChanged(DependencyObject sender, DependencyProperty property) => Sync();
    private void StripLine_ColumnSpanChanged(DependencyObject sender, DependencyProperty property) => ApplyStripLine();

    /// <summary>
    /// The strip's leading hairline sits in column 0 (Auto) of TabContainerGrid: leaving a left margin on it while
    /// idle widens column 0 past the pinned row's overlap. Do not fight the stock drag state; reset at drop.
    /// </summary>
    private void ApplyStripLine()
    {
        if (_stripLine is null) return;
        var spanning = Grid.GetColumnSpan(_stripLine) > 1;
        _stripLine.Opacity = spanning ? 1 : 0;
        _stripLine.Margin = spanning ? new Thickness(RowHead + HomeWidth, 0, 0, 0) : new Thickness(0);
    }

    /// <summary>
    /// The list's and scroll viewer's leading hairlines: without scroll buttons both lie under Home's right end and
    /// a left margin on the scroll viewer's hairline would widen its Auto column 0, so hide both with zero margin;
    /// with scroll buttons show both starting right of Home.
    /// </summary>
    private void ApplyOverflow()
    {
        var overflow = _viewer?.ComputedHorizontalScrollBarVisibility == Visibility.Visible;
        if (_headLine is not null) _headLine.Opacity = overflow ? 1 : 0;
        if (_viewerLine is not null)
        {
            _viewerLine.Opacity = overflow ? 1 : 0;
            _viewerLine.Margin = overflow ? new Thickness(HomeEdgeInList, 0, 0, 0) : new Thickness(0);
        }
    }

    // ---- keyboard: Home is reached with the arrow keys as before ----------------------------------------------------

    /// <summary>The stock control moved the focus onto the first item of the strip: it belongs on the visible Home.</summary>
    private void Placeholder_GotFocus(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, _placeholder)) return;
        FocusHome(_placeholder.FocusState == FocusState.Unfocused ? FocusState.Programmatic : _placeholder.FocusState);
    }

    internal bool FocusHome(FocusState state) => FocusControl(_home, state);

    private static bool FocusControl(Control control, FocusState state)
    {
        var stop = control.IsTabStop;
        control.IsTabStop = true; // Focus needs a tab stop; the stock control does the same for its close buttons.
        try { return control.Focus(state); }
        finally { control.IsTabStop = stop; }
    }

    private void Home_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled || e.Key is not (VirtualKey.Left or VirtualKey.Right)) return;
        bool Down(VirtualKey key) => (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;
        if (Down(VirtualKey.Menu) && Down(VirtualKey.Shift)) return; // The list's "move this tab": Home does not move.
        var forward = (e.Key == VirtualKey.Right) == (_home.FlowDirection == FlowDirection.LeftToRight);
        e.Handled = MoveFocusFromHome(forward);
    }

    private void AddButton_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled || e.Key is not (VirtualKey.Left or VirtualKey.Right)) return;
        var forward = (e.Key == VirtualKey.Right) == (_strip.FlowDirection == FlowDirection.LeftToRight);
        if (forward) e.Handled = FocusHome(FocusState.Keyboard);
    }

    /// <summary>
    /// What the arrow keys did on Home when it was the first item: right goes to the first session tab, left wraps to
    /// the "+" button. Without session tabs both go to "+".
    /// </summary>
    internal bool MoveFocusFromHome(bool forward)
    {
        if (forward)
            for (var index = 0; index < _strip.TabItems.Count; index++)
            {
                var item = _strip.TabItems[index];
                if (ReferenceEquals(item, _placeholder)) continue;
                // The strip may be scrolled far to the right; a tab outside the view cannot take the focus.
                if (_list is { } list) { list.ScrollIntoView(item); list.UpdateLayout(); }
                return _strip.ContainerFromIndex(index) is Control { Visibility: Visibility.Visible, IsEnabled: true } tab && FocusControl(tab, FocusState.Keyboard);
            }
        return FindAddButton() is { Visibility: Visibility.Visible, IsEnabled: true } add && FocusControl(add, FocusState.Keyboard);
    }

    // ---- the stock templates' parts ---------------------------------------------------------------------------------

    /// <summary>
    /// Finds the named parts once both templates exist and adjusts them. All of it is about how the two rows join:
    /// <list type="bullet">
    /// <item>the pinned row is drawn above the list (the list's head lies under Home's right end) and is transparent
    /// to clicks except on Home; its trailing hairlines would double the first session tab's;</item>
    /// <item>the strip's own hairline left of the list would double the pinned row's; it keeps what is right of Home,
    /// which shows while a tab is dragged;</item>
    /// <item>the scroll viewer's leading hairline and the "scroll left" button start right of Home.</item>
    /// </list>
    /// </summary>
    private void FindParts(bool force)
    {
        if (_partsFound || (!force && _findAttempts >= MaxFindAttempts)) return;
        _findAttempts++;

        if (_pinPresenter is null && VisualTreeHelper.GetParent(_pin) is ContentPresenter presenter)
        {
            _pinPresenter = presenter;
            Canvas.SetZIndex(presenter, 1);
        }
        foreach (var part in Parts(_pin, descendIntoTabs: true))
            switch (part.Name)
            {
                case "RightBottomBorderLine": part.Opacity = 0; break;
                case "ScrollViewer" when part is ScrollViewer viewer: viewer.Background = null; break;
                case "TabListView" when part is Control list:
                    _pinList = list;
                    list.Background = null;
                    AutomationProperties.SetAccessibilityView(list, AccessibilityView.Raw);
                    break;
                case "TabSeparator": _homeSeparator = part; break;
            }

        if (_placeholderSeparator is null)
            foreach (var part in Parts(_placeholder, descendIntoTabs: true))
                if (part.Name == "TabSeparator")
                {
                    _placeholderSeparator = part;
                    part.RegisterPropertyChangedCallback(UIElement.OpacityProperty, PlaceholderSeparator_OpacityChanged);
                    break;
                }

        ItemsPresenter? items = null;
        var lines = new List<FrameworkElement>();
        foreach (var part in Parts(_strip, descendIntoTabs: false))
            switch (part.Name)
            {
                case "LeftBottomBorderLine": lines.Add(part); break;
                case "TabsItemsPresenter" when part is ItemsPresenter found: items = found; break;
                case "TabListView" when part is ListViewBase list: ObserveTabList(list); break;
                case "AddButton" when part is Button button && _addButton is null:
                    _addButton = button;
                    button.PreviewKeyDown += AddButton_PreviewKeyDown;
                    break;
                case "ScrollDecreaseButtonContainer" when part is Border container && _decreaseContainer is null:
                    _decreaseContainer = container;
                    var padding = container.Padding;
                    container.Padding = new Thickness(Math.Max(padding.Left, HomeEdgeInList + 2), padding.Top, padding.Right, padding.Bottom);
                    break;
                case "ScrollIncreaseButtonContainer" when part is Border increase:
                    _increaseContainer = increase;
                    break;
                case "ScrollViewer" when part is ScrollViewer viewer && _viewer is null:
                    _viewer = viewer;
                    viewer.RegisterPropertyChangedCallback(ScrollViewer.ComputedHorizontalScrollBarVisibilityProperty, Viewer_OverflowChanged);
                    break;
            }
        var head = items?.Header as DependencyObject;
        foreach (var line in lines)
        {
            var parent = VisualTreeHelper.GetParent(line);
            if (parent is FrameworkElement { Name: "TabContainerGrid" })
            {
                if (_stripLine is null)
                {
                    _stripLine = line;
                    line.RegisterPropertyChangedCallback(Grid.ColumnSpanProperty, StripLine_ColumnSpanChanged);
                }
                ApplyStripLine();
            }
            else if (head is not null && ReferenceEquals(parent, head))
            {
                _headLine = line;
                line.Width = ListHeader + PlaceholderWidth;
                line.Margin = new Thickness(0, 0, -PlaceholderWidth, 0);
            }
            else if (head is not null)
            {
                _viewerLine = line;
            }
        }

        _partsFound = _pinPresenter is not null && _pinList is not null && _homeSeparator is not null && _placeholderSeparator is not null
            && _stripLine is not null && _viewerLine is not null && _headLine is not null && _decreaseContainer is not null
            && _increaseContainer is not null && _viewer is not null && _list is not null && _addButton is not null;
    }

    private void ObserveTabList(ListViewBase list)
    {
        if (ReferenceEquals(_list, list)) return;
        if (_list is { } old)
        {
            old.RemoveHandler(UIElement.DropEvent, _drop);
            old.RemoveHandler(UIElement.DragLeaveEvent, _dragLeave);
        }
        _list = list;
        // Observe handled events too; the list owns the drop operation and all item movement.
        list.AddHandler(UIElement.DropEvent, _drop, handledEventsToo: true);
        list.AddHandler(UIElement.DragLeaveEvent, _dragLeave, handledEventsToo: true);
    }

    /// <summary>The named elements under <paramref name="root"/>; the pinned row is never entered from the strip.</summary>
    private IEnumerable<FrameworkElement> Parts(DependencyObject root, bool descendIntoTabs)
    {
        for (int index = 0, count = VisualTreeHelper.GetChildrenCount(root); index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (ReferenceEquals(child, _pin) && !ReferenceEquals(root, _pin) && !descendIntoTabs) continue;
            if (child is FrameworkElement { Name.Length: > 0 } named) yield return named;
            if (child is TabViewItem && !descendIntoTabs) continue;
            foreach (var deeper in Parts(child, descendIntoTabs)) yield return deeper;
        }
    }
}
