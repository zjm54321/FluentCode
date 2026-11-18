// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace FluentCode.Pages.OpenCode;

// The panel of a Grid: equal columns, rows as tall as their tallest cell. How many columns, and how wide, is
// upstream's CSS (NativeUiStyleMath.GridTracks). It is worked out while measuring, from the width the panel is
// offered, so a Grid has its final columns in its first layout pass and needs no size handler.
internal sealed partial class NativeUiGridPanel : Panel
{
    internal int Columns { get; set; } = 2;
    internal double MinChildWidth { get; set; }
    internal double Gap { get; set; }
    private double[] _rows = [];

    private (int Count, double Track) Tracks(double width)
    {
        if (double.IsFinite(width)) return NativeUiStyleMath.GridTracks(width, Columns, MinChildWidth, Gap);
        // No width to divide (a Grid inside something as wide as its content): the columns the card asks for, each
        // as wide as the widest cell wants to be.
        var count = Math.Clamp(Columns, 1, 12); var widest = 0d;
        foreach (var child in Children) { child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); widest = Math.Max(widest, child.DesiredSize.Width); }
        return (count, Math.Max(widest, MinChildWidth));
    }
    protected override Size MeasureOverride(Size availableSize)
    {
        var (count, track) = Tracks(availableSize.Width);
        var rows = new double[(Children.Count + count - 1) / count];
        for (var index = 0; index < Children.Count; index++)
        {
            Children[index].Measure(new Size(track, double.PositiveInfinity));
            rows[index / count] = Math.Max(rows[index / count], Children[index].DesiredSize.Height);
        }
        _rows = rows; var height = Gap * Math.Max(0, rows.Length - 1);
        foreach (var row in rows) height += row;
        return new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : count * track + Gap * (count - 1), height);
    }
    // Places the cells at the heights they reported in measure; nothing is measured here.
    protected override Size ArrangeOverride(Size finalSize)
    {
        var (count, track) = NativeUiStyleMath.GridTracks(finalSize.Width, Columns, MinChildWidth, Gap); var top = 0d;
        for (var index = 0; index < Children.Count; index++)
        {
            var row = index / count; var height = row < _rows.Length ? _rows[row] : Children[index].DesiredSize.Height;
            if (index > 0 && index % count == 0) top += (row - 1 < _rows.Length ? _rows[row - 1] : 0) + Gap;
            Children[index].Arrange(new Rect(index % count * (track + Gap), top, track, height));
        }
        return finalSize;
    }
}
