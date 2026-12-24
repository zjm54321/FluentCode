// SPDX-License-Identifier: GPL-3.0-or-later
// The card's own width (Pages/OpenCode/NativeUi/Layout/NativeUiCardWidth.cs). A card is 480, 640 or 808 wide and
// never wider than the transcript column; which of the three is a function of the card's model alone, so it runs
// here without WinUI. These checks hold the three numbers, the width each kind of part would like, the rule that a
// card never narrows within its life, and the way the result reaches the layout (a panel, no size handler). The
// last block prints, for every card among the fixtures, its class, the width it would like, what each of its tables
// is planned from and what each of its Grids takes as its widest cell, so a change of an estimate shows in the
// runner's log as the cards it reaches.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.NativeUi;
using Table = FluentCode.Services.NativeUi.NativeUiTableLayout;
using Width = FluentCode.Pages.OpenCode.NativeUiCardWidth;

internal static class CardWidthTests
{
    internal static void Run(string repo, Action<bool, string> require)
    {
        var checks = 0;
        void Check(bool condition, string message) { checks++; require(condition, message); }
        var metrics = NativeUiMetrics.Current;
        static NativeUiElement Node(string type, params (string Key, object? Value)[] props)
            => new(type, props.ToDictionary(prop => prop.Key, prop => prop.Value));
        static object?[] Of(params object?[] items) => items;
        static NativeUiElement Text(string text) => Node("Text", ("text", text));
        static NativeUiElement Fixed(double width) => Node("Box", ("width", width));
        static NativeUiElement Card(params object?[] children) => Node("Card", ("children", children));
        static NativeUiElement Row(params object?[] children) => Node("Row", ("children", children));
        static NativeUiElement Col(params object?[] children) => Node("Col", ("children", children));
        int Class(NativeUiElement root) => Width.Class(root, metrics);
        double Part(object? part) => Width.Part(part, metrics);
        double Preferred(NativeUiElement root) => Width.Preferred(root, metrics);
        static bool Near(double actual, double expected) => Math.Abs(actual - expected) < 0.001;
        static string Chinese(int count) => new('字', count);

        // ---------------------------------------------------------------- the three numbers
        Check(metrics is { CardCompact: 480, CardMedium: 640, CardWide: 808 }, "A card is 480, 640 or 808 wide; the three numbers are the look's");
        Check(Width.Class(0, metrics) == 480 && Width.Class(480, metrics) == 480 && Width.Class(480.01, metrics) == 640 && Width.Class(640, metrics) == 640
            && Width.Class(640.01, metrics) == 808 && Width.Class(5000, metrics) == 808,
            "The class is the narrowest of the three that holds what the content would like; the widest when none does");
        Check(Width.Inside(480, metrics) == 446 && Width.Inside(640, metrics) == 606 && Width.Inside(808, metrics) == 774,
            "Inside its frame (16 padding and a hairline each side) a card has 446, 606 or 774");

        // ---------------------------------------------------------------- the frame
        var plain = Text("好的");
        Check(Width.Frames(plain).Count == 0 && Near(Preferred(plain), Part(plain) + 34), "A root that is no Card is framed by the renderer: 34 around its content");
        var single = Card(Fixed(100));
        Check(Width.Frames(single).Count == 1 && ReferenceEquals(Width.Frames(single)[0], single) && Near(Preferred(single), 134),
            "A root Card is the frame itself: its 16 padding and hairline are counted once");
        Check(Near(Preferred(Node("Card", ("children", Of(Fixed(100))), ("padding", 6d))), 150), "A frame Card with a padding of its own counts that padding");
        var pair = Col(Card(Fixed(100)), Card(Fixed(300)));
        Check(Width.Frames(pair).Count == 2 && Near(Preferred(pair), 334), "Cards one under the other are each a frame; the widest decides");
        var mixed = Col(Card(Fixed(100)), Text("好的"));
        Check(Width.Frames(mixed).Count == 0 && Near(Preferred(mixed), 100 + 26 + 34), "A Card beside other content is a Card inside the frame: 12 padding and a hairline, inside the frame's 34");
        Check(Near(Part(Card(Fixed(100))), 126) && Near(Part(Node("Card", ("children", Of(Fixed(100))), ("variant", "soft"))), 126), "Both outline and soft nested Cards keep a 1px hairline border");
        Check(Class(Card()) == 480 && Class(Node("Card")) == 480 && Class(Node("Divider")) == 480 && Class(Node("NotInTheCatalog", ("children", Of(Fixed(900))))) == 480,
            "An empty card, and a part with no wish of its own, is compact");

        // ---------------------------------------------------------------- text
        Check(Near(Part(Text(Chinese(10))), 140) && Class(Card(Text(Chinese(31)))) == 480 && Class(Card(Text(Chinese(32)))) == 640,
            "Text would like one line: up to 31 Chinese characters of body text fit a compact card, 32 take a medium one");
        Check(Near(Part(Text(Chinese(500))), 606) && Class(Card(Text(Chinese(500)))) == 640 && Class(Card(Node("Title", ("text", Chinese(500)), ("size", "3xl")))) == 640
            && Class(Card(Node("Markdown", ("text", Chinese(500))))) == 640 && Class(Card(Node("Code", ("code", new string('x', 500))))) == 640,
            "Text never asks for more than a medium card holds (43 Chinese characters a line), however long it is");
        Check(Near(Part(Node("Markdown", ("text", Chinese(5) + "\n" + Chinese(12) + "\n" + Chinese(3)))), 168), "Text of several lines asks for its longest line");
        Check(Class(Card(Node("List", ("items", Of(Chinese(10), Node("ListItem", ("title", Chinese(8)), ("description", Chinese(20)))))))) == 480
            && Near(Part(Node("List", ("items", Of(Chinese(10))))), 164) && Class(Card(Node("List", ("items", Of(Chinese(90)))))) == 640,
            "A list asks for its longest item and the marker beside it");
        Check(Near(Part(Of(Chinese(10), Chinese(4))), 140) && Near(Part(Of(Chinese(10), Text(Chinese(12)))), 168) && Near(Part(Of(Fixed(32), Fixed(24))), 32) && Part(Of()) == 0 && Part(null) == 0,
            "The cells of a Grid ask together for their widest: a cell that is a bare string counts as text, small boxes ask for the largest box, no cells for nothing");

        // ---------------------------------------------------------------- what cannot wrap, and fields
        Check(Near(Part(Node("Button", ("label", "确定"))), 52) && Near(Part(Node("Badge", ("text", "进行中"))), Table.Content(Node("Badge", ("text", "进行中"))).Width),
            "A button and a badge ask for their own width, by the estimate the table plan uses");
        // A button's width is its label at the size's text step and what the theme draws around it (NativeUiTokens).
        Check(Near(Part(Node("Button", ("label", "确定"), ("size", "sm"))), 42) && Near(Part(Node("Button", ("label", "确定"), ("size", "md"))), 52) && Near(Part(Node("Button", ("label", "确定"), ("size", "lg"))), 62)
            && Near(Part(Node("Button", ("label", "确定"), ("icon", "add"))), 76) && Near(Part(Node("Button", ("label", "确定"), ("icon", "add"), ("size", "sm"))), 60)
            && Near(Part(Node("Button", ("label", "确定"), ("icon", "add"), ("size", "lg"))), 86),
            "A button asks for its label and its padding, outline and icon: 18 around a small one (12px label), 24 around the default, 34 around a large one; an icon adds 18 or 24");
        Check(new[] { "sm", "", "lg" }.All(size => Near(Table.Button(Node("Button", ("label", "确定"), ("icon", "add"), ("size", size))),
                Table.TextWidth("确定", NativeUiTokens.ButtonOf(size).Text.Size) + NativeUiTokens.ButtonOf(size).Around(true))
                && Near(NativeUiTokens.ButtonOf(size).Around(false), NativeUiTokens.ButtonOf(size).Padding.Left + NativeUiTokens.ButtonOf(size).Padding.Right + 2)
                && Near(NativeUiTokens.ButtonOf(size).Around(true) - NativeUiTokens.ButtonOf(size).Around(false), NativeUiTokens.ButtonOf(size).Icon + NativeUiTokens.ButtonOf(size).IconGap)),
            "What is around a button's label is the size's padding, a border of 1 each side, and the icon with its gap: the values the theme sets");
        Check(Part(Node("IconButton", ("size", "sm"))) == 24 && Part(Node("IconButton")) == 32 && Part(Node("IconButton", ("size", "lg"))) == 40 && !Table.Content(Node("IconButton")).Wraps && !Table.Content(Node("Button", ("label", "确定"))).Wraps,
            "An IconButton asks for a square of its height: 24, 32 or 40; no button wraps");
        Check(Near(Part(Node("Grid", ("children", Of(Node("Button", ("label", "7")), Node("Button", ("label", "确定")))))), 2 * 38 + 12)
            && Near(Part(Node("Grid", ("children", Of(Node("Button", ("label", "确定")), Node("Button", ("label", "清空存储")))))), 2 * 80 + 12),
            "In a keypad a cell asks for a key (its label and 10 around it); the same buttons in any other Grid ask as buttons");
        Check(Near(Part(Node("Popover", ("trigger", Text("详情")), ("content", Of(Fixed(900))))), 28 + 24) && Near(Part(Node("Popover", ("trigger", Fixed(100)))), 124),
            "A Popover asks for its trigger and the button drawn around it (24); what it opens asks for nothing");
        Check(Part(Node("Input")) == 320 && Part(Node("Input", ("type", "number"))) == 160 && Part(Node("TextArea")) == 320 && Part(Node("Slider")) == 320 && Part(Node("DatePicker")) == 200,
            "Fields ask for their usual width: a text field, a text area and a slider 320, a number 160, a date 200");
        Check(Part(Node("Select")) == 160 && Near(Part(Node("Select", ("options", Of(Chinese(10), "短")))), 188)
            && Part(Node("Select", ("options", Of(Node("x"), new Dictionary<string, object?> { ["label"] = Chinese(60), ["value"] = "a" })))) == 400,
            "A Select asks for its longest option and 48, between 160 and 400");
        var form = Card(Node("Title", ("text", "报名")), Node("Form", ("children", Of(Node("Input", ("label", "姓名")), Node("Select", ("options", Of("甲", "乙"))), Node("DatePicker"),
            Node("Slider"), Node("TextArea"), Node("Checkbox", ("label", "同意条款")), Node("RadioGroup", ("options", Of("甲", "乙")))))), Node("Button", ("label", "提交")));
        Check(Class(form) == 480, "A form is a compact card");
        Check(Class(Card(Row(Node("Input", ("type", "number")), Node("Input", ("type", "number"))))) == 480, "Two number fields side by side fit a compact card");
        Check(Near(Part(Node("SegmentedControl", ("options", Of("日", "周", "月")))), 3 * 48 + 4) && Part(Node("SegmentedControl")) == 48,
            "A SegmentedControl asks for its segments, each as wide as the widest and at least 48");
        Check(Near(Part(Node("Checkbox", ("label", Chinese(4)))), 84) && Near(Part(Node("RadioGroup", ("options", Of(Chinese(4))))), 84)
            && Near(Part(Node("RadioGroup", ("variant", "cards"), ("options", Of(new Dictionary<string, object?> { ["label"] = Chinese(4), ["description"] = Chinese(10) })))), 172),
            "A check box and a radio option ask for the box and the text; a radio tile for its padding and its longer line");

        // ---------------------------------------------------------------- data and media
        foreach (var type in new[] { "Chart", "Map", "Image", "SearchImage", "ImageGallery", "Video", "YouTube" })
            Check(Part(Node(type)) == 606 && Class(Card(Node("Title", ("text", "标题")), Node(type))) == 640, "A " + type + " takes a medium card");
        Check(Part(Node("Audio")) == 446 && Class(Card(Node("Audio"))) == 480 && Class(Card(Node("Timer"))) == 480 && Class(Card(Node("Flashcard"))) == 480,
            "A player, a timer and a flashcard take a compact card");
        Check(Class(Card(Node("Card", ("children", Of(Node("Chart")))))) == 808, "A chart in a Card of its own inside the card asks for the wide card: the inner frame comes on top");
        Check(Part(Node("Svg", ("width", 200d))) == 200 && Part(Node("Svg", ("width", "200px"))) == 200 && Part(Node("Svg", ("width", "100%"), ("viewBox", "0 0 300 120"))) == 300
            && Part(Node("Svg", ("viewBox", "0 0 300 120"))) == 450 && Part(Node("Svg")) == 280 && Part(Node("Svg", ("viewBox", "0 0 2000 100"))) == 640,
            "A drawing asks for the width it is given; as a share of its place for its own width; without a width for what the renderer draws it at (one and a half times, 280 to 640)");
        Check(Part(Fixed(500)) == 500 && Part(Node("Box", ("width", "500px"), ("children", Of(Fixed(900))))) == 500 && Part(Node("Box", ("width", "50%"), ("children", Of(Fixed(300))))) == 300
            && Part(Node("Box", ("padding", 2d), ("border", true), ("children", Of(Fixed(300))))) == 318,
            "A Box with a width of its own asks for it; otherwise for its content, its padding and its border");
        var headers = new[] { "分组", "项数", "你会看到什么", "建议" };
        var rows = new object?[][]
        {
            ["外观不变", 5d, "状态小圆点、工具行和思考行的按钮。静止时一样，鼠标悬停时底色略有不同", Node("Badge", ("text", "做"))],
            ["有实际好处，但会变样", 6d, "工具详情弹窗、浏览器和终端的工具栏、终端标签与切换列表、GitLab 和 Codeberg 图标", Node("Badge", ("text", "先给你看对比"))],
        };
        var table = Node("Table", ("columns", headers), ("rows", rows));
        var columns = headers.Select((header, c) => Table.Preferred(Table.Measure(header, rows.Select(row => row[c]), c, headers.Length))).ToArray();
        Check(Near(Part(table), columns.Sum() + Table.Slack) && Table.Plan(headers.Select((header, c) => Table.Measure(header, rows.Select(row => row[c]), c, headers.Length)).ToArray(), Table.Available(Part(table)))
                .All(width => width.Auto) && columns[2] == Table.Cap,
            "A table asks for the width at which its plan gives every column its content, the long text column capped at 320");
        Check(Class(Card(table)) == 808 && Class(Card(Node("Table", ("columns", Of("月份", "收入")), ("rows", Of(Of("一月", 12000d), Of("二月", 9000d)))))) == 480,
            "A table of two short columns is a compact card; four columns with a long one take the wide card");
        Check(Part(Node("Table")) == Table.Slack && Class(Card(Node("Table", ("columns", "not a list"), ("rows", 3d)))) == 480, "A table without columns asks for nothing");

        // ---------------------------------------------------------------- side by side
        Check(Near(Part(Row(Node("Button", ("label", "确定")), Node("Button", ("label", "取消")))), 52 + 8 + 52)
            && Near(Part(Node("Row", ("gap", 4d), ("children", Of(Fixed(100), Fixed(100))))), 216),
            "A Row asks for the sum of its parts and the gaps between them: 8, or the card's own");
        Check(Class(Card(Row(Node("Icon"), Text(Chinese(500))))) == 640 && Near(Part(Row(Node("Icon"), Text(Chinese(500)))), 606) && Class(Card(Row(Node("Icon"), Text(Chinese(10))))) == 480
            && Class(Card(Row(Text(Chinese(40)), Text(Chinese(40)), Node("Button", ("label", "确定"))))) == 640,
            "Text in a Row gives way: an icon or a button beside a paragraph is no reason for a wide card");
        Check(Near(Part(Row(Node("Svg", ("width", 400d)), Node("Svg", ("width", 300d)), Text(Chinese(500)))), 400 + 8 + 300 + 8 + 48) && Class(Card(Row(Node("Svg", ("width", 400d)), Node("Svg", ("width", 300d))))) == 808,
            "What cannot give way in a Row still adds up, and the text beside it keeps its floor of 48");
        Check(Near(Part(Row(Col(Text(Chinese(30))), Col(Text(Chinese(30))))), 420 + 8 + 420) && Class(Card(Row(Col(Text(Chinese(30))), Col(Text(Chinese(30)))))) == 808
            && Near(Part(Row(Col(Text(Chinese(30))), Text(Chinese(30)))), 606),
            "Two columns the card sets side by side ask for both their widths; one column beside text does not");
        Check(Near(Part(Row(Node("Image"), Text(Chinese(10)))), 200 + 16 + 140) && Near(Part(Row(Node("Box", ("children", Of(Node("Image")))), Text(Chinese(10)))), 200 + 16 + 140)
            && Near(Part(Node("Box", ("direction", "row"), ("children", Of(Node("Image"), Fixed(10))))), 606 + 12 + 10),
            "A picture in a Row asks for its 200 and the Row's 16; in a Box laid out as a row it is a picture like any other");
        Check(Class(Card(Row(Node("Chart"), Node("Chart")))) == 808 && Class(Card(Row(table, Node("Chart")))) == 808, "Two charts, or a table and a chart, side by side take the wide card");

        // ---------------------------------------------------------------- Grid and Carousel
        Check(Near(Part(Node("Grid", ("columns", 3d), ("children", Of(Fixed(100), Fixed(80), Fixed(90))))), 3 * 100 + 2 * 12)
            && Near(Part(Node("Grid", ("children", Of(Fixed(100), Fixed(80), Fixed(90))))), 2 * 100 + 12)
            && Near(Part(Node("Grid", ("columns", 4d), ("children", Of(Fixed(100), Fixed(80))))), 2 * 100 + 12)
            && Near(Part(Node("Grid", ("columns", 3d), ("minChildWidth", 140d), ("gap", 2d), ("children", Of(Fixed(100), Fixed(80), Fixed(90))))), 3 * 140 + 2 * 8)
            && Part(Node("Grid", ("columns", 3d))) == 0,
            "A Grid asks for its columns (2 without a number, never more than it has cells), each as wide as its widest cell or its least width, and the gaps");
        var tiles = Enumerable.Range(0, 4).Select(_ => (object?)Card(Node("Caption", ("text", "收入")), Node("Title", ("text", "¥12,800"), ("size", "xl")))).ToArray();
        Check(Class(Card(Node("Grid", ("columns", 4d), ("children", tiles)))) is 480 or 640, "Four small tiles in a Grid do not need the wide card");
        static NativeUiElement Carousel(int count, params (string Key, object? Value)[] props)
            => Node("Carousel", props.Append(("children", (object?)Enumerable.Range(0, count).Select(_ => (object?)Fixed(10)).ToArray())).ToArray());
        Check(Part(Carousel(2)) == 2 * 240 + 12 && Class(Card(Carousel(2))) == 640 && Part(Carousel(4, ("itemWidth", 180d), ("gap", 3d))) == 4 * 180 + 3 * 12
            && Part(Carousel(12)) == 774 && Class(Card(Carousel(12))) == 808 && Part(Carousel(1, ("itemWidth", 2000d))) == 640 && Part(Carousel(0)) == 0,
            "A Carousel asks for its items side by side (240 each without a number) and never for more than the wide card holds");

        // ---------------------------------------------------------------- never narrower within one card's life
        var compact = Card(Text("好的")); var medium = Card(Node("Chart")); var wide = Card(Carousel(12));
        Check(Width.Grow(0, compact, metrics) == 480 && Width.Grow(0, wide, metrics) == 808 && Width.Grow(480, medium, metrics) == 640
            && Width.Grow(808, compact, metrics) == 808 && Width.Grow(640, compact, metrics) == 640 && Width.Grow(640, wide, metrics) == 808,
            "A card that is drawn again keeps the wider of its class so far and the class of its new content");
        var life = new[] { compact, medium, compact, wide, medium, compact }; var soFar = 0; var widths = new List<int>();
        foreach (var model in life) widths.Add(soFar = Width.Grow(soFar, model, metrics));
        Check(widths.SequenceEqual(new[] { 480, 640, 640, 808, 808, 808 }), "Within one card's life the width grows and never shrinks: " + string.Join(", ", widths));
        var random = new Random(28); var pool = new[] { compact, medium, wide, form, Card(table) }; var monotone = true;
        for (var round = 0; round < 200; round++)
        {
            var previous = 0;
            for (var step = 0; step < 12; step++) { var next = Width.Grow(previous, pool[random.Next(pool.Length)], metrics); monotone &= next >= previous && next is 480 or 640 or 808; previous = next; }
        }
        Check(monotone, "No order of contents makes a card narrower than it was");

        // ---------------------------------------------------------------- robust against any model
        NativeUiElement deep = Text("底"); for (var level = 0; level < 300; level++) deep = level % 2 == 0 ? Col(deep) : Card(deep);
        Check(Class(deep) is 480 or 640 or 808 && Class(Card(null, Of(null, Of(Of(Text("好")))), 7d, "字")) == 480
            && Class(Card(Node("Grid", ("columns", double.NaN), ("minChildWidth", double.PositiveInfinity), ("gap", -5d), ("children", Of(Fixed(10)))))) == 480
            && Class(Card(Node("Svg", ("viewBox", "a b c d")), Node("Box", ("width", double.NaN)), Node("Carousel", ("children", "x"), ("itemWidth", double.NaN)))) == 480,
            "A model nested very deep, with gaps, lists in lists, bare values and numbers that are none, still gets one of the three classes");

        // ---------------------------------------------------------------- centred card alignment in the transcript column
        Check(Width.CenterOffset(900, 480) == 210 && Width.CenterOffset(900, 640) == 130 && Width.CenterOffset(900, 808) == 46,
            "On a wide 900 DIP viewport, 480 / 640 / 808 cards centre at x = 210 / 130 / 46");
        Check(Width.CenterOffset(808, 480) == 164 && Width.CenterOffset(808, 640) == 84 && Width.CenterOffset(808, 808) == 0,
            "Inside an 808 DIP column, compact and medium cards centre cleanly while wide cards fill flush at x = 0");
        Check(Width.CenterOffset(420, Math.Min(420, 480)) == 0 && Width.CenterOffset(420, Math.Min(420, 640)) == 0 && Width.CenterOffset(420, Math.Min(420, 808)) == 0
            && Width.CenterOffset(420, 480) == 0 && Width.CenterOffset(0, 480) == 0,
            "On a narrow 420 DIP viewport, every card width clamps to x = 0 without clipping or horizontal overflow");
        Check(Width.CenterOffset(801, 480) == 160 && Width.CenterOffset(double.PositiveInfinity, 480) == 0 && Width.CenterOffset(900, double.NaN) == 0,
            "Odd viewport widths snap down to whole DIPs and non-finite inputs clamp cleanly to 0");

        // ---------------------------------------------------------------- Windows 11 Fluent surface hierarchy tokens
        Check(NativeUiTokens.CardSurfaceBackground == "CardBackgroundFillColorDefaultBrush"
            && NativeUiTokens.CardSurfaceBorder == "CardStrokeColorDefaultBrush"
            && NativeUiTokens.NestedSoftBackground == "CardBackgroundFillColorSecondaryBrush"
            && NativeUiTokens.NestedSoftBorder == "CardStrokeColorDefaultBrush"
            && NativeUiTokens.NestedOutlineBorder == "ControlStrokeColorDefaultBrush"
            && NativeUiTokens.TableHeaderBackground == "SubtleFillColorSecondaryBrush"
            && NativeUiTokens.NestedCardRadius == 6,
            "Two-tier Fluent card surfaces and table header use stock WinUI 3 ThemeResource keys only");

        // ---------------------------------------------------------------- how the width reaches the layout
        var folder = Path.Combine(repo, "src/FluentCode/Pages/OpenCode/NativeUi");
        string Source(string name) => File.ReadAllText(Path.Combine(folder, name));
        var rule = Source("Layout/NativeUiCardWidth.cs"); var host = Source("Layout/NativeUiCardHost.cs"); var theme = Source("NativeUiTheme.cs");
        var view = Source("OpenCodeNativeUiPartView.cs"); var renderer = Source("NativeUiRenderer.cs");
        Check(!rule.Contains("Microsoft.UI", StringComparison.Ordinal) && !rule.Contains("Windows.", StringComparison.Ordinal), "The rule names no WinUI or Windows type");
        Check(host.Contains("var width = Math.Min(availableSize.Width, _class);", StringComparison.Ordinal) && host.Contains("child.Measure(new Size(width, double.PositiveInfinity));", StringComparison.Ordinal)
            && host.Contains("HorizontalAlignment = HorizontalAlignment.Stretch;", StringComparison.Ordinal)
            && host.Contains("var left = NativeUiCardWidth.CenterOffset(finalSize.Width, width);", StringComparison.Ordinal)
            && host.Contains("child.Arrange(new Rect(left, top, width, child.DesiredSize.Height));", StringComparison.Ordinal)
            && new[] { "SizeChanged", "LayoutUpdated", "Loaded", "DispatcherQueue", "Timer" }.All(word => !host.Contains(word, StringComparison.Ordinal)),
            "The card's place stretches across the transcript column, gives the card min(what the transcript offers, its class) in measure, centres it in arrange, and listens to nothing");
        Check(theme.Contains("(\"Background\", NativeUiTokens.CardSurfaceBackground), (\"BorderBrush\", NativeUiTokens.CardSurfaceBorder)", StringComparison.Ordinal)
            && theme.Contains("Corner(\"OverlayCornerRadius\", 8)", StringComparison.Ordinal)
            && theme.Contains("(\"Background\", NativeUiTokens.NestedSoftBackground), (\"BorderBrush\", NativeUiTokens.NestedSoftBorder)", StringComparison.Ordinal)
            && theme.Contains("(\"BorderBrush\", NativeUiTokens.NestedOutlineBorder)", StringComparison.Ordinal)
            && theme.Contains("Role(NativeUiTokens.TableHeaderBackground, theme)", StringComparison.Ordinal)
            && !theme.Contains("SolidBackgroundFillColorQuarternaryBrush", StringComparison.Ordinal),
            "Outer card, nested soft/outline cards and table header use the two-tier Fluent ThemeResource tokens without flat quaternary surfaces");
        Check(renderer.Contains("Class = NativeUiCardWidth.Grow(Class, root, NativeUiMetrics.Current);", StringComparison.Ordinal)
            && renderer.IndexOf("Class = NativeUiCardWidth.Grow(", StringComparison.Ordinal) < renderer.IndexOf("var element = Node(root, \"root\", 0);", StringComparison.Ordinal)
            && view.Contains("_renderer.Render(root);", StringComparison.Ordinal) && view.Contains("_root.Class = _renderer.Class;", StringComparison.Ordinal)
            && view.IndexOf("_renderer.Render(root);", StringComparison.Ordinal) < view.IndexOf("_root.Class = _renderer.Class;", StringComparison.Ordinal)
            && view.Contains("private readonly NativeUiCardHost _root = new();", StringComparison.Ordinal),
            "The class is set from the model in the call that renders it, before anything is measured; the renderer keeps it for the card's life");
        Check(new[] { "FitState", "WideTypes", "internal static void Fit(", "internal static void Host(", "CompactWidth", "WideWidth" }.All(word => !theme.Contains(word, StringComparison.Ordinal))
            && theme.Contains("var cards = NativeUiCardWidth.Frames(tree);", StringComparison.Ordinal),
            "The rule of two widths by the kinds of parts and its size handler are gone; the theme asks the rule which Cards are the frame");

        // ---------------------------------------------------------------- every card among the fixtures
        var catalog = NativeUiCatalog.Default; var parser = new NativeUiParser(catalog); var fixtures = Path.Combine(repo, "tests/native-ui/fixtures");
        var files = Directory.GetFiles(fixtures, "demo-*.oui").Concat(Directory.GetFiles(fixtures, "reference-*.oui")).Concat(Directory.GetFiles(Path.Combine(fixtures, "upstream"), "*.oui"))
            .Append(Path.Combine(repo, "tests/card-probe/layout-slice.oui")).OrderBy(file => file, StringComparer.Ordinal).ToArray();
        var classes = new SortedDictionary<string, int>(StringComparer.Ordinal);
        // What the layout takes from the model before anything is measured, by card: the width the card would like,
        // each table's columns as the plan gets them (kind, one-line width, least width), and each Grid's widest
        // cell (the renderer's least cell width is that, or the look's when that is less).
        var wants = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var tables = new SortedDictionary<string, string>(StringComparer.Ordinal); var grids = new SortedDictionary<string, string>(StringComparer.Ordinal);
        static string Number(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);
        static IEnumerable<NativeUiElement> Parts(object? value)
        {
            if (value is NativeUiElement element) { yield return element; foreach (var inner in element.Props.Values.SelectMany(Parts)) yield return inner; }
            else if (value is IReadOnlyList<object?> list) foreach (var inner in list.SelectMany(Parts)) yield return inner;
        }
        foreach (var file in files)
        {
            using var runtime = new NativeUiRuntime(parser.Parse(File.ReadAllText(file)), catalog);
            NativeUiElement? evaluated; try { evaluated = runtime.EvaluateRoot(); } catch (NativeUiLimitException) { continue; }
            if (evaluated is not { } root) continue;
            var first = Class(root); var wanted = Preferred(root);
            Check(first is 480 or 640 or 808 && first == Class(root) && double.IsFinite(wanted) && wanted >= 0 && first == Width.Class(wanted, metrics),
                Path.GetFileName(file) + " has one class, the same each time it is asked");
            var name = Path.GetFileNameWithoutExtension(file);
            classes[name] = first; wants[name] = Number(wanted);
            var parts = Parts(root).ToArray(); var planned = new List<string>();
            foreach (var data in parts.Where(element => element.TypeName == "Table"))
            {
                var names = (data.Props.GetValueOrDefault("columns") as IReadOnlyList<object?> ?? []).Select(NativeUiValues.Text).ToArray();
                var cells = (data.Props.GetValueOrDefault("rows") as IReadOnlyList<object?> ?? []).OfType<IReadOnlyList<object?>>().ToArray();
                planned.Add(string.Join(",", names.Select((header, c) => Table.Measure(header, cells.Select(line => c < line.Count ? line[c] : null), c, names.Length))
                    .Select(spec => spec.Kind.ToString()[..1] + Number(spec.Natural) + "/" + Number(spec.Floor))));
            }
            if (planned.Count > 0) tables[name] = string.Join(" | ", planned);
            var widest = parts.Where(element => element.TypeName == "Grid").Select(grid => Number(Math.Ceiling(Part(grid.Props.GetValueOrDefault("children"))))).ToArray();
            if (widest.Length > 0) grids[name] = string.Join(",", widest);
        }
        Check(classes.Count >= 100, "The fixtures were read: " + classes.Count);
        Check(tables.Count >= 10 && grids.Count >= 30, "The fixtures' tables and Grids were read: " + tables.Count + " cards with a table, " + grids.Count + " with a Grid");
        foreach (var size in new[] { 480, 640, 808 })
            Console.WriteLine($"INFO card width {size}: " + string.Join(" ", classes.Where(pair => pair.Value == size).Select(pair => pair.Key)));
        Console.WriteLine("INFO card wants: " + string.Join(" ", wants.Select(pair => pair.Key + "=" + pair.Value)));
        Console.WriteLine("INFO card tables (per column: kind, one-line width / least width): " + string.Join("; ", tables.Select(pair => pair.Key + " " + pair.Value)));
        Console.WriteLine("INFO card grids (widest cell): " + string.Join("; ", grids.Select(pair => pair.Key + " " + pair.Value)));

        Console.WriteLine($"PASS card width: three classes from the model alone, never narrower within a life, handed to the layout by a panel ({checks} checks)");
    }
}
