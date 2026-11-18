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
            && theme.Contains("panel.ColumnSpacing = panel.RowSpacing = Gap(Prop(node, \"gap\"), 2);", StringComparison.Ordinal),
            "The theme's own defaults are still 3 units for a stack or grid and 2 units for a Row");
        var pairs = new[] { Node("Title"), Node("Text"), Node("Label"), Node("Input"), Node("Button"), Node("Table"), Node("Caption") };
        Check(pairs.All(previous => pairs.All(next => Enum.GetValues<NativeUiTier>().All(tier =>
                metrics.Gap(previous, next, tier, false) == 12 && metrics.Gap(previous, next, tier, true) == 12))),
            "Default gap between two blocks of a stack: 12 for every pair, at every level, as the flat spacing of 1.2611.26");
        Check(metrics.RowGap == 8 && metrics.GridGap == 12 && metrics.FormGap == 12 && metrics.CarouselGap == 12,
            "Default gaps: Row 8, Grid 12, Form 12, Carousel 12");
        Check(theme.Contains("private static void Frame(Border border, double padding = 16)", StringComparison.Ordinal)
            && theme.Contains("border.Padding = new Thickness(Gap(Prop(node, \"padding\")));", StringComparison.Ordinal)
            && metrics.CardPadding == 16 && metrics.NestedPadding == 12,
            "Default paddings: the card's frame 16, a Card inside it 12, as the theme draws them");
        Check(theme.Contains("\"sm\" => (32d,", StringComparison.Ordinal) && theme.Contains("\"lg\" => (48d,", StringComparison.Ordinal) && theme.Contains("_ => (40d,", StringComparison.Ordinal)
            && metrics.Leaf(Node("Button", ("size", "sm"))).Height == 32 && metrics.Leaf(Node("Button")).Height == 40 && metrics.Leaf(Node("Button", ("size", "lg"))).Height == 48
            && metrics.Leaf(Node("Button")) is { Min: 0, Pref: 0, Max: 0 },
            "Default Button: 32, 40 or 48 high as the theme sets it, width from its label");
        Check(metrics.Leaf(Node("IconButton", ("size", "sm"))) == new NativeUiLeafSize(32, 32, 32, 32) && metrics.Leaf(Node("IconButton")) == new NativeUiLeafSize(40, 40, 40, 40),
            "Default IconButton: a square of the button height");
        Check(new[] { "Text", "Input", "Select", "Table", "Chart", "Image", "Checkbox", "Svg" }.All(type => metrics.Leaf(Node(type)) == NativeUiLeafSize.Measured),
            "Every other leaf is measured: the default fixes no size the control did not have");
        Check(containers.Contains("new StackPanel { Spacing = NativeUiMetrics.Current.FormGap }", StringComparison.Ordinal),
            "The Form reads its gap through the seam");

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
