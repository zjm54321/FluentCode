using System;
using static FluentCode.TitleBarDragRegionCalculator;

internal static class TitleBarDragRegionCalculatorTests
{
    internal static void Run()
    {
        int assertions = 0;
        void Check(bool condition, string label)
        {
            assertions++;
            if (!condition) throw new InvalidOperationException("titlebar." + label);
        }

        // Real tab/footer positions change with DPI; the physical inset is already in pixels.
        foreach (var (scale, x, width, height, stripHeight) in new[]
        {
            (1.00, 900, 150, 40, 10),
            (1.25, 1125, 187, 50, 12),
            (1.50, 1350, 225, 60, 15),
            (1.75, 1575, 262, 70, 17),
        })
        {
            var regions = Calculate(new Bounds(900, 0, 300, 40), new TopStrip(0, 10), scale,
                (int)(1200 * scale), (int)(720 * scale), (int)Math.Ceiling(150 * scale));
            Check(regions.Target == new PixelRect(x, 0, width, height), $"footer-clipped-at-{scale:0.00}");
            Check(regions.Strip == new PixelRect(0, 0, x + width, stripHeight), $"strip-above-tab-or-plus-at-{scale:0.00}");
        }

        // 12 overflowing tabs: the footer moves 600 px right without changing size.
        var narrow = Calculate(new Bounds(900, 0, 280, 40), null, 1, 1200, 720, 150);
        var wide = Calculate(new Bounds(1500, 0, 280, 40), null, 1, 1800, 720, 150);
        Check(narrow.Target == new PixelRect(900, 0, 150, 40), "overflow-1200");
        Check(wide.Target == new PixelRect(1500, 0, 150, 40), "overflow-1800");
        Check(narrow != wide, "x-only-change-updates-native-region");
        Check(wide == Calculate(new Bounds(1499.5, -0.25, 280, 40.25), null, 1, 1800, 720, 150),
            "same-pixel-bounds-dedupe");
        Check(wide != Calculate(new Bounds(1500, 1, 280, 40), null, 1, 1800, 720, 150), "y-change");
        Check(wide != Calculate(new Bounds(1500, 0, 280, 40), null, 1, 1800, 720, 151), "width-change");
        Check(wide != Calculate(new Bounds(1500, 0, 280, 39), null, 1, 1800, 720, 150), "height-change");
        Check(wide != Calculate(new Bounds(1500, 0, 280, 40), new TopStrip(0, 10), 1, 1800, 720, 150),
            "added-top-strip-updates-native-region");

        var welcome = Calculate(new Bounds(0, 0, 800, 48), null, 1.5, 1200, 900, 210);
        Check(welcome == new Regions(new PixelRect(0, 0, 990, 72), null), "welcome-no-tabs");
        var clipped = Calculate(new Bounds(-5, -3, 100, 60), new TopStrip(1.5, 6.75), 1, 90, 48, 10);
        Check(clipped.Target == new PixelRect(0, 0, 80, 48), "clamp-client-edges");
        Check(clipped.Strip == new PixelRect(0, 2, 80, 4), "strip-rounds-inward");
        Check(Calculate(null, new TopStrip(0, 0), 1, 90, 48, 10) == default, "no-space-above-tabs");
        Check(Calculate(null, new TopStrip(0.5, 1.25), 1, 90, 48, 10) == default, "no-full-pixel-above-tabs");
        Check(Calculate(null, new TopStrip(10, 5), 1, 90, 48, 10) == default, "tabs-above-strip-origin");

        var valid = new Bounds(0, 0, 40, 40);
        foreach (var scale in new[] { 0, -1, double.NaN, double.PositiveInfinity })
            Check(Calculate(valid, new TopStrip(0, 10), scale, 90, 48, 10) == default, "invalid-scale-" + scale);
        foreach (var bounds in new[]
        {
            new Bounds(double.NaN, 0, 40, 40), new Bounds(0, double.NegativeInfinity, 40, 40),
            new Bounds(0, 0, 0, 40), new Bounds(0, 0, 40, -10), new Bounds(0, 0, 40, double.NaN),
            new Bounds(0, 0, double.PositiveInfinity, 40), new Bounds(0, 0, double.MaxValue, 40),
            new Bounds(100, 0, 40, 40), new Bounds(0, -80, 40, 40),
        })
            Check(Calculate(bounds, null, 1.5, 90, 48, 10) == default, "non-renderable-target-" + bounds);
        Check(Calculate(valid, null, 1, 90, 0, 10) == default, "zero-client-height");
        Check(Calculate(valid, null, 1, 0, 48, 0) == default, "zero-client-width");
        Check(Calculate(valid, null, 1, 90, 48, 96) == default, "inset-consuming-client-width");
        Check(Calculate(valid, null, 1, 90, 48, -1) == default, "invalid-inset");
        Check(Calculate(valid, new TopStrip(0, double.NaN), 1, 90, 48, 10) == new Regions(new PixelRect(0, 0, 40, 40), null),
            "invalid-strip-does-not-drop-valid-footer");

        Console.WriteLine($"PASS: {assertions} title-bar drag rectangle assertions.");
    }
}
