using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace FluentCode.Pages.OpenCode;

/// <summary>
/// Small speedometer or infinity glyph for the composer toolbar. Tick count, order and selection come from
/// <see cref="OpenCodeComposerEffort.Ticks"/>. Strokes use themed styles so light/dark/high-contrast switch live.
/// </summary>
internal sealed class OpenCodeComposerEffortGauge : Canvas
{
    // 24×20 DIP glyph box; the pivot sits low so the 140° fan uses the full width while the ink stays optically centred.
    // Every level keeps its own tick (the needle stops short of the scale), so 3/4/5 levels always read as 3/4/5 marks.
    private const double PivotX = 12, PivotY = 15.5;
    private const double TickInner = 8.25, TickOuter = 11, Tick = 1.75, Needle = 5.5, NeedleThickness = 1.75, Pivot = 3.5;

    private IReadOnlyList<OpenCodeEffortTick> _ticks = Array.Empty<OpenCodeEffortTick>();
    private bool _dimmed;
    private double? _needleAngle;

    internal OpenCodeComposerEffortGauge()
    {
        Width = 24;
        Height = 20;
        IsHitTestVisible = false;
        AutomationProperties.SetAccessibilityView(this, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        ActualThemeChanged += (_, _) => Draw();
    }

    internal void Render(IReadOnlyList<OpenCodeEffortTick> ticks) { _ticks = ticks; Draw(); }

    internal void RenderPersistent(bool selected) => Render(new[] { new OpenCodeEffortTick("persistent", -90, selected, IsPersistent: true) });

    /// <summary>Mirrors the host button's enabled state (a Canvas has no disabled visual of its own).</summary>
    internal bool Dimmed
    {
        get => _dimmed;
        set { if (_dimmed == value) return; _dimmed = value; Draw(); }
    }

    private void Draw()
    {
        Children.Clear();
        var accent = _dimmed ? "TextFillColorDisabledBrush" : "AccentTextFillColorPrimaryBrush";
        var quiet = _dimmed ? "TextFillColorDisabledBrush" : "TextFillColorTertiaryBrush";
        if (_ticks.Count == 1 && _ticks[0].IsPersistent)
        {
            _needleAngle = null;
            DrawPersistent(_ticks[0].Selected, accent, quiet);
            return;
        }
        // Scale fills up to the chosen level (like a speedometer sweep); levels above it stay quiet.
        var selectedIndex = -1;
        for (var i = 0; i < _ticks.Count; i++) if (_ticks[i].Selected) { selectedIndex = i; break; }
        for (var i = 0; i < _ticks.Count; i++)
            Children.Add(Ray(_ticks[i].Angle, TickInner, TickOuter, Tick, selectedIndex >= 0 && i <= selectedIndex ? accent : quiet));
        if (selectedIndex >= 0)
        {
            var needle = Ray(_ticks[selectedIndex].Angle, 0, Needle, NeedleThickness, accent);
            Children.Add(needle);
            // Level change: the needle swings from its previous angle about the pivot (250ms Point-to-point).
            var angle = _ticks[selectedIndex].Angle;
            if (_needleAngle is { } previous && previous != angle)
                FluentCode.Motion.FluentMotion.RotateIn(needle, (float)(previous - angle), new System.Numerics.Vector2((float)PivotX, (float)PivotY));
            _needleAngle = angle;
        }
        else _needleAngle = null;
        // Pivot: accent when a level is chosen, quiet when the model default (no explicit level) applies.
        var pivot = new Ellipse { Width = Pivot, Height = Pivot, Style = OpenCodeThemedXaml.BrushStyle("Ellipse", ("Fill", selectedIndex < 0 ? quiet : accent)) };
        SetLeft(pivot, PivotX - Pivot / 2);
        SetTop(pivot, PivotY - Pivot / 2);
        Children.Add(pivot);
    }

    private void DrawPersistent(bool selected, string accent, string quiet)
    {
        Children.Add(InfinityPath(8, 1.6, quiet, closed: true));
        var sweep = InfinityPath(selected ? 5 : 4, selected ? 2 : 1.6, accent);
        sweep.Opacity = selected ? 1 : 0.55;
        Children.Add(sweep);
        if (!selected) return;
        const double headSize = 3.2, headX = 18, headY = 15;
        var head = new Ellipse { Width = headSize, Height = headSize,
            Style = OpenCodeThemedXaml.BrushStyle("Ellipse", ("Fill", accent)) };
        SetLeft(head, headX - headSize / 2);
        SetTop(head, headY - headSize / 2);
        Children.Add(head);
    }

    private static Path InfinityPath(int segments, double thickness, string brush, bool closed = false)
    {
        var figure = new PathFigure { StartPoint = new Point(12, 10), IsClosed = closed, IsFilled = false };
        void Add(double x1, double y1, double x2, double y2, double x3, double y3)
        {
            if (figure.Segments.Count < segments)
                figure.Segments.Add(new BezierSegment { Point1 = new Point(x1, y1), Point2 = new Point(x2, y2), Point3 = new Point(x3, y3) });
        }
        Add(9.6, 13, 8, 15, 6, 15);
        Add(4, 15, 3, 12.6, 3, 10);
        Add(3, 7.4, 4, 5, 6, 5);
        Add(8, 5, 9.6, 7, 12, 10);
        Add(14.4, 13, 16, 15, 18, 15);
        Add(20, 15, 21, 12.6, 21, 10);
        Add(21, 7.4, 20, 5, 18, 5);
        Add(16, 5, 14.4, 7, 12, 10);
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return new Path { Data = geometry, StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Style = OpenCodeThemedXaml.BrushStyle("Path", ("Stroke", brush)) };
    }

    private static Line Ray(double degrees, double from, double to, double thickness, string brush)
    {
        var angle = degrees * Math.PI / 180;
        return new Line
        {
            X1 = PivotX + from * Math.Cos(angle), Y1 = PivotY + from * Math.Sin(angle),
            X2 = PivotX + to * Math.Cos(angle), Y2 = PivotY + to * Math.Sin(angle),
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Style = OpenCodeThemedXaml.BrushStyle("Line", ("Stroke", brush)),
        };
    }
}
