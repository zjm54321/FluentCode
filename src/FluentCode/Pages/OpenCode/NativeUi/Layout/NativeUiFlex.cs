// SPDX-License-Identifier: GPL-3.0-or-later
// The panel that places the children of Col, Form, Card, Row and Box. The arithmetic is CSS flexbox, computed by
// the FlexPanel of Uno.Toolkit.WinUI (a C# port of the Yoga engine). This is the only file that names that
// package (docs/dependencies.md); everything else speaks to the methods below, in the words a card uses.
//
// What this class adds to the package's panel:
//   - what each kind of child may do along a Row (Place): keep its size, shrink to a floor, or take what is left;
//   - a Row that does not fit wraps (MeasureOverride);
//   - gaps that depend on the two neighbours, for a column whose card gave none (Space);
//   - counters for the card probe.
// Everything is decided while measuring, from sizes measured there. Nothing here listens to a size change.
using System;
using System.Collections.Generic;
using System.Linq;
using FluentCode.Services.NativeUi;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Foundation;
using UnoFlex = Uno.Toolkit.UI;

namespace FluentCode.Pages.OpenCode;

internal sealed partial class NativeUiFlex : UnoFlex.FlexPanel
{
    /// <summary>The Tag of a Spacer's element.</summary>
    internal const string SpacerTag = "native-ui-spacer";

    // Counters for the card probe (tests/card-probe): numbers only, nothing here holds an element.
    internal static int Measures, Arranges, Replans, Narrower, AutoWraps;
    internal int Count;

    private bool _fitOrWrap;
    private Func<int, int, double>? _pairGap;
    // The top margin this panel added to a child, and the margin the child had of its own.
    private readonly Dictionary<FrameworkElement, (Thickness Own, Thickness Given)> _margins = new();

    protected override Size MeasureOverride(Size availableSize)
    {
        Measures++; Count++;
        // A child that was shown or hidden since the card was applied changes who is whose neighbour.
        if (_pairGap is not null) Space();
        if (_fitOrWrap)
        {
            // A Row keeps one line while the children that cannot shrink, and the floors of those that can, fit the
            // width it is offered. When they do not, it wraps: the alternative is a control cut at the card's edge.
            var wrap = false;
            if (double.IsFinite(availableSize.Width))
            {
                var need = 0d; var count = 0;
                foreach (var child in Children)
                {
                    if (child.Visibility == Visibility.Collapsed) continue;
                    count++;
                    var element = child as FrameworkElement;
                    if (element is not null) need += element.Margin.Left + element.Margin.Right;
                    if (element is { Width: >= 0 }) need += element.Width;
                    else if (GetShrink(child) == 0) { child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); need += child.DesiredSize.Width - (element is null ? 0 : element.Margin.Left + element.Margin.Right); }
                    else { var floor = GetFlexMinWidth(child); need += double.IsNaN(floor) ? 0 : floor; }
                }
                need += ColumnGap * Math.Max(0, count - 1);
                // One device pixel of tolerance: XAML cuts the width it offers down to a whole pixel (docs/testing.md, -PxSweep).
                wrap = need > availableSize.Width + 1;
            }
            var value = wrap ? UnoFlex.FlexWrap.Wrap : UnoFlex.FlexWrap.NoWrap;
            if (Wrap != value) { Wrap = value; if (wrap) AutoWraps++; }
        }
        return base.MeasureOverride(availableSize);
    }
    protected override Size ArrangeOverride(Size finalSize)
    {
        Arranges++;
        double width = DesiredSize.Width - Margin.Left - Margin.Right, height = DesiredSize.Height - Margin.Top - Margin.Bottom;
        // The base class plans again, from the sizes its children reported in measure, when it is given another size.
        if (Math.Abs(finalSize.Width - width) > 0.5 || Math.Abs(finalSize.Height - height) > 0.5) Replans++;
        if (finalSize.Width < width - 0.5) Narrower++;
        return base.ArrangeOverride(finalSize);
    }

    /// <summary>
    /// A vertical stack. <paramref name="gap"/> is the card's own gap; without one, <paramref name="pairGap"/> gives
    /// the distance between two neighbours by their positions (the earlier one, the later one).
    /// </summary>
    internal void Column(double gap, string align, string justify = "", Func<int, int, double>? pairGap = null)
    {
        Direction = UnoFlex.FlexDirection.Column; _fitOrWrap = false; Wrap = UnoFlex.FlexWrap.NoWrap;
        RowGap = ColumnGap = pairGap is null ? gap : 0; _pairGap = pairGap; Space();
        JustifyContent = Justify(justify);
        AlignItems = align switch { "start" => UnoFlex.FlexAlign.FlexStart, "center" => UnoFlex.FlexAlign.Center, "end" => UnoFlex.FlexAlign.FlexEnd, _ => UnoFlex.FlexAlign.Stretch };
        foreach (var child in Children) if (child is FrameworkElement element) Place(element, row: false);
        InvalidateMeasure();
    }
    /// <summary>
    /// A horizontal line. It wraps when the card says so, and when its children do not fit (MeasureOverride).
    /// <paramref name="stretch"/>: children are as tall as the line unless the card aligns them (a Box); otherwise
    /// they are centred on it (a Row).
    /// </summary>
    internal void Row(double gap, string align, string justify, bool wrap, bool stretch = false)
    {
        Direction = UnoFlex.FlexDirection.Row; _fitOrWrap = !wrap; if (wrap) Wrap = UnoFlex.FlexWrap.Wrap;
        RowGap = ColumnGap = gap; _pairGap = null; Space();
        JustifyContent = Justify(justify);
        AlignItems = align switch { "start" => UnoFlex.FlexAlign.FlexStart, "end" => UnoFlex.FlexAlign.FlexEnd, "stretch" => UnoFlex.FlexAlign.Stretch, "center" => UnoFlex.FlexAlign.Center, _ => stretch ? UnoFlex.FlexAlign.Stretch : UnoFlex.FlexAlign.Center };
        AlignContent = UnoFlex.FlexAlign.FlexStart;
        foreach (var child in Children) if (child is FrameworkElement element) Place(element, row: true);
        InvalidateMeasure();
    }
    private static UnoFlex.FlexJustify Justify(string justify)
        => justify switch { "center" => UnoFlex.FlexJustify.Center, "end" => UnoFlex.FlexJustify.FlexEnd, "between" => UnoFlex.FlexJustify.SpaceBetween, _ => UnoFlex.FlexJustify.FlexStart };

    /// <summary>
    /// Writes the neighbour gaps as top margins: the panel's own gap is one number for all children. A hidden
    /// child takes no gap, and the first shown child none above it.
    /// </summary>
    private void Space()
    {
        if (_pairGap is null && _margins.Count == 0) return;
        var previous = -1;
        for (var index = 0; index < Children.Count; index++)
        {
            if (Children[index] is not FrameworkElement child) continue;
            var own = _margins.TryGetValue(child, out var known) && child.Margin.Equals(known.Given) ? known.Own : child.Margin;
            var shown = child.Visibility != Visibility.Collapsed;
            var top = _pairGap is null || previous < 0 || !shown ? 0 : _pairGap(previous, index);
            var given = new Thickness(own.Left, own.Top + top, own.Right, own.Bottom);
            if (!child.Margin.Equals(given)) child.Margin = given;
            _margins[child] = (own, given);
            if (shown) previous = index;
        }
        foreach (var gone in _margins.Keys.Where(element => !Children.Contains(element)).ToArray()) _margins.Remove(gone);
        if (_pairGap is null) _margins.Clear();
    }

    /// <summary>
    /// What a child may do along the line. The panel has no floor of its own for content (CSS would use the
    /// narrowest the content can be), so each kind gets one here: a control keeps its natural size (the panel
    /// measures that itself, in its own measure pass), a field and a block of text get a fixed floor, a Spacer and
    /// a flex Box share what is left, starting from nothing.
    /// </summary>
    private static void Place(FrameworkElement child, bool row)
    {
        double grow = 0, shrink = 0, basis = double.NaN, floor = double.NaN;
        var model = child.Tag as NativeUiElement; var metrics = NativeUiMetrics.Current;
        var flex = model is null ? 0 : Math.Clamp(NativeUiComponentTheme.Number(model, "flex"), 0, 1000);
        if (Equals(child.Tag, SpacerTag)) { grow = 1; shrink = 1; floor = 0; } // Upstream: flex 1 1 auto.
        else if (flex > 0) { grow = flex; shrink = 1; basis = 0; } // Upstream: flex N 1 0%.
        else if (!row) { } // A column never squeezes a child below the height it asks for.
        else if (model is not null && NativeUiTheme.Prop(model, "width") is double or string { Length: > 0 }) { } // A Box with its own width keeps it.
        else if (child is TextBox or ComboBox or CalendarDatePicker) { grow = 1; shrink = 1; basis = 0; floor = metrics.RowFieldMin; }
        else if (child is ButtonBase { HorizontalAlignment: HorizontalAlignment.Stretch }) grow = 1; // A block button.
        // A Badge is a Grid around the shared pill. Upstream: flex none.
        else if (child is Grid { Children.Count: > 0 } pill && pill.Children[0].GetType().Name.Contains("Label", StringComparison.Ordinal)) { }
        else if (child is ButtonBase or ToggleSwitch or Image or IconElement or PersonPicture or ProgressRing) { }
        else if (child is ContentControl { Content: IconElement }) { } // An Icon: its glyph in a host.
        else if (child is TextBlock or RichTextBlock) { shrink = 1; floor = metrics.RowTextMin; }
        else { shrink = 1; floor = 0; }
        SetGrow(child, grow); SetShrink(child, shrink); SetBasis(child, basis); SetFlexMinWidth(child, floor);
    }
}
