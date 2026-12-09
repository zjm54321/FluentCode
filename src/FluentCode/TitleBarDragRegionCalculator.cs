using System;

namespace FluentCode;

/// <summary>Converts live XAML bounds (DIP) into whole client pixels reserved for dragging.</summary>
internal static class TitleBarDragRegionCalculator
{
    internal readonly record struct Bounds(double X, double Y, double Width, double Height);
    internal readonly record struct TopStrip(double Top, double InteractiveTop);
    internal readonly record struct PixelRect(int X, int Y, int Width, int Height);
    internal readonly record struct Regions(PixelRect? Target, PixelRect? Strip);

    internal static Regions Calculate(Bounds? target, TopStrip? topStrip, double scale,
        int clientWidth, int clientHeight, int rightInset)
    {
        if (!double.IsFinite(scale) || scale <= 0 || clientHeight <= 0
            || rightInset < 0 || clientWidth <= rightInset) return default;
        int rightLimit = clientWidth - rightInset;

        PixelRect? targetRect = null;
        if (target is { Width: > 0, Height: > 0 } bounds
            && double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height))
        {
            targetRect = Clip(bounds.X * scale, bounds.Y * scale,
                (bounds.X + bounds.Width) * scale, (bounds.Y + bounds.Height) * scale,
                rightLimit, clientHeight);
        }

        PixelRect? stripRect = topStrip is { } strip
            ? Clip(0, strip.Top * scale, rightLimit, strip.InteractiveTop * scale, rightLimit, clientHeight)
            : null;
        return new(targetRect, stripRect);
    }

    private static PixelRect? Clip(double left, double top, double right, double bottom, int maxX, int maxY)
    {
        if (!double.IsFinite(left) || !double.IsFinite(top) || !double.IsFinite(right) || !double.IsFinite(bottom))
            return null;

        // Round inward: a pixel even partially inside a tab or caption button must stay interactive.
        int x = (int)Math.Ceiling(Math.Clamp(left, 0, maxX));
        int y = (int)Math.Ceiling(Math.Clamp(top, 0, maxY));
        int width = (int)Math.Floor(Math.Clamp(right, 0, maxX)) - x;
        int height = (int)Math.Floor(Math.Clamp(bottom, 0, maxY)) - y;
        return width > 0 && height > 0 ? new(x, y, width, height) : null;
    }
}
