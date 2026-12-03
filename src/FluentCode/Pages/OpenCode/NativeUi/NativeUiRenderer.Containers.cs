// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using FluentCode.Services.NativeUi;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode.Pages.OpenCode;

// The containers of a card: the cases that decide where their children go. They are the layout lane's part of the
// renderer; every other case (text, controls, media, drawing) is in the other partials. The numbers a container
// uses when the card gives none come from NativeUiMetrics.Current (Layout/NativeUiMetrics.cs).
internal sealed partial class NativeUiRenderer
{
    // Where the stack being applied sits, for the gap between two of its blocks. Children are created inside their
    // parent's Apply, so the value a container sets is the one its children read.
    private NativeUiTier _tier;
    private UIElement[] Blocks(NativeUiElement node, string key, int depth, NativeUiTier tier)
    {
        var outer = _tier; _tier = tier;
        try { return Children(P(node, "children"), key + "/children", depth + 1).Cast<UIElement>().ToArray(); }
        finally { _tier = outer; }
    }
    // The models of a stack's children, in the order Children() yields their elements.
    private static void Models(object? value, List<NativeUiElement> models)
    {
        if (value is NativeUiElement element) models.Add(element);
        else if (value is IReadOnlyList<object?> list) foreach (var item in list) Models(item, models);
        else if (value is not null) models.Add(new("Text", new Dictionary<string, object?>()));
    }
    private static bool HasGap(NativeUiElement node) => P(node, "gap") is int or double and not double.NaN;
    // A stack whose card gave no gap asks the look for the distance between each two neighbours (the pair table,
    // NativeUiDefaultMetrics.Gap). closesCard: this stack is the card's own, so a Caption that ends it closes the card.
    private static Func<int, int, double> PairGap(NativeUiElement node, NativeUiTier tier, bool closesCard = false)
    {
        var models = new List<NativeUiElement>(); Models(P(node, "children"), models); var metrics = NativeUiMetrics.Current;
        return (previous, next) => next < models.Count ? metrics.Gap(models[previous], models[next], tier, closesCard && next == models.Count - 1) : 0;
    }
    private Visual? CreateContainer(string type, string key, int depth)
    {
        switch (type)
        {
            case "Card":
                var cardPanel = new NativeUiFlex(); var card = new Border { Child = cardPanel }; var cardVisual = new Visual(card);
                cardVisual.Apply = node =>
                {
                    // The card's own frame, or a Card inside it.
                    var framed = NativeUiTheme.Framed(node); var tier = framed ? NativeUiTier.Card : NativeUiTier.Nested;
                    Sync(cardPanel, Blocks(node, key, depth, tier)); NativeUiTheme.Card(card, node);
                    cardPanel.Column(NativeUiTheme.Gap(P(node, "gap")), "", pairGap: HasGap(node) ? null : PairGap(node, tier, closesCard: framed));
                };
                return cardVisual;
            case "Col":
                var col = new NativeUiFlex(); var colVisual = new Visual(col);
                colVisual.Apply = node =>
                {
                    Sync(col, Blocks(node, key, depth, _tier));
                    // A child fills the column's width unless the column aligns it. Upstream: a Button, a Badge and a
                    // SegmentedControl are as wide as their content and sit at the start, unless they are `block`.
                    var models = new List<NativeUiElement>(); Models(P(node, "children"), models); var index = 0;
                    // The same guard as the Row: were the two counts ever to differ, nobody hugs.
                    var matched = models.Count == col.Children.Count;
                    foreach (var child in col.Children.OfType<FrameworkElement>())
                    {
                        var hugs = matched && models[index].TypeName is "Button" or "IconButton" or "Badge" or "SegmentedControl" && !B(models[index], "block"); index++;
                        child.HorizontalAlignment = S(node, "align") switch { "start" => HorizontalAlignment.Left, "center" => HorizontalAlignment.Center, "end" => HorizontalAlignment.Right, _ => hugs ? HorizontalAlignment.Left : HorizontalAlignment.Stretch };
                    }
                    // A Col that is the card's root is the card's own stack, as a Card that is its frame is.
                    col.Column(NativeUiTheme.Gap(P(node, "gap")), S(node, "align"), pairGap: HasGap(node) ? null : PairGap(node, _tier, closesCard: depth == 0));
                };
                return colVisual;
            case "Row":
                var row = new NativeUiFlex(); var rowVisual = new Visual(row);
                rowVisual.Apply = node =>
                {
                    Sync(row, Blocks(node, key, depth, _tier));
                    // The pictures of the Row: an Image, or a Box holding nothing but one.
                    var models = new List<NativeUiElement>(); Models(P(node, "children"), models); var pictures = new List<FrameworkElement>();
                    for (var i = 0; i < models.Count && i < row.Children.Count; i++)
                        if (row.Children[i] is FrameworkElement element && (models[i].TypeName == "Image" || models[i].TypeName == "Box" && P(models[i], "children") is IReadOnlyList<object?> { Count: 1 } only && only[0] is NativeUiElement { TypeName: "Image" })) pictures.Add(element);
                    var metrics = NativeUiMetrics.Current;
                    row.Row(pictures.Count > 0 ? metrics.RowPictureGap : HasGap(node) ? NativeUiTheme.Gap(P(node, "gap")) : metrics.RowGap, S(node, "align"), S(node, "justify"), B(node, "wrap"), pictures: pictures, models: models);
                };
                return rowVisual;
            case "Box":
                var panel = new NativeUiFlex(); var border = new Border { Child = panel }; var boxHost = new NativeUiBoxHost { Children = { border } }; var box = new Visual(boxHost);
                // CSS clamps an oversized radius ("full" = 1000) to a pill; WinUI draws a distorted outline, so clamp to half the short side.
                var radius = 0d; void FitRadius() => border.CornerRadius = new(NativeUiStyleMath.FitRadius(radius, border.ActualWidth, border.ActualHeight));
                border.SizeChanged += (_, _) => { if (!box.Disposed) FitRadius(); };
                box.Apply = node =>
                {
                    Sync(panel, Blocks(node, key, depth, NativeUiTier.Nested));
                    // Upstream: a Box is a column unless it says row; its children are as tall as a row's line.
                    var boxModels = new List<NativeUiElement>(); Models(P(node, "children"), boxModels);
                    if (S(node, "direction") == "row") panel.Row(NativeUiTheme.Gap(P(node, "gap")), S(node, "align"), S(node, "justify"), B(node, "wrap"), stretch: true, models: boxModels);
                    else panel.Column(NativeUiTheme.Gap(P(node, "gap")), S(node, "align"), S(node, "justify"));
                    border.Padding = new(NativeUiTheme.Gap(P(node, "padding"), 0)); radius = NativeUiComponentTheme.Radius(P(node, "radius")).TopLeft; FitRadius();
                    border.Background = S(node, "background").Length > 0 ? ComponentBrush(S(node, "background"), true) : null;
                    // Raw colours do not follow the app theme; text on them switches to the legible ramp (OIU onColor).
                    border.RequestedTheme = NativeUiTheme.ContrastTheme(S(node, "background"));
                    border.BorderBrush = ComponentBrush("faint"); border.BorderThickness = new(B(node, "border") ? 1 : 0);
                    NativeUiComponentTheme.Length(border, P(node, "width")); NativeUiComponentTheme.Length(border, P(node, "height"), true);
                    boxHost.Tag = node; boxHost.InvalidateMeasure();
                }; return box;
            case "Grid":
                var grid = new NativeUiGridPanel(); var gridVisual = new Visual(grid);
                gridVisual.Apply = node =>
                {
                    Sync(grid, Blocks(node, key, depth, NativeUiTier.Nested));
                    grid.Columns = (int)Math.Clamp(N(node, "columns", 2), 1, 12); grid.MinChildWidth = Math.Max(0, N(node, "minChildWidth"));
                    grid.Gap = HasGap(node) ? NativeUiTheme.Gap(P(node, "gap")) : NativeUiMetrics.Current.GridGap;
                    // A keypad (every cell a button) keeps the columns the card gave it at any width, as before.
                    var cells = new List<NativeUiElement>(); Models(P(node, "children"), cells);
                    var keypad = cells.Count > 0 && cells.All(cell => cell.TypeName is "Button" or "IconButton");
                    // The least cell width the look gives a Grid without one, but no more than its widest cell would like
                    // (a cell that is a bare string is text): a week of small boxes keeps its seven columns.
                    var metrics = NativeUiMetrics.Current; var widest = Math.Ceiling(NativeUiCardWidth.Part(P(node, "children"), metrics));
                    grid.CellFloor = keypad ? 0 : Math.Min(metrics.GridCellMin, widest); grid.Even = !keypad;
                    // A button fills its cell.
                    foreach (var child in grid.Children) if (child is Button button) button.HorizontalAlignment = HorizontalAlignment.Stretch;
                    grid.InvalidateMeasure();
                };
                return gridVisual;
            case "Form":
                var form = new NativeUiFlex(); var formVisual = new Visual(form);
                formVisual.Apply = node => { Sync(form, Blocks(node, key, depth, NativeUiTier.Form)); form.Column(0, "", pairGap: PairGap(node, NativeUiTier.Form)); }; return formVisual;
            case "Spacer": return new(new Border { MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch, Tag = NativeUiFlex.SpacerTag });
            case "Carousel":
                // Comes to rest on item edges through the scroller's own snap points; NativeUiCarouselSnap says why the gap sits in
                // the items' margins. The type is Optional on purpose. With a mandatory type the platform replaces every ChangeView
                // target by a snap point inside the scrollable range (microsoft/microsoft-ui-xaml, tag winui3/release/2.6.5,
                // src/dxaml/xcp/dxaml/lib/ScrollViewer_Partial.cpp, ScrollViewer::AdjustOffsetWithMandatorySnapPoints). The far end
                // of the track is not an item edge, so the next button could then never show the last item completely. With an
                // optional type that function does nothing, and the points only go to DirectManipulation, as places to come to
                // rest for the input it handles. The scroll bar never consults them (ScrollViewer::HandleHorizontalScroll).
                var track = new StackPanel { Orientation = Orientation.Horizontal }; var scroll = new ScrollViewer { Content = track, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Disabled, HorizontalSnapPointsType = SnapPointsType.Optional, HorizontalSnapPointsAlignment = Microsoft.UI.Xaml.Controls.Primitives.SnapPointsAlignment.Near };
                var previous = new Button { Content = NativeUiTheme.Icon("chevron-left"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Width = 32, Height = 32, Padding = new Thickness(0), Margin = new Thickness(4) };
                var next = new Button { Content = NativeUiTheme.Icon("chevron-right"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Width = 32, Height = 32, Padding = new Thickness(0), Margin = new Thickness(4) };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(previous, "上一组"); Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(next, "下一组");
                var carousel = new Visual(new Grid { Children = { scroll, previous, next } }); var itemGap = 0d; var margins = new Dictionary<FrameworkElement, (Thickness Own, Thickness Given)>();
                void Edges() { previous.Visibility = scroll.HorizontalOffset > 1 ? Visibility.Visible : Visibility.Collapsed; next.Visibility = scroll.ScrollableWidth - scroll.HorizontalOffset > 1 ? Visibility.Visible : Visibility.Collapsed; }
                double[] Extents() => track.Children.Select(child => child.DesiredSize.Width).ToArray();
                previous.Click += (_, _) => scroll.ChangeView(NativeUiCarouselSnap.Previous(Extents(), itemGap, scroll.HorizontalOffset, scroll.ViewportWidth), null, null);
                next.Click += (_, _) => scroll.ChangeView(NativeUiCarouselSnap.Next(Extents(), itemGap, scroll.HorizontalOffset, scroll.ViewportWidth, scroll.ScrollableWidth), null, null);
                scroll.ViewChanged += (_, _) => Edges(); scroll.SizeChanged += (_, _) => Edges();
                carousel.Apply = node =>
                {
                    var items = Children(P(node, "children"), key + "/children", depth + 1).ToArray(); var width = Math.Clamp(N(node, "itemWidth", 240), 80, 640); itemGap = NativeUiTheme.Gap(P(node, "gap"));
                    foreach (var item in items)
                    {
                        // The gap follows every item, added to whatever margin the item set for itself; the track takes the last one back.
                        var own = margins.TryGetValue(item, out var known) && item.Margin.Equals(known.Given) ? known.Own : item.Margin;
                        var given = new Thickness(own.Left, own.Top, own.Right + itemGap, own.Bottom);
                        item.Width = width; item.Margin = given; margins[item] = (own, given);
                    }
                    foreach (var gone in margins.Keys.Where(element => !items.Contains(element)).ToArray()) margins.Remove(gone);
                    track.Margin = new Thickness(0, 0, -itemGap, 0); Sync(track, items.Cast<UIElement>().ToArray()); Edges();
                };
                return carousel;
            default: return null;
        }
    }
}
