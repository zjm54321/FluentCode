// SPDX-License-Identifier: GPL-3.0-or-later
// The element probe's tab-bar surface (ElementProbe.cs, surface=tabbar): the top tab bar of the product, which is also
// the window's title bar, with N session tabs, scrolled to a given place, in the probe's hidden window.
// When the loaded product build contains OpenCodePinnedHomeTab, the real product class pins Home; against an older
// base build (16caadd) it builds that build's unpinned Home as item 0 for before/after comparison.
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace CardProbe;

internal static class TabBarProbe
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    internal sealed record Scene(FrameworkElement Root, FrameworkElement Frame, Func<Func<Task>, Task> Arrange, Func<object> Measure);

    internal static Scene Build(double width, Func<string, string, string> option)
    {
        var count = int.Parse(option("tabs", "3"));
        var select = option("select", "home");
        var scroll = option("scroll", "start");
        var early = option("early", "0") == "1";
        var action = option("action", "");

        var strip = new TabView
        {
            TabWidthMode = TabViewWidthMode.Equal,
            CanReorderTabs = true,
            CanDragTabs = false,
            AllowDropTabs = true,
            IsAddTabButtonVisible = true,
            TabStripFooter = new Grid
            {
                Name = "TitleBarDragRegion",
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                MinWidth = double.Parse(option("footer", "186")),
            },
        };
        AutomationProperties.SetAutomationId(strip, "OpenCodeSessionTabs");

        var pinnedType = option("mode", "auto") == "base"
            ? null
            : ProbeApp.Product.GetType("FluentCode.Pages.OpenCode.OpenCodePinnedHomeTab");
        var mode = pinnedType is not null ? "pinned" : "base";

        TabViewItem home;
        object? pinned = null;
        TabView? pin = null;
        if (pinnedType is not null)
        {
            home = new TabViewItem { IsClosable = false };
            strip.TabItems.Add(home);
            pinned = Activator.CreateInstance(pinnedType, Any, null, [strip, home], null)!;
            pin = pinnedType.GetField("_pin", Any)?.GetValue(pinned) as TabView;
        }
        else
        {
            home = BaseHomeItem();
            strip.TabItems.Add(home);
        }

        var sessions = new List<TabViewItem>();
        for (var index = 1; index <= count; index++)
        {
            var item = MakeSessionTab(index);
            sessions.Add(item);
            if (early) strip.TabItems.Add(item);
        }

        object Target() => select == "home" || sessions.Count == 0
            ? home
            : select == "last" ? sessions[^1] : sessions[Math.Clamp(int.Parse(select) - 1, 0, sessions.Count - 1)];

        if (early) strip.SelectedItem = Target();

        // The page's own mapping of the selected tab's fill (OpenCodePage.xaml, Resources): the layer colour, not the stock opaque one.
        var root = (Grid)XamlReader.Load("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Grid.Resources><ResourceDictionary><ResourceDictionary.ThemeDictionaries>
                <ResourceDictionary x:Key="Default"><StaticResource x:Key="TabViewItemHeaderBackgroundSelected" ResourceKey="LayerFillColorDefaultBrush" /></ResourceDictionary>
                <ResourceDictionary x:Key="Light"><StaticResource x:Key="TabViewItemHeaderBackgroundSelected" ResourceKey="LayerFillColorDefaultBrush" /></ResourceDictionary>
                <ResourceDictionary x:Key="HighContrast"><StaticResource x:Key="TabViewItemHeaderBackgroundSelected" ResourceKey="SystemColorWindowColorBrush" /></ResourceDictionary>
              </ResourceDictionary.ThemeDictionaries></ResourceDictionary></Grid.Resources>
            </Grid>
            """);
        root.Width = width;
        root.HorizontalAlignment = HorizontalAlignment.Left;
        root.Children.Add(strip);

        async Task Arrange(Func<Task> settle)
        {
            if (!early)
            {
                foreach (var item in sessions) strip.TabItems.Add(item);
                strip.SelectedItem = Target();
            }
            pinned?.GetType().GetMethod("Refresh", Any)?.Invoke(pinned, null);
            await settle();

            if (Viewer(strip) is { } viewer && scroll != "start")
            {
                var offset = scroll switch
                {
                    "end" => viewer.ScrollableWidth,
                    "middle" => viewer.ScrollableWidth / 2,
                    _ => double.Parse(scroll),
                };
                viewer.ChangeView(offset, null, null, true);
                await settle();
            }

            if (action.Length > 0)
            {
                switch (action)
                {
                    case "clickhome":
                        if (pin is not null) pin.SelectedIndex = 0;
                        else strip.SelectedItem = home;
                        break;
                    case "add":
                        var added = MakeSessionTab(sessions.Count + 1);
                        sessions.Add(added);
                        strip.TabItems.Add(added);
                        break;
                    case "close":
                        if (sessions.Count > 0)
                        {
                            var removed = strip.SelectedItem is TabViewItem sel && sessions.Contains(sel) ? sel : sessions[^1];
                            sessions.Remove(removed);
                            strip.TabItems.Remove(removed);
                        }
                        break;
                    case "closelast":
                        foreach (var s in sessions.ToArray()) strip.TabItems.Remove(s);
                        sessions.Clear();
                        strip.SelectedItem = home;
                        break;
                    case "reorder":
                        if (sessions.Count >= 2)
                        {
                            var moved = sessions[^1];
                            strip.TabItems.Remove(moved);
                            strip.TabItems.Insert(0, moved);
                            await settle();
                            // Simulate OpenCodePage.QueuePinnedHomeNormalization keeping Home at index 0.
                            var homeIdx = strip.TabItems.IndexOf(home);
                            if (homeIdx > 0)
                            {
                                var sel = strip.SelectedItem;
                                strip.TabItems.RemoveAt(homeIdx);
                                strip.TabItems.Insert(0, home);
                                if (sel is not null && strip.TabItems.Contains(sel)) strip.SelectedItem = sel;
                            }
                        }
                        break;
                }
                await settle();
            }
        }

        object Measure()
        {
            double[] Box(FrameworkElement element)
            {
                var box = element.TransformToVisual(strip).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                return [Math.Round(box.X, 3), Math.Round(box.Y, 3), Math.Round(box.Width, 3), Math.Round(box.Height, 3)];
            }
            double[]? Shown(FrameworkElement? element) => element is not null && Visible(element) && element.ActualWidth > 0 ? Box(element) : null;

            var list = List(strip);
            var viewer = Viewer(strip);
            var presenter = list is null ? null : Named(list, "ScrollContentPresenter");
            var view = presenter is null ? null : Box(presenter);
            var shownHome = pinned is not null
                ? pinned.GetType().GetProperty("Tab", Any)?.GetValue(pinned) as TabViewItem
                : Descendants(strip).OfType<TabViewItem>().FirstOrDefault(item => AutomationProperties.GetAutomationId(item) == "OpenCodeHomeTab" && Visible(item));
            var homeBox = shownHome is null ? null : Box(shownHome);

            var tabs = new List<double[]>();
            double overlap = 0;
            foreach (var item in sessions)
            {
                if (VisualTreeHelper.GetParent(item) is null || !Visible(item) || item.ActualWidth <= 0) continue;
                var box = Box(item);
                if (view is not null)
                {
                    double left = Math.Max(box[0], view[0]), right = Math.Min(box[0] + box[2], view[0] + view[2]);
                    if (right <= left) continue;
                    box = [Math.Round(left, 3), box[1], Math.Round(right - left, 3), box[3], sessions.IndexOf(item) + 1];
                }
                tabs.Add(box);
                if (homeBox is not null)
                    overlap = Math.Max(overlap, Math.Min(box[0] + box[2], homeBox[0] + homeBox[2]) - Math.Max(box[0], homeBox[0]));
            }

            // Where a click inside Home's box lands: the topmost element XAML's own hit test gives for the point.
            var misses = new List<string>();
            var points = 0;
            if (shownHome is not null)
            {
                foreach (var x in new[] { 0.5, 4, 12, 24, 36, 41.5, 44, 47.5 })
                {
                    foreach (var y in new[] { 2.0, 16, 30 })
                    {
                        points++;
                        var point = shownHome.TransformToVisual(null).TransformPoint(new Point(x, y));
                        var top = VisualTreeHelper.FindElementsInHostCoordinates(point, strip.XamlRoot.Content).FirstOrDefault();
                        var inside = false;
                        for (DependencyObject? node = top; node is not null; node = VisualTreeHelper.GetParent(node))
                            if (ReferenceEquals(node, shownHome)) { inside = true; break; }
                        if (!inside) misses.Add($"{x},{y}:{top?.GetType().Name}[{(top as FrameworkElement)?.Name}]");
                    }
                }
            }

            string? Line(FrameworkElement? item)
                => item is null ? null
                    : Named(item, "BottomBorderLine") is { } line
                        ? (line.Visibility == Visibility.Collapsed ? "none" : line.Margin.Left + "," + line.Margin.Right) + " sep=" + (Named(item, "TabSeparator")?.Opacity)
                        : "no template";

            var addButton = pinned is not null
                ? pinned.GetType().GetMethod("FindAddButton", Any)?.Invoke(pinned, null) as Button
                : AllNamed(strip, "AddButton").FirstOrDefault();

            var partsFound = pinned?.GetType().GetField("_partsFound", Any)?.GetValue(pinned) as bool?;

            return new
            {
                mode,
                tabs = count,
                select,
                scroll,
                early,
                action,
                home = homeBox,
                first = tabs.FirstOrDefault(),
                last = tabs.LastOrDefault(),
                shown = tabs.Count,
                view,
                offset = viewer is null ? null : new[] { Math.Round(viewer.HorizontalOffset, 3), Math.Round(viewer.ScrollableWidth, 3), Math.Round(viewer.ExtentWidth, 3), Math.Round(viewer.ViewportWidth, 3) },
                dec = Shown(list is null ? null : Named(list, "ScrollDecreaseButton")),
                inc = Shown(list is null ? null : Named(list, "ScrollIncreaseButton")),
                add = Shown(addButton),
                footer = Shown((FrameworkElement)strip.TabStripFooter),
                bar = new[] { Math.Round(strip.ActualWidth, 3), Math.Round(strip.ActualHeight, 3) },
                overlap = Math.Round(Math.Max(0, overlap), 3),
                hit = $"{points - misses.Count}/{points}",
                misses,
                widths = sessions.Take(3).Select(item => double.IsNaN(item.Width) ? -1 : Math.Round(item.Width, 3)).ToArray(),
                actualWidths = sessions.Take(3).Select(item => Math.Round(item.ActualWidth, 3)).ToArray(),
                seam = new { home = Line(shownHome), tab1 = Line(sessions.FirstOrDefault()), selected = strip.SelectedIndex, pin = pin?.SelectedIndex, partsFound },
                a11y = shownHome is null ? null : new
                {
                    id = AutomationProperties.GetAutomationId(shownHome),
                    name = AutomationProperties.GetName(shownHome),
                    tooltip = ToolTipService.GetToolTip(shownHome)?.ToString(),
                    pos = AutomationProperties.GetPositionInSet(shownHome),
                    size = AutomationProperties.GetSizeOfSet(shownHome),
                    placeholderView = pinned is not null ? AutomationProperties.GetAccessibilityView(home).ToString() : null,
                },
            };
        }

        return new Scene(root, strip, Arrange, Measure);
    }

    private static TabViewItem MakeSessionTab(int index)
    {
        var item = new TabViewItem
        {
            Header = "会话 " + index,
            IsClosable = true,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(item, "OpenCodeSessionTab.ses_" + index);
        return item;
    }

    private static TabViewItem BaseHomeItem()
    {
        var item = new TabViewItem
        {
            IsClosable = false,
            MinWidth = 48,
            MaxWidth = 48,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Header = new FontIcon
            {
                Glyph = "\uE80F",
                FontSize = 16,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        AutomationProperties.SetAutomationId(item, "OpenCodeHomeTab");
        AutomationProperties.SetName(item, "首页");
        ToolTipService.SetToolTip(item, "首页（/sessions）");
        return item;
    }

    private static Grid? Container(TabView strip) => Named(strip, "TabContainerGrid") as Grid;
    private static FrameworkElement? List(TabView strip) => Container(strip)?.Children.OfType<FrameworkElement>().FirstOrDefault(child => child.Name == "TabListView");
    private static ScrollViewer? Viewer(TabView strip) => List(strip) is { } list ? Descendants(list).OfType<ScrollViewer>().FirstOrDefault() : null;

    private static bool Visible(DependencyObject node)
    {
        for (DependencyObject? at = node; at is not null; at = VisualTreeHelper.GetParent(at))
            if (at is UIElement { Visibility: Visibility.Collapsed }) return false;
        return true;
    }

    private static FrameworkElement? Named(DependencyObject root, string name) => AllNamed(root, name).FirstOrDefault();
    private static IEnumerable<FrameworkElement> AllNamed(DependencyObject root, string name) => Descendants(root).OfType<FrameworkElement>().Where(element => element.Name == name);

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int index = 0, count = VisualTreeHelper.GetChildrenCount(root); index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var deeper in Descendants(child)) yield return deeper;
        }
    }
}
