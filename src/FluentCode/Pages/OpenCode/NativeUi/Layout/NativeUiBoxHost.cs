// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using FluentCode.Services.NativeUi;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace FluentCode.Pages.OpenCode;

// Hosts one Box so a percentage width/height resolves against the space its parent
// offers (Col, Card, Box or a Row cell), as OIU's CSS lengths do, instead of stretching.
internal sealed partial class NativeUiBoxHost : Panel
{
    internal static double? Percent(object? model, string key) => model is NativeUiElement node ? NativeUiStyleMath.Percent(NativeUiTheme.String(node, key)) : null;
    private bool Sized(string key) => Tag is NativeUiElement node && NativeUiTheme.Prop(node, key) is double or string { Length: > 0 };
    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count == 0) return new(0, 0);
        var width = Percent(Tag, "width") is { } w && double.IsFinite(availableSize.Width) ? availableSize.Width * w : double.NaN;
        var height = Percent(Tag, "height") is { } h && double.IsFinite(availableSize.Height) ? availableSize.Height * h : double.NaN;
        var child = Children[0];
        child.Measure(new(double.IsNaN(width) ? availableSize.Width : width, double.IsNaN(height) ? availableSize.Height : height));
        return new(double.IsNaN(width) ? child.DesiredSize.Width : width, double.IsNaN(height) ? child.DesiredSize.Height : height);
    }
    // The measured size already holds the resolved length; a sized Box sits at the start of a
    // wider slot (CSS keeps an explicit width under align-items: stretch) instead of centring.
    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count == 0) return finalSize;
        Children[0].Arrange(new Rect(0, 0, Sized("width") ? Math.Min(finalSize.Width, DesiredSize.Width) : finalSize.Width, Sized("height") ? Math.Min(finalSize.Height, DesiredSize.Height) : finalSize.Height));
        return finalSize;
    }
}
