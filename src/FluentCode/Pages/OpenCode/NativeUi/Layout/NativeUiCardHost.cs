// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace FluentCode.Pages.OpenCode;

// The place of one card in the transcript: what the part shows (the card and the status line under it, or the
// placeholder, or the notice), one under the other, as wide as min(what the transcript offers, the card's class),
// centred horizontally inside the transcript column. The class is known before the first measure (NativeUiCardWidth,
// from the card's model), so the width is final in the first layout pass. This panel hands that width down and does
// nothing else: it places nothing inside the card and listens to no size event.
internal sealed partial class NativeUiCardHost : Panel
{
    private double _class = double.PositiveInfinity, _width;
    /// <summary>The widest the card may be, in DIP: one of the three classes of INativeUiMetrics.</summary>
    internal double Class
    {
        get => _class;
        set { if (_class == value) return; _class = value; InvalidateMeasure(); }
    }
    /// <summary>Between two children that are shown.</summary>
    internal double Spacing { get; set; }

    internal NativeUiCardHost() => HorizontalAlignment = HorizontalAlignment.Stretch;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = Math.Min(availableSize.Width, _class); double height = 0, widest = 0; var shown = 0;
        foreach (var child in Children)
        {
            child.Measure(new Size(width, double.PositiveInfinity));
            if (child.Visibility == Visibility.Collapsed) continue;
            height += child.DesiredSize.Height + (shown++ > 0 ? Spacing : 0); widest = Math.Max(widest, child.DesiredSize.Width);
        }
        // Nothing limits the width (a parent as wide as its content, and no class yet): as wide as what is shown.
        _width = double.IsFinite(width) ? width : widest;
        return new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : _width, height);
    }
    protected override Size ArrangeOverride(Size finalSize)
    {
        var width = Math.Min(finalSize.Width, _width);
        var left = NativeUiCardWidth.CenterOffset(finalSize.Width, width);
        double top = 0;
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            child.Arrange(new Rect(left, top, width, child.DesiredSize.Height)); top += child.DesiredSize.Height + Spacing;
        }
        return finalSize;
    }
}
