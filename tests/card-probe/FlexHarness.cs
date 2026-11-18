// SPDX-License-Identifier: GPL-3.0-or-later
// --flex-harness: no card. What a flex panel does in the situations a card cannot show by its boxes alone. Three
// panels side by side: the FlexPanel of Uno.Toolkit.WinUI (through the product's NativeUiFlex when the build has
// it, else the package's own class), DevWinUI's FlexPanel, and a stock StackPanel as the yardstick. This is the
// record of why the Uno panel lays out the cards (measured 2026-11-18: DevWinUI's measures a child once, at the
// whole row, and then gives it less) and the check to run again when the package is upgraded.
//   DEPTH    panels nested 1 to 7 deep, two counting leaves at every level: how often is a leaf at each level measured
//            in the first layout, and again after the innermost leaf alone asks for a new measure
//   SQUEEZE  a column with a wrapping text and a line below it, measured at one width and arranged at another
//            (narrower: 400 then 250; one device pixel wider, which the pixel sweep says is ordinary): the text's
//            height and the place of the line below, against the same column measured and arranged at the final width
//   ROW      a long wrapping text beside a button in a row narrower than both: see Rows
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace CardProbe;

internal static partial class FlexHarness
{
    private static readonly Type? FlexType = ProbeApp.Product.GetType("FluentCode.Pages.OpenCode.NativeUiFlex") ?? Package();
    private static Type? Package()
    {
        var file = System.IO.Path.Combine(AppContext.BaseDirectory, "Uno.Toolkit.WinUI.dll");
        return File.Exists(file) ? System.Reflection.Assembly.LoadFrom(file).GetType("Uno.Toolkit.UI.FlexPanel") : null;
    }
    private static Type FlexBase { get { var type = FlexType!; while (type.FullName != "Uno.Toolkit.UI.FlexPanel" && type.BaseType is { } parent) type = parent; return type; } }
    private static System.Reflection.FieldInfo? Counter => FlexType?.GetField("Count", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    /// <summary>Behaves like 300 DIP of wrapping text, 20 DIP a line, and counts.</summary>
    private sealed partial class Leaf : Panel
    {
        internal int Measures; internal readonly List<double> Offers = [];
        protected override Size MeasureOverride(Size availableSize)
        {
            Measures++; Offers.Add(Math.Round(availableSize.Width, 1));
            var width = double.IsInfinity(availableSize.Width) ? 300 : Math.Min(300, availableSize.Width);
            return new Size(width, 20 * Math.Ceiling(300 / Math.Max(1, width)));
        }
        protected override Size ArrangeOverride(Size finalSize) => finalSize;
    }

    /// <summary>Measures its child at one width and arranges it at another.</summary>
    private sealed partial class Squeeze : Panel
    {
        internal double MeasureAt, ArrangeAt;
        protected override Size MeasureOverride(Size availableSize) { Children[0].Measure(new Size(MeasureAt, double.PositiveInfinity)); return new Size(ArrangeAt, Children[0].DesiredSize.Height); }
        protected override Size ArrangeOverride(Size finalSize) { Children[0].Arrange(new Rect(0, 0, ArrangeAt, finalSize.Height)); return finalSize; }
    }

    // DevWinUI's FlexPanel, a library the product already ships: found in the product's folder, used by reflection.
    private static readonly Type? DevType = new[] { "DevWinUI.dll", "DevWinUI.Base.dll" }.Select(file => System.IO.Path.Combine(AppContext.BaseDirectory, file)).Where(File.Exists)
        .Select(file => System.Reflection.Assembly.LoadFrom(file).GetType("DevWinUI.FlexPanel")).FirstOrDefault(type => type is not null);
    private static Panel Dev(bool row)
    {
        var panel = (Panel)Activator.CreateInstance(DevType!)!;
        var direction = DevType!.GetProperty("FlexDirection")!;
        direction.SetValue(panel, Enum.Parse(direction.PropertyType, row ? "Row" : "Column"));
        return panel;
    }
    private static void Rigid(string kind, UIElement child)
    {
        if (kind == "DevWinUI") DevType!.GetMethod("SetFlexShrink")!.Invoke(null, [child, 0d]);
        else if (kind == "Uno") FlexBase.GetMethod("SetShrink")!.Invoke(null, [child, 0d]);
    }
    private static Panel Make(string kind, bool row) => kind == "DevWinUI" ? Dev(row) : Container(kind == "Uno", row);

    /// <summary>
    /// ROW: a long wrapping text and a button in a row 250 wide (their natural widths are far more). What the text
    /// asked for, what it got, what it needs at the width it got, and whether the button is still inside. Then the
    /// same with a counting leaf in the text's place: how often and at which widths it was measured.
    /// </summary>
    private static void Rows(Panel root, Canvas canvas, Action<string> log, string words)
    {
        foreach (var kind in new[] { "Uno", "DevWinUI", "StackPanel" })
        {
            if (kind == "DevWinUI" && DevType is null) { log("ROW DevWinUI: no DevWinUI.FlexPanel in the product's folder"); continue; }
            var row = Make(kind, true);
            var text = new TextBlock { Text = words, TextWrapping = TextWrapping.Wrap }; var button = new Button { Content = "Do it" };
            row.Children.Add(text); row.Children.Add(button); Rigid(kind, button);
            var host = new Border { Width = 250, Child = row };
            canvas.Children.Add(host); root.UpdateLayout();
            var asked = text.DesiredSize; var edge = button.TransformToVisual(row).TransformPoint(new Point(button.ActualWidth, 0)).X;
            var probe = new TextBlock { Text = words, TextWrapping = TextWrapping.Wrap }; probe.Measure(new Size(Math.Max(1, text.ActualWidth), double.PositiveInfinity));
            var slot = Microsoft.UI.Xaml.Controls.Primitives.LayoutInformation.GetLayoutSlot(text);
            log(string.Create(CultureInfo.InvariantCulture, $"ROW {kind} text+button in 250: text asked {asked.Width:0.#}x{asked.Height:0.#}, slot {slot.Width:0.#}x{slot.Height:0.#}, actual {text.ActualWidth:0.#}x{text.ActualHeight:0.#}, needs {probe.DesiredSize.Height:0.#} high at that width; button {button.ActualWidth:0.#} wide, right edge at {edge:0.#}; row {row.ActualWidth:0.#}x{row.ActualHeight:0.#} | {(edge > 251 ? "BUTTON OUTSIDE THE ROW" : "button inside")} | {(probe.DesiredSize.Height > slot.Height + 1 ? "TEXT CUT (needs more height than its slot)" : text.ActualWidth > slot.Width + 1 ? "TEXT CUT (wider than its slot)" : "text whole")}"));
            canvas.Children.Remove(host); root.UpdateLayout();
            row = Make(kind, true); var leaf = new Leaf(); var rigid = new Leaf();
            row.Children.Add(leaf); row.Children.Add(new Border { Width = 60, Height = 30 }); Rigid(kind, row.Children[1]);
            host = new Border { Width = 250, Child = row }; canvas.Children.Add(host); root.UpdateLayout();
            log(string.Create(CultureInfo.InvariantCulture, $"ROW {kind} counting leaf (300 wide, 20 a line) + 60 fixed in 250: leaf measured {leaf.Measures} times at widths [{string.Join(' ', leaf.Offers)}], arranged {leaf.ActualWidth:0.#}x{leaf.ActualHeight:0.#}, needs {20 * Math.Ceiling(300 / Math.Max(1, leaf.ActualWidth)):0.#} high there; row height {row.ActualHeight:0.#}"));
            canvas.Children.Remove(host); root.UpdateLayout();
        }
    }

    private static Panel Container(bool flex, bool row)
    {
        if (!flex) return new StackPanel { Orientation = row ? Orientation.Horizontal : Orientation.Vertical };
        var panel = (Panel)Activator.CreateInstance(FlexType!, true)!;
        var direction = FlexType!.GetProperty("Direction")!;
        direction.SetValue(panel, Enum.Parse(direction.PropertyType, row ? "Row" : "Column"));
        return panel;
    }
    private static int Count(Panel panel) => Counter is { } field && FlexType!.IsInstanceOfType(panel) ? (int)field.GetValue(panel)! : -1;
    private static void Zero(Panel panel) { if (Counter is { } field && FlexType!.IsInstanceOfType(panel)) field.SetValue(panel, 0); }

    internal static void Run(Panel root, Action<string> log)
    {
        if (FlexType is null) { log("HARNESS this product build has no Uno.Toolkit FlexPanel"); return; }
        var canvas = new Canvas(); root.Children.Add(canvas);
        foreach (var (kind, flex, alternate) in new[] { ("flex, columns only", true, false), ("flex, column/row alternating", true, true), ("StackPanel, columns only", false, false) })
            for (var depth = 1; depth <= 7; depth++)
            {
                var panels = new List<Panel>(); var leaves = new List<Leaf>();
                for (var level = 0; level < depth; level++) panels.Add(Container(flex, alternate && level % 2 == 1));
                for (var level = 0; level < depth; level++)
                {
                    var leaf = new Leaf(); leaves.Add(leaf); panels[level].Children.Add(leaf);
                    if (level + 1 < depth) panels[level].Children.Add(panels[level + 1]);
                    panels[level].Children.Add(new Leaf());
                }
                var host = new Border { Width = 600, Child = panels[0] };
                canvas.Children.Add(host); root.UpdateLayout();
                var first = string.Join(',', leaves.Select(leaf => leaf.Measures)); var firstPanels = string.Join(',', panels.Select(Count));
                var offers = string.Join(' ', leaves[^1].Offers);
                foreach (var leaf in leaves) leaf.Measures = 0; foreach (var panel in panels) Zero(panel);
                leaves[^1].InvalidateMeasure(); root.UpdateLayout();
                log($"DEPTH {kind} depth={depth} | first layout: leaf measures per level (outer to inner)=[{first}] panel measures=[{firstPanels}] innermost leaf was offered [{offers}] | after the innermost leaf invalidates: leaf measures=[{string.Join(',', leaves.Select(leaf => leaf.Measures))}] panel measures=[{string.Join(',', panels.Select(Count))}]");
                canvas.Children.Remove(host); root.UpdateLayout();
            }
        var scale = root.XamlRoot.RasterizationScale;
        const string words = "A wrapping paragraph that is long enough to take several lines at any of the widths used here, so that its height tells at which width it was last measured by the panel that holds it.";
        foreach (var (name, measureAt, arrangeAt) in new[] { ("narrower", 400d, 250d), ("one device pixel wider", (375 - 1) / scale, 375 / scale), ("three device pixels wider", (375 - 3) / scale, 375 / scale), ("wider", 250d, 400d) })
            foreach (var kind in new[] { "Uno", "DevWinUI", "StackPanel" })
            {
                if (kind == "DevWinUI" && DevType is null) continue;
                var flex = kind == "Uno";
                (double Text, double Below, double Height) Lay(double measure, double arrange)
                {
                    var column = Make(kind, false);
                    var text = new TextBlock { Text = words, TextWrapping = TextWrapping.Wrap }; var below = new TextBlock { Text = "below" };
                    column.Children.Add(text); column.Children.Add(below);
                    var squeeze = new Squeeze { MeasureAt = measure, ArrangeAt = arrange }; squeeze.Children.Add(column);
                    canvas.Children.Add(squeeze); root.UpdateLayout();
                    var result = (text.ActualHeight, below.TransformToVisual(column).TransformPoint(new Point(0, 0)).Y, column.ActualHeight);
                    canvas.Children.Remove(squeeze); root.UpdateLayout();
                    return result;
                }
                var got = Lay(measureAt, arrangeAt); var truth = Lay(arrangeAt, arrangeAt);
                string Show((double Text, double Below, double Height) value) => string.Create(CultureInfo.InvariantCulture, $"text height {value.Text:0.#}, line below at y {value.Below:0.#}, column height {value.Height:0.#}");
                log(string.Create(CultureInfo.InvariantCulture, $"SQUEEZE {(flex ? "flex" : kind)} {name}: measured at {measureAt:0.##}, arranged at {arrangeAt:0.##}: {Show(got)} | measured and arranged at {arrangeAt:0.##}: {Show(truth)} | {(Math.Abs(got.Below - got.Text) > 1 ? "LINE BELOW NOT UNDER THE TEXT (" + (got.Below < got.Text ? "overlaps it" : "gap") + ")" : "line below sits under the text")}"));
            }
        Rows(root, canvas, log, words);
        root.Children.Remove(canvas);
    }
}
