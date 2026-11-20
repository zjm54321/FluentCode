// SPDX-License-Identifier: GPL-3.0-or-later
// The card layout's seam (Pages/OpenCode/NativeUi/Layout). The layout code reads its gaps, paddings and fixed
// control sizes through INativeUiMetrics; the default implementation holds the numbers cards have had so far, so
// that a change of the layout code changes the arrangement only. These checks hold the default to the numbers the
// theme still uses, and hold the split of the renderer: container cases in one file, everything else in the others.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.NativeUi;

internal static class LayoutEngineTests
{
    internal static void Run(string repo, Action<bool, string> require)
    {
        var checks = 0;
        void Check(bool condition, string message) { checks++; require(condition, message); }
        var folder = Path.Combine(repo, "src/FluentCode/Pages/OpenCode/NativeUi");
        string Source(string name) => File.ReadAllText(Path.Combine(folder, name));
        static NativeUiElement Node(string type, params (string Key, object? Value)[] props)
            => new(type, props.ToDictionary(prop => prop.Key, prop => prop.Value));

        // ---------------------------------------------------------------- the default numbers are today's
        var metrics = NativeUiMetrics.Current;
        Check(metrics is NativeUiDefaultMetrics, "Until the look supplies its own, the layout reads the default metrics");
        var theme = Source("NativeUiTheme.cs"); var containers = Source("NativeUiRenderer.Containers.cs");
        // The theme turns a gap in units of 4 into DIP and uses 3 units when the card gives none; a Row uses 2.
        Check(theme.Contains("internal static double Gap(object? value, double fallback = 3) => 4 * Math.Clamp(", StringComparison.Ordinal)
            && containers.Contains("HasGap(node) ? NativeUiTheme.Gap(P(node, \"gap\")) : metrics.RowGap", StringComparison.Ordinal),
            "A gap the card gives is in units of 4; a Row without one asks the look");
        var pairs = new[] { Node("Title"), Node("Text"), Node("Label"), Node("Input"), Node("Button"), Node("Table"), Node("Caption") };
        Check(pairs.All(previous => pairs.All(next => Enum.GetValues<NativeUiTier>().All(tier =>
                metrics.Gap(previous, next, tier, false) == 12 && metrics.Gap(previous, next, tier, true) == 12))),
            "Default gap between two blocks of a stack: 12 for every pair, at every level, as the flat spacing of 1.2611.26");
        Check(metrics.RowGap == 8 && metrics.GridGap == 12 && metrics.CarouselGap == 12 && metrics.RowTextMin == 48 && metrics.RowFieldMin == 120,
            "Default gaps: Row 8, Grid 12, Carousel 12; in a Row a text shrinks to 48 and a field to 120 before the Row wraps");
        Check(theme.Contains("private static void Frame(Border border, double padding = 16)", StringComparison.Ordinal)
            && theme.Contains("border.Padding = new Thickness(Gap(Prop(node, \"padding\")));", StringComparison.Ordinal)
            && metrics.CardPadding == 16 && metrics.NestedPadding == 12,
            "Default paddings: the card's frame 16, a Card inside it 12, as the theme draws them");
        // A button's sizes are the theme's (NativeUiTokens): the layout keeps no table of its own.
        Check(metrics.Leaf(Node("Button", ("size", "sm"))).Height == 24 && metrics.Leaf(Node("Button")).Height == 32 && metrics.Leaf(Node("Button", ("size", "lg"))).Height == 40
            && metrics.Leaf(Node("Button", ("size", "md"))).Height == 32 && metrics.Leaf(Node("Button")) is { Min: 0, Pref: 0, Max: 0 },
            "Default Button: 24, 32 or 40 high, the heights the theme draws, width from its label");
        Check(new[] { "sm", "", "md", "lg" }.All(size => metrics.Leaf(Node("Button", ("size", size))).Height == NativeUiTokens.ButtonOf(size).Height
                && metrics.Leaf(Node("IconButton", ("size", size))).Height == NativeUiTokens.ButtonOf(size).Height),
            "The height the layout gives a button is the token the theme sets as its minimum height, for every size");
        var keypad = Node("Grid", ("children", new object?[] { Node("Button", ("label", "7")), Node("Button", ("label", "8")) }));
        var words = Node("Grid", ("children", new object?[] { Node("Button", ("label", "7")), Node("Button", ("label", "清空存储")) }));
        Check(metrics.Leaf(Node("Button", ("label", "7")), keypad).Height == 40 && metrics.Leaf(Node("Button", ("label", "7")), words).Height == 32
            && metrics.Leaf(Node("Button", ("label", "7")), Node("Row")).Height == 32 && metrics.Leaf(Node("IconButton"), keypad).Height == 32,
            "A key of a keypad is 40 high, as the theme draws it; the same button anywhere else is a control of 32");
        Check(metrics.Leaf(Node("IconButton", ("size", "sm"))) == new NativeUiLeafSize(24, 24, 24, 24) && metrics.Leaf(Node("IconButton")) == new NativeUiLeafSize(32, 32, 32, 32)
            && metrics.Leaf(Node("IconButton", ("size", "lg"))) == new NativeUiLeafSize(40, 40, 40, 40),
            "Default IconButton: a square of the button height");
        var metricsSource = Source("Layout/NativeUiMetrics.cs"); var tableSource = File.ReadAllText(Path.Combine(repo, "src/FluentCode/Services/NativeUi/NativeUiTableLayout.cs"));
        Check(metricsSource.Contains("NativeUiTokens.ButtonOf(NativeUiValues.Text(node.Props.GetValueOrDefault(\"size\")), key).Height", StringComparison.Ordinal)
            && !Regex.IsMatch(metricsSource, "\"(sm|lg)\" => \\d") && tableSource.Contains("var size = Tokens.ButtonOf(Prop(\"size\"), key);", StringComparison.Ordinal)
            && tableSource.Contains("case \"IconButton\": case \"Button\": return (Button(element), false);", StringComparison.Ordinal)
            && Source("Layout/NativeUiCardWidth.cs").Contains("NativeUiTokens.TextButtonPadding.Left + NativeUiTokens.TextButtonPadding.Right + 2 * NativeUiTokens.ButtonStroke", StringComparison.Ordinal),
            "The metrics, the table plan and the card's width read a button's sizes from the tokens: one table");
        Check(new[] { "Text", "Input", "Select", "Table", "Chart", "Image", "Checkbox", "Svg" }.All(type => metrics.Leaf(Node(type)) == NativeUiLeafSize.Measured),
            "Every other leaf is measured: the default fixes no size the control did not have");
        // ---------------------------------------------------------------- one panel for the stacks, the Row and the Box
        var flex = Source("Layout/NativeUiFlex.cs");
        Check(Regex.Matches(containers, "new NativeUiFlex\\(\\)").Count == 5 && !containers.Contains("SizeChanged += (_, _) => { if (!rowVisual", StringComparison.Ordinal)
            && !File.Exists(Path.Combine(folder, "NativeUiFlexPanel.cs")) && !theme.Contains("internal static void Row(", StringComparison.Ordinal) && !theme.Contains("internal static void Column(", StringComparison.Ordinal),
            "Card, Col, Row, Box and Form are laid out by NativeUiFlex; the Row's size handler, the theme's Row and Column and the Box-only panel are gone");
        Check(containers.Contains("pairGap: HasGap(node) ? null : PairGap(node, tier, closesCard: framed)", StringComparison.Ordinal)
            && containers.Contains("pairGap: HasGap(node) ? null : PairGap(node, _tier)", StringComparison.Ordinal)
            && containers.Contains("pairGap: PairGap(node, NativeUiTier.Form)", StringComparison.Ordinal)
            && containers.Contains("metrics.Gap(models[previous], models[next], tier, closesCard && next == models.Count - 1)", StringComparison.Ordinal),
            "A Card or Col without its own gap, and every Form, asks the look for the gap between each two neighbours");
        Check(flex.Contains("floor = metrics.RowFieldMin;", StringComparison.Ordinal) && flex.Contains("floor = metrics.RowTextMin;", StringComparison.Ordinal)
            && !Regex.IsMatch(flex, @"floor = [1-9]"), "The floors of a Row come from the look; the panel holds none of its own");
        Check(!flex.Contains("SizeChanged", StringComparison.Ordinal) && !flex.Contains("Environment.", StringComparison.Ordinal)
            && flex.Contains("wrap = need > availableSize.Width + 1;", StringComparison.Ordinal) && flex.Contains("element.Margin.Left + element.Margin.Right", StringComparison.Ordinal),
            "The panel decides in its measure pass whether a Row wraps, margins counted; one path, no switch, no size handler");

        // ---------------------------------------------------------------- leaf rules, as upstream's stylesheet
        Check(containers.Contains("models[index].TypeName is \"Button\" or \"IconButton\" or \"Badge\" or \"SegmentedControl\" && !B(models[index], \"block\")", StringComparison.Ordinal)
            && containers.Contains("_ => hugs ? HorizontalAlignment.Left : HorizontalAlignment.Stretch", StringComparison.Ordinal),
            "In a column a Button, Badge or SegmentedControl is as wide as its content and starts at the left unless it is block; everything else fills");
        Check(flex.Contains("else if (child is ButtonBase or ToggleSwitch or Image or IconElement or PersonPicture or ProgressRing) { }", StringComparison.Ordinal)
            && flex.Contains("else if (kind is \"Badge\" or \"Icon\" or \"Button\" or \"IconButton\" or \"Switch\" or \"Avatar\") { }", StringComparison.Ordinal) && !flex.Contains("GetType().Name", StringComparison.Ordinal)
            && flex.Contains("else if (child is TextBox or ComboBox or CalendarDatePicker) { grow = 1; shrink = 1; basis = 0; floor = metrics.RowFieldMin; }", StringComparison.Ordinal)
            && flex.Contains("else if (child is TextBlock or RichTextBlock) { shrink = 1; floor = metrics.RowTextMin; }", StringComparison.Ordinal)
            && flex.Contains("if (Equals(child.Tag, SpacerTag)) { grow = 1; shrink = 1; floor = 0; }", StringComparison.Ordinal),
            "In a Row a button, switch, icon and badge keep their size, a field fills from its floor, text shrinks to its floor, a Spacer takes the rest");
        Check(metrics.RowPictureShare == 0.33 && metrics.RowPictureMin == 120 && metrics.RowPictureMax == 200 && metrics.RowPictureGap == 16
            && flex.Contains("Math.Clamp(Math.Round(availableSize.Width * metrics.RowPictureShare), metrics.RowPictureMin, metrics.RowPictureMax)", StringComparison.Ordinal)
            && flex.Contains("if (_pictures.Count > 0) AlignItems = UnoFlex.FlexAlign.FlexStart;", StringComparison.Ordinal)
            && Source("NativeUiRenderer.Content.cs").Contains("(NativeUiFlex.PictureOfRow(panel) ? 4d / 3 : aspect)", StringComparison.Ordinal),
            "A picture in a Row is a third of the Row wide, between 120 and 200, 4 to 3, top-aligned, 16 from its neighbours; its width is set while the Row measures");

        // ---------------------------------------------------------------- the Grid's columns (upstream's two formulas)
        static bool Tracks(double width, int columns, double min, double gap, int count, double track)
        { var (c, t) = NativeUiStyleMath.GridTracks(width, columns, min, gap); return c == count && Math.Abs(t - track) < 0.001; }
        Check(Tracks(776, 2, 0, 12, 2, 382) && Tracks(776, 3, 0, 12, 3, 250.667) && Tracks(100, 4, 0, 12, 4, 16) && Tracks(20, 4, 0, 12, 4, 0)
            && Tracks(776, 0, 0, 12, 1, 776) && Tracks(776, 40, 0, 0, 12, 64.667),
            "Grid without minChildWidth: exactly the columns the card asks for (1 to 12), equal, however narrow");
        Check(Tracks(776, 2, 260, 24, 2, 376) && Tracks(477.6, 2, 260, 24, 1, 477.6) && Tracks(544, 2, 260, 24, 2, 260) && Tracks(543, 2, 260, 24, 1, 543),
            "Grid with minChildWidth: two columns while two of that width fit, one below");
        Check(Tracks(776, 4, 160, 12, 4, 185) && Tracks(676, 4, 160, 12, 4, 160) && Tracks(675, 4, 160, 12, 3, 217) && Tracks(340, 4, 160, 12, 2, 164) && Tracks(331, 4, 160, 12, 1, 331) && Tracks(344, 4, 160, 12, 2, 166)
            && Tracks(120, 3, 160, 12, 1, 120) && Tracks(2000, 3, 160, 12, 3, 658.667),
            "Grid with minChildWidth: never more columns than asked, never a column wider than the Grid, the rest shared equally");
        Check(Enumerable.Range(1, 2000).All(width => Enumerable.Range(1, 6).All(columns => new[] { 0d, 80, 144, 260 }.All(min =>
            { var (c, t) = NativeUiStyleMath.GridTracks(width, columns, min, 12); return c >= 1 && c <= columns && t >= 0 && c * t + (c - 1) * 12 <= Math.Max(width, 0) + 0.001 + (min > 0 ? 0 : Math.Max(0, (c - 1) * 12 - width)) && (min == 0 || c == 1 || t >= min - 0.001); }))),
            "Grid columns for every width from 1 to 2000: at least one, never past the Grid's width, and with a least width no column below it unless it is the only one");
        // ---------------------------------------------------------------- ours: rows evenly filled, and a floor without minChildWidth
        static int Count(double width, int columns, double min, int items, double floor = 0) => NativeUiStyleMath.GridTracks(width, columns, min, 12, items, floor).Count;
        Check(Count(675, 4, 160, 4) == 2 && Count(675, 4, 160, 5) == 3 && Count(675, 4, 160, 6) == 3 && Count(675, 4, 160, 7) == 3 && Count(675, 4, 160, 8) == 3 && Count(675, 4, 160, 9) == 3
            && Count(800, 5, 160, 5) == 3 && Count(800, 5, 160, 6) == 3 && Count(800, 5, 160, 7) == 4 && Count(800, 5, 160, 8) == 4 && Count(520, 5, 160, 5) == 3 && Count(340, 4, 160, 4) == 2 && Count(340, 6, 160, 3) == 2,
            "A Grid that drops columns fills its rows evenly: 4 cells in room for 3 are 2 + 2, 5 in room for 4 are 3 + 2, 7 in room for 3 stay 3 + 3 + 1");
        Check(Count(776, 4, 160, 4) == 4 && Count(776, 4, 160, 2) == 4 && Count(776, 4, 160, 9) == 4 && Count(675, 4, 160, 3) == 3 && Count(675, 4, 160, 2) == 3 && Count(675, 4, 160, 0) == 3 && Count(331, 4, 160, 4) == 1,
            "A Grid that keeps its columns, or whose cells fit one row, is as upstream; without a number of cells nothing is evened");
        Check(Enumerable.Range(1, 1200).All(width => Enumerable.Range(1, 8).All(columns => Enumerable.Range(1, 20).All(items => new[] { 0d, 96, 160 }.All(min =>
            {
                var plain = NativeUiStyleMath.GridTracks(width, columns, min, 12).Count; var (even, track) = NativeUiStyleMath.GridTracks(width, columns, min, 12, items);
                return even <= plain && even >= 1 && (items + even - 1) / even == (items + plain - 1) / plain && (even == plain || (items + even - 2) / Math.Max(1, even - 1) > (items + even - 1) / even || even == 1)
                    && even * track + (even - 1) * 12 <= width + 0.001 + (min > 0 ? 0 : Math.Max(0, (even - 1) * 12 - width));
            })))),
            "Evening never adds a row or a column, takes the fewest columns for the rows it has, and stays inside the Grid, for every width, column count and number of cells");
        Check(metrics.GridCellMin == 96 && Count(774, 4, 0, 4, 96) == 4 && Count(420, 4, 0, 4, 96) == 4 && Count(419, 4, 0, 4, 96) == 2 && Count(419, 4, 0, 6, 96) == 3 && Count(306, 4, 0, 4, 96) == 2 && Count(203, 2, 0, 2, 96) == 1
            && Count(204, 2, 0, 2, 96) == 2 && Count(50, 3, 0, 3, 96) == 1 && Count(306, 4, 64, 16, 96) == 4 && Count(100, 4, 0, 16) == 4,
            "A Grid without minChildWidth shows fewer columns once its cells would be narrower than 96; a least width of the card's own wins; without a floor it keeps its columns");
        Check(containers.Contains("var keypad = cells.Count > 0 && cells.All(cell => cell.TypeName is \"Button\" or \"IconButton\");", StringComparison.Ordinal)
            && containers.Contains("grid.CellFloor = keypad ? 0 : Math.Min(metrics.GridCellMin, widest); grid.Even = !keypad;", StringComparison.Ordinal)
            && containers.Contains("var widest = Math.Ceiling(NativeUiCardWidth.Part(P(node, \"children\"), metrics));", StringComparison.Ordinal),
            "A keypad (a Grid of buttons only) keeps the card's columns at any width: no floor, no evening; any other Grid's floor is the look's or what its widest cell would like, whichever is less");
        Check(Count(446, 7, 0, 28, 32) == 7 && Count(446, 7, 0, 7, 32) == 7 && Count(306, 7, 0, 28, 32) == 7 && Count(290, 4, 0, 24, 40) == 4 && Count(446, 7, 0, 28, 96) == 4,
            "A Grid of small cells keeps its columns: seven boxes of 32 are a week at 446 and at 306, where a flat floor of 96 would show four");
        var gridPanel = Source("Layout/NativeUiGridPanel.cs");
        Check(containers.Contains("var grid = new NativeUiGridPanel();", StringComparison.Ordinal) && !containers.Contains("grid.SizeChanged", StringComparison.Ordinal) && !containers.Contains("ColumnDefinitions", StringComparison.Ordinal)
            && gridPanel.Contains("NativeUiStyleMath.GridTracks(width, Columns, MinChildWidth, Gap, Even ? Children.Count : 0, CellFloor)", StringComparison.Ordinal)
            && gridPanel.Split("GridTracks(").Length == 2 && gridPanel.Contains("var count = _count; var track = Math.Max(0, (finalSize.Width - (count - 1) * Gap) / count);", StringComparison.Ordinal) && !gridPanel.Contains("SizeChanged", StringComparison.Ordinal)
            && containers.Contains("grid.Gap = HasGap(node) ? NativeUiTheme.Gap(P(node, \"gap\")) : NativeUiMetrics.Current.GridGap;", StringComparison.Ordinal),
            "The Grid is a panel that finds its columns while it measures, once, and arranges in those; its size handler is gone and its default gap comes from the look");

        // ---------------------------------------------------------------- the split of the renderer
        var owned = new[] { "Card", "Col", "Row", "Box", "Grid", "Form", "Spacer", "Carousel" };
        static string[] Cases(string source) => Regex.Matches(source, "case \"([A-Za-z]+)\":").Select(match => match.Groups[1].Value).ToArray();
        Check(Cases(containers).OrderBy(name => name, StringComparer.Ordinal).SequenceEqual(owned.OrderBy(name => name, StringComparer.Ordinal)),
            "NativeUiRenderer.Containers.cs holds exactly the container cases: " + string.Join(", ", owned));
        var others = Directory.GetFiles(folder, "NativeUiRenderer*.cs").Where(file => !file.EndsWith("NativeUiRenderer.Containers.cs", StringComparison.Ordinal)).ToArray();
        var strays = others.SelectMany(file => Cases(File.ReadAllText(file)).Where(name => Array.IndexOf(owned, name) >= 0).Select(name => Path.GetFileName(file) + ":" + name)).ToArray();
        Check(others.Length >= 8 && strays.Length == 0, "No other renderer file holds a container case" + (strays.Length == 0 ? "" : " -- " + string.Join(", ", strays)));
        Check(Source("NativeUiRenderer.cs").Contains("if (CreateContainer(type, key, depth) is { } container) return container;", StringComparison.Ordinal),
            "The renderer asks the container cases first");
        var seam = Source("Layout/NativeUiMetrics.cs");
        Check(!seam.Contains("Microsoft.UI", StringComparison.Ordinal) && !seam.Contains("Windows.", StringComparison.Ordinal), "The seam names no WinUI or Windows type");

        Console.WriteLine($"PASS card layout seam: default metrics equal the theme's numbers, container cases in one file ({checks} checks)");
    }
}
