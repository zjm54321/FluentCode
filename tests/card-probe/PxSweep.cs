// SPDX-License-Identifier: GPL-3.0-or-later
// --px-sweep: does a length of a whole number of device pixels survive XAML's layout at this scale?
//
// No card is drawn. One panel holds, for every px from 1 to 2000 and every way of writing "px device pixels" as a
// length in DIP (see Conversions), five elements, all laid out in ordinary layout passes of the page:
//   fill    a leaf that is offered the length in measure and answers with what it was offered, then is arranged at
//           x = the length with the length as its width
//   want    a leaf that is offered no limit and answers with the length; arranged at what it then desires
//   border  a stock Border around a fill leaf (does a stock element hand the length on unchanged?)
//   deep    six stock Borders, one inside the other, around a fill leaf: how many pixels are lost on the way down
//   nested  a second panel of this kind at x = 1/S * 3 (an origin on the pixel grid that is not a whole DIP) holding a
//           fill leaf: the leaf's place on the page is the sum of two origins
// For each the probe reads what arrived and multiplies it by the scale S again. A value "comes back as another
// pixel" when rounding that product does not give px; it is "short when floored" when cutting it off does not give
// px (a consumer that floors, as a measure constraint turned into whole pixels does); it is "off the grid" when the
// product is further than 0.001 from px. One SWEEP line per conversion, and one HEAD line with the number the
// order asked for (the deep chain is counted on its own, as "pixels lost through six Borders"): of the 2000 lengths written as px / S, how many come back as another pixel at any of the places read.
//
// Measured 2026-11-18 (WindowsAppSDK.WinUI 2.6.5): at 100 % and 200 % nothing moves. At 125 / 150 / 175 %, 798 / 666 /
// 855 of the 2000 offers arrive in the leaf one pixel short: XAML cuts a measure offer down to a whole pixel, and px / S
// as a float often lies just below the pixel. Writing the length a little larger cures the direct offer but not the
// one through a Border, which hands on its own px / S; through six Borders up to 2 pixels (125 %) or 3 (175 %) are
// lost. Arrange sizes, places, ActualWidth and the desired size of a leaf that asks for the length always come back
// as the same pixel. So: the width a leaf is measured at can be a few pixels less than the width it is arranged at,
// under any layout code, and no layout may rely on the two being equal.
using System.Globalization;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace CardProbe;

internal static partial class PxSweep
{
    private const int Count = 2000;

    /// <summary>The ways of writing px device pixels as a length in DIP at scale s.</summary>
    private static readonly (string Name, Func<int, double, double> Dip)[] Conversions =
    [
        ("px/S (double)", (px, s) => px / s),
        ("px/S as float", (px, s) => (float)(px / s)),
        ("px/S, next float up when the float falls short", (px, s) => { var f = (float)(px / s); return f * s < px ? MathF.BitIncrement(f) : f; }),
        ("(px + 0.25)/S", (px, s) => (px + 0.25) / s),
    ];

    /// <summary>A leaf that notes what it is offered and given.</summary>
    private sealed partial class Leaf : Panel
    {
        internal double Want = double.NaN, Offered, Final;
        protected override Size MeasureOverride(Size availableSize)
        {
            Offered = availableSize.Width;
            return new Size(double.IsNaN(Want) ? (double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width) : Want, 4);
        }
        protected override Size ArrangeOverride(Size finalSize) { Final = finalSize.Width; return finalSize; }
    }

    private sealed partial class Sweep : Panel
    {
        internal readonly List<(FrameworkElement Element, double Length, bool Limited, double X)> Items = [];
        internal readonly List<double> Desired = [];
        internal void Add(FrameworkElement element, double length, bool limited, double x) { Items.Add((element, length, limited, x)); Children.Add(element); }
        protected override Size MeasureOverride(Size availableSize)
        {
            Desired.Clear();
            foreach (var (element, length, limited, _) in Items)
            {
                element.Measure(new Size(limited ? length : double.PositiveInfinity, double.PositiveInfinity));
                Desired.Add(element.DesiredSize.Width);
            }
            return new Size(0, 0);
        }
        protected override Size ArrangeOverride(Size finalSize)
        {
            for (var index = 0; index < Items.Count; index++)
            {
                var (element, length, limited, x) = Items[index];
                element.Arrange(new Rect(x, 0, limited ? length : element.DesiredSize.Width, 4));
            }
            return finalSize;
        }
    }

    private sealed class Tally(string name)
    {
        private int _other, _floor, _off; private readonly List<int> _first = [];
        internal bool Any => _other > 0;
        internal void Note(int px, double dip, double scale)
        {
            var back = dip * scale;
            if (Math.Abs(back - px) > 0.001) _off++;
            if ((int)Math.Floor(back) != px) _floor++;
            if ((int)Math.Round(back, MidpointRounding.AwayFromZero) != px) { _other++; if (_first.Count < 6) _first.Add(px); }
        }
        internal bool Other(int px, double dip, double scale) => (int)Math.Round(dip * scale, MidpointRounding.AwayFromZero) != px;
        public override string ToString() => $"{name}: another-pixel={_other} short-when-floored={_floor} off-grid={_off}" + (_first.Count > 0 ? " first=" + string.Join(',', _first) : "");
    }

    internal static void Run(Panel root, Action<string> log)
    {
        var scale = root.XamlRoot.RasterizationScale;
        var canvas = new Canvas();
        root.Children.Add(canvas);
        foreach (var (name, dip) in Conversions)
        {
            var sweep = new Sweep();
            var leaves = new List<(int Px, Leaf Fill, Leaf Want, Leaf Bordered, Leaf Nested, Leaf Deep)>();
            var origin = 3 / scale;
            for (var px = 1; px <= Count; px++)
            {
                var length = dip(px, scale);
                Leaf fill = new(), want = new() { Want = length }, bordered = new(), nested = new(), deep = new();
                FrameworkElement chain = deep;
                for (var level = 0; level < 6; level++) chain = new Border { Child = chain };
                var border = new Border { Child = bordered };
                var inner = new Sweep();
                inner.Add(nested, length, true, length);
                sweep.Add(fill, length, true, length);
                sweep.Add(want, length, false, 0);
                sweep.Add(border, length, true, 0);
                sweep.Add(inner, length, true, origin);
                sweep.Add(chain, length, true, 0);
                leaves.Add((px, fill, want, bordered, nested, deep));
            }
            canvas.Children.Add(sweep);
            root.UpdateLayout();
            Tally offered = new("measure offer"), desired = new("desired size"), final = new("arrange size"), actual = new("ActualWidth"), place = new("place x"),
                wanted = new("desired size of a leaf that wants the length"), wantedFinal = new("its arrange size"),
                viaBorder = new("offer through a Border"), viaBorderFinal = new("arrange size through a Border"), nestedPlace = new("place x inside a panel at 3 px");
            var any = 0; var lost = new int[8]; var kept = 0;
            for (var index = 0; index < leaves.Count; index++)
            {
                var (px, fill, want, bordered, nested, deep) = leaves[index];
                lost[Math.Clamp(px - (int)Math.Round(deep.Offered * scale, MidpointRounding.AwayFromZero), 0, 7)]++;
                if ((int)Math.Round(deep.Final * scale, MidpointRounding.AwayFromZero) == px) kept++;
                var x = fill.TransformToVisual(root).TransformPoint(new Point(0, 0)).X - sweep.TransformToVisual(root).TransformPoint(new Point(0, 0)).X;
                var nestedX = nested.TransformToVisual(root).TransformPoint(new Point(0, 0)).X - sweep.TransformToVisual(root).TransformPoint(new Point(0, 0)).X;
                offered.Note(px, fill.Offered, scale); desired.Note(px, sweep.Desired[index * 5], scale); final.Note(px, fill.Final, scale);
                actual.Note(px, fill.ActualWidth, scale); place.Note(px, x, scale);
                wanted.Note(px, sweep.Desired[index * 5 + 1], scale); wantedFinal.Note(px, want.Final, scale);
                viaBorder.Note(px, bordered.Offered, scale); viaBorderFinal.Note(px, bordered.Final, scale);
                nestedPlace.Note(px + 3, nestedX, scale);
                if (offered.Other(px, fill.Offered, scale) || desired.Other(px, sweep.Desired[index * 5], scale) || final.Other(px, fill.Final, scale)
                    || actual.Other(px, fill.ActualWidth, scale) || place.Other(px, x, scale) || wanted.Other(px, sweep.Desired[index * 5 + 1], scale)
                    || wantedFinal.Other(px, want.Final, scale) || viaBorder.Other(px, bordered.Offered, scale) || viaBorderFinal.Other(px, bordered.Final, scale)
                    || nestedPlace.Other(px + 3, nestedX, scale)) any++;
            }
            var line = new StringBuilder($"SWEEP scale={scale.ToString(CultureInfo.InvariantCulture)} lengths={Count} written-as=\"{name}\"");
            foreach (var tally in new[] { offered, desired, final, actual, place, wanted, wantedFinal, viaBorder, viaBorderFinal, nestedPlace }) line.Append(" | ").Append(tally);
            line.Append($" | pixels lost by the offer through six Borders (0,1,2,…): {string.Join(',', lost)}; arrange size through six Borders the same pixel: {kept}");
            log(line.ToString());
            log($"HEAD scale={scale.ToString(CultureInfo.InvariantCulture)} written-as=\"{name}\" lengths-that-come-back-as-another-pixel-anywhere={any} of {Count}");
            canvas.Children.Remove(sweep);
            root.UpdateLayout();
        }
        root.Children.Remove(canvas);
    }
}
