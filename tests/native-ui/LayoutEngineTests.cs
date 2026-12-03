// SPDX-License-Identifier: GPL-3.0-or-later
// The card layout's seam (Pages/OpenCode/NativeUi/Layout). The layout code reads its gaps, paddings and fixed
// control sizes through INativeUiMetrics. These checks hold the default implementation to the numbers the theme
// uses and to the spacing tokens (the pair table that spaces the blocks of a stack, row by row and in its order),
// and hold the split of the renderer: container cases in one file, everything else in the others.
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
        Check(metrics.RowGap == 8 && metrics.GridGap == 12 && metrics.CarouselGap == 12 && metrics.RowTextMin == 48 && metrics.RowFieldMin == 120,
            "Default gaps: Row 8, Grid 12, Carousel 12; in a Row a text shrinks to 48 and a field to 120 before the Row wraps");

        // ---------------------------------------------------------------- flow spacing: the pair table
        // Between two blocks of a stack whose card gives no gap. First match wins, in this order.
        const NativeUiTier card = NativeUiTier.Card, nested = NativeUiTier.Nested, inForm = NativeUiTier.Form;
        var tiers = Enum.GetValues<NativeUiTier>();
        int Gap(NativeUiElement previous, NativeUiElement next, NativeUiTier tier = card, bool last = false) => metrics.Gap(previous, next, tier, last);
        // The same answer wherever the stack sits and whether or not the second block ends the card.
        bool Always(NativeUiElement previous, NativeUiElement next, int gap) => tiers.All(tier => Gap(previous, next, tier) == gap && Gap(previous, next, tier, true) == gap);
        // The same answer wherever the stack sits, for a second block that does not end the card.
        bool Everywhere(NativeUiElement previous, NativeUiElement next, int gap) => tiers.All(tier => Gap(previous, next, tier) == gap);
        Check(NativeUiTokens.SpaceNone == 0 && NativeUiTokens.SpaceTight == 4 && NativeUiTokens.SpaceInner == 8 && NativeUiTokens.SpaceGroup == 12
            && NativeUiTokens.SpaceField == 16 && NativeUiTokens.SpaceSection == 24,
            "The spacing tokens: 0, 4, 8, 12, 16, 24 (a grid of 4; whole device pixels at 125, 150 and 175 %)");
        var fields = new[] { "Input", "TextArea", "Select", "DatePicker", "Slider", "RadioGroup", "Checkbox" };
        var data = new[] { "Table", "Chart", "Image", "ImageGallery", "Video", "Audio", "YouTube", "Map", "Carousel", "Code" };
        var rest = new[] { "Badge", "Button", "Row", "Grid", "Card", "Col", "Box", "Form", "Markdown", "List", "Quote", "Timer", "SegmentedControl", "Link", "Icon", "Svg", "Popover", "Pressable", "IconButton", "Flashcard", "Math" };
        NativeUiElement title = Node("Title"), text = Node("Text"), caption = Node("Caption"), label = Node("Label"), divider = Node("Divider"), button = Node("Button"), checkbox = Node("Checkbox");
        NativeUiElement Row(params object?[] children) => Node("Row", ("children", children));

        // Row 1: a Title and its subtitle.
        Check(Always(title, caption, 4) && new[] { "xs", "sm" }.All(size => Always(title, Node("Text", ("size", size)), 4))
            && new[] { "muted", "faint" }.All(color => Always(title, Node("Text", ("color", color)), 4)) && Always(title, Node("Text", ("size", "sm"), ("color", "muted")), 4),
            "Title, then its subtitle (a Caption, or a Text in small size or in secondary colour): 4");
        // Row 2: a Title and anything else. Body text under a title is the first block, not a subtitle.
        Check(Always(title, text, 12) && Always(title, Node("Text", ("size", "md")), 12) && Always(title, Node("Text", ("size", "lg")), 12) && Always(title, Node("Text", ("color", "danger")), 12)
            && fields.Concat(data).Concat(rest).Append("Title").Append("Label").All(type => Always(title, Node(type), 12)),
            "Title, then anything else (body text, a field, a table, a Label, another Title): 12, at every level");
        // Row 3: a Label and what it names.
        Check(fields.Concat(data).Concat(rest).Concat(new[] { "Text", "Caption", "Label", "Title" }).All(type => Always(label, Node(type), 8)),
            "Label, then anything (its field, a table, a closing caption, another Label): 8, at every level");
        // Row 4: a Label opens a section.
        Check(fields.Concat(data).Concat(rest).Concat(new[] { "Text", "Caption" }).All(type => Always(Node(type), label, 24)),
            "Anything, then a Label: 24, at every level");
        // Row 5: the closing note of the card.
        Check(tiers.All(tier => fields.Concat(data).Concat(rest).Concat(new[] { "Text", "Caption" }).All(type => Gap(Node(type), caption, tier, true) == 16))
            && Gap(text, caption) == 8 && Gap(text, caption, last: true) == 16 && Gap(button, caption, nested) == 12 && Gap(button, caption, nested, true) == 16,
            "Anything, then the Caption that ends the card: 16, where a Caption in the middle is 8 from text and 12 from a button in a nested Card");
        Check(Gap(text, button, card, true) == 16 && Gap(text, button, nested, true) == 12 && Gap(text, text, card, true) == 8 && Gap(button, Node("Text", ("size", "sm"), ("color", "muted")), nested, true) == 12,
            "Only a Caption is a closing note: another last block, small text included, takes its ordinary distance");
        // Row 6: check boxes are a group.
        Check(Always(checkbox, checkbox, 0), "Checkbox, then Checkbox: 0 (each row is 32 high)");
        // Row 7: running text.
        Check(Everywhere(text, text, 8) && Everywhere(text, caption, 8) && Everywhere(caption, text, 8) && Everywhere(caption, caption, 8) && Always(caption, text, 8) && Always(text, text, 8),
            "Text or Caption, then Text or Caption: 8, at every level");
        // Row 8: fields.
        Check(fields.All(previous => fields.All(next => previous == "Checkbox" && next == "Checkbox" || Always(Node(previous), Node(next), 16))),
            "A field, then a field (Input, TextArea, Select, DatePicker, Slider, RadioGroup, a Checkbox beside another kind): 16, in a nested Card too");
        // Row 9: the fields and the buttons that send them.
        Check(fields.All(field => Always(Node(field), button, 24) && Always(Node(field), Row(button, button), 24) && Always(Node(field), Row(Node("Spacer"), button), 24)
                && Always(Node(field), Row(button, Node("Spacer"), button), 24) && Always(Node(field), Row(new object?[] { button, new object?[] { button, null } }), 24)),
            "A field, then a Button or a Row of Buttons (Spacers between them allowed): 24");
        Check(Gap(Node("Input"), Row(button, text)) == 16 && Gap(Node("Input"), Row(button, text), nested) == 12 && Gap(Node("Input"), Row()) == 16 && Gap(Node("Input"), Row(Node("Spacer"))) == 16
            && Gap(Node("Input"), Row(Node("IconButton"))) == 16 && Gap(Node("Input"), Row(button, "文字")) == 16 && Gap(Node("Input"), Node("Col", ("children", new object?[] { button }))) == 16
            && Gap(text, button) == 16 && Gap(text, Row(button, button)) == 16 && Gap(button, button) == 16 && Gap(button, button, nested) == 12,
            "A Row that holds anything but Buttons and Spacers, an empty Row, and buttons that follow something that is no field take the ordinary distance");
        // Row 10: a data block and its neighbours.
        Check(data.All(type => rest.Concat(fields).Concat(data).Concat(new[] { "Text" }).All(other => Everywhere(Node(type), Node(other), 16) && Everywhere(Node(other), Node(type), 16))),
            "A data block (Table, Chart, Image, ImageGallery, Video, Audio, YouTube, Map, Carousel, Code) and whatever stands before or after it: 16, in a nested Card too");
        // The last two rows: everything else, by where the stack sits.
        Check(rest.All(previous => rest.Concat(new[] { "Text", "Caption" }).All(next => Gap(Node(previous), Node(next)) == 16 && Gap(Node(previous), Node(next), inForm) == 16 && Gap(Node(previous), Node(next), nested) == 12))
            && rest.All(type => Gap(text, Node(type)) == 16 && Gap(text, Node(type), nested) == 12 && Gap(Node(type), Node("Input")) == 16 && Gap(Node(type), Node("Input"), nested) == 12)
            && Gap(Node("Unknown"), Node("AlsoUnknown")) == 16 && Gap(Node("Unknown"), Node("AlsoUnknown"), nested) == 12,
            "Anything else: 16 at the card's own level and in a Form, 12 inside a nested Card, a Box or a cell of a Grid");
        // The order of the table: an earlier row wins.
        Check(Gap(title, caption, last: true) == 4 && Gap(title, label) == 12 && Gap(title, Node("Table")) == 12 && Gap(title, checkbox) == 12
            && Gap(label, Node("Table")) == 8 && Gap(label, label) == 8 && Gap(label, caption, last: true) == 8 && Gap(label, checkbox) == 8
            && Gap(Node("Table"), label) == 24 && Gap(Node("Input"), label) == 24 && Gap(checkbox, label) == 24 && Gap(caption, label, last: true) == 24
            && Gap(checkbox, caption, last: true) == 16 && Gap(caption, caption, last: true) == 16 && Gap(Node("Table"), caption, nested, true) == 16
            && Gap(Node("Input"), Node("Table"), nested) == 16 && Gap(Node("Table"), button, nested) == 16 && Gap(checkbox, button) == 24 && Gap(checkbox, Node("Input")) == 16,
            "First match wins: Title before Label, Label before the section gap, the section gap before the closing note, the closing note before text, fields before data blocks");
        // A Divider is the one thing outside the table: 12 on both sides.
        Check(fields.Concat(data).Concat(rest).Concat(new[] { "Text", "Caption", "Label", "Title", "Divider" }).All(type => Always(divider, Node(type), 12) && Always(Node(type), divider, 12)),
            "A Divider is 12 from both neighbours, whatever they are and wherever the stack sits");
        var catalogTypes = fields.Concat(data).Concat(rest).Concat(new[] { "Text", "Caption", "Label", "Title", "Divider", "Spacer", "MapMarker", "ListItem", "SearchImage", "Celebration" }).Select(type => Node(type)).ToArray();
        var allowed = new[] { 0, 4, 8, 12, 16, 24 };
        Check(catalogTypes.All(previous => catalogTypes.All(next => tiers.All(tier => allowed.Contains(Gap(previous, next, tier)) && allowed.Contains(Gap(previous, next, tier, true)))))
            && catalogTypes.SelectMany(previous => catalogTypes.Select(next => Gap(previous, next))).Distinct().Count() == 6,
            "Every pair of components gets one of the six tokens, and every token is in use");
        var metricsSource = Source("Layout/NativeUiMetrics.cs"); var tableSource = File.ReadAllText(Path.Combine(repo, "src/FluentCode/Services/NativeUi/NativeUiTableLayout.cs"));
        var gapBody = metricsSource[metricsSource.IndexOf("public int Gap(", StringComparison.Ordinal)..metricsSource.IndexOf("private static string Word(", StringComparison.Ordinal)];
        Check(Regex.Matches(gapBody, @"return ").Count == Regex.Matches(gapBody, @"NativeUiTokens\.Space(None|Tight|Inner|Group|Field|Section)\b").Count - 2 && !Regex.IsMatch(gapBody, @"\d"),
            "The pair table names its distances by token: no number of its own");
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
            && containers.Contains("pairGap: HasGap(node) ? null : PairGap(node, _tier, closesCard: depth == 0)", StringComparison.Ordinal)
            && containers.Contains("pairGap: PairGap(node, NativeUiTier.Form)", StringComparison.Ordinal)
            && containers.Contains("metrics.Gap(models[previous], models[next], tier, closesCard && next == models.Count - 1)", StringComparison.Ordinal),
            "A Card or Col without its own gap, and every Form, asks the look for the gap between each two neighbours; the card's frame and a Col that is the card's root say which block ends the card");
        // A gap the card gives wins: the stack then has that one distance and no pair table.
        Check(containers.Contains("private static bool HasGap(NativeUiElement node) => P(node, \"gap\") is int or double and not double.NaN;", StringComparison.Ordinal)
            && flex.Contains("RowGap = ColumnGap = pairGap is null ? gap : 0; _pairGap = pairGap; Space(); Pictures(null);", StringComparison.Ordinal)
            && flex.Contains("var top = _pairGap is null || previous < 0 || !shown ? 0 : _pairGap(previous, index);", StringComparison.Ordinal)
            && NativeUiCatalog.Default.Components["Form"].All(prop => prop.Name != "gap"),
            "A gap the card gives is the stack's one distance (units of 4) and the pair table is not asked; a Form has no gap to give");
        // No flat distance between blocks is left: every vertical stack of the containers asks the pair table,
        // but the Box, whose own default (12, both directions) is not this table's.
        var stacks = Regex.Matches(containers, @"\.Column\([^\n;]*;").Select(match => match.Value).ToArray();
        Check(stacks.Length == 4 && stacks.Count(call => call.Contains("pairGap: ", StringComparison.Ordinal)) == 3
            && stacks.Single(call => !call.Contains("pairGap: ", StringComparison.Ordinal)) == ".Column(NativeUiTheme.Gap(P(node, \"gap\")), S(node, \"align\"), S(node, \"justify\"));"
            && !Regex.IsMatch(containers, @"\.Column\(\s*\d+[^0-9,]") && Regex.Matches(containers, @"form\.Column\(0, """", pairGap: ").Count == 1
            && !containers.Contains("StackPanel { Spacing", StringComparison.Ordinal) && !Regex.IsMatch(metricsSource, @"Gap\([^)]*\) => \d"),
            "Card, Col and Form have no flat gap between blocks: three stacks ask the pair table, the fourth is the Box's own column");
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
