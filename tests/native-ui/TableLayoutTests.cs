// SPDX-License-Identifier: GPL-3.0-or-later
// How a native Table shares its width (NativeUiTableLayout). The rule is WinUI-free and runs here; the renderer only
// hands its result to the table control. The first case is the card the owner received in 1.2611.23, where four equal
// columns cut the long third one after about twelve characters.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FluentCode.Services.NativeUi;
using Layout = FluentCode.Services.NativeUi.NativeUiTableLayout;

internal static class TableLayoutTests
{
    internal static void Run(string repo, Action<bool, string> require)
    {
        static NativeUiElement Badge(string text) => new("Badge", new Dictionary<string, object?> { ["text"] = text });
        static Layout.Spec[] Specs(string[] headers, object?[][] rows)
            => headers.Select((header, c) => Layout.Measure(header, rows.Select(row => c < row.Length ? row[c] : null), c, headers.Length)).ToArray();

        // The owner's card: 774 DIP wide table, of which the control uses 742.
        var headers = new[] { "分组", "项数", "你会看到什么", "建议" };
        var rows = new object?[][]
        {
            ["外观不变", 5d, "状态小圆点、工具行和思考行的按钮。静止时一样，鼠标悬停时底色略有不同", Badge("做")],
            ["有实际好处，但会变样", 6d, "工具详情弹窗、浏览器和终端的工具栏、终端标签与切换列表、GitLab 和 Codeberg 图标", Badge("先给你看对比")],
            ["会变样，没有明显好处", 14d, "文字徽标、数字角标、图标换图、展开箭头、设置里的连接表单等", Badge("关闭")],
            ["不该做或已作废", 13d, "找不到等价的原生样式、与你要求恢复的外观相反，或风险大于好处", Badge("关闭")],
        };
        var specs = Specs(headers, rows);
        require(specs.Select(spec => spec.Kind).SequenceEqual(new[] { Layout.Kind.Text, Layout.Kind.Number, Layout.Kind.Text, Layout.Kind.Box }),
            "Table columns are recognised as text, number, text and component");
        // Ten full-width characters at 14 DIP are 140 wide, plus 16 + 12 padding and the cell's 4.
        require(specs[0].Natural is >= 172 and <= 190, "A column of ten Chinese characters is estimated at about 180 DIP, got " + specs[0].Natural);
        require(specs[2].Natural > 600, "The long column would need more than 600 DIP on one line, got " + specs[2].Natural);
        var plan = Layout.Plan(specs, 774 - Layout.Slack);
        require(plan.All(width => width.Planned), "Every column of a table nobody resized is planned");
        require(plan[0].Auto && plan[1].Auto && plan[3].Auto, "Short text, numbers and badges get the width of their content");
        require(!plan[2].Auto && plan[2].Star > 0 && plan[2].Min == Layout.Floor, "The long column takes the rest and wraps, at least 96 DIP wide");
        var rest = 774 - Layout.Slack - specs[0].Natural - specs[1].Natural - specs[3].Natural;
        require(rest > 742 / 4.0 * 1.7, "The long column gets at least 1.7 times the quarter it had before, got " + rest);

        // Everything fits: the text columns spread over the card in proportion, the others keep their content width.
        var small = Specs(["名称", "数量", "状态"], [["苹果", 3d, Badge("有货")], ["西瓜和哈密瓜", 12d, Badge("缺货")]]);
        var fits = Layout.Plan(small, 742);
        require(!fits[0].Auto && fits[1].Auto && fits[2].Auto, "When all columns fit, the text column fills the room that is left");
        var twoText = Layout.Plan(Specs(["甲", "乙"], [["短", "这一列的文字长一些"]]), 742);
        require(!twoText[0].Auto && !twoText[1].Auto && twoText[1].Star > twoText[0].Star, "Text columns that fit share the room in proportion to their text");
        var numbers = Layout.Plan(Specs(["一月", "二月"], [[1d, 2d], [30d, 4000d]]), 742);
        require(numbers.All(width => !width.Auto && width.Min > 0), "A table of numbers only still fills the card, and no number column gets narrower than its content");

        // Two long columns share; a short one beside them keeps its line.
        var two = Specs(["项", "原因", "做法"], [["一", new string('因', 60), new string('做', 30)]]);
        var shared = Layout.Plan(two, 500);
        require(shared[0].Auto && !shared[1].Auto && !shared[2].Auto && shared[1].Star > shared[2].Star * 1.5, "Two long columns share the rest in proportion to their text");
        // Too narrow for anything: every text column wraps, none below its floor (the control then scrolls sideways).
        var narrow = Layout.Plan(two, 120);
        require(narrow.All(width => !width.Auto) && narrow[1].Min == Layout.Floor && narrow[0].Min < Layout.Floor, "In a very narrow card all text columns wrap; a short one is not forced wider than its text");
        // A badge among sentences: the wrapping column never gets narrower than the badge.
        var mixed = Layout.Measure("说明", [new string('字', 80), Badge("这是一个比较长的徽标文字")], 0, 1);
        require(mixed.Kind == Layout.Kind.Text && mixed.Floor > Layout.Floor, "A wrapping column keeps room for the widest component in it");

        // A column the user resized keeps its width; the others plan with what is left.
        var resized = specs.ToArray(); resized[0] = resized[0] with { Taken = 300 };
        var after = Layout.Plan(resized, 742);
        require(!after[0].Planned && after[1].Planned && after[1].Auto && !after[2].Auto && after[3].Auto, "A resized column is not planned again and the long column still wraps in the rest");
        resized[2] = resized[2] with { Taken = 200 };
        var both = Layout.Plan(resized, 742);
        require(!both[0].Planned && !both[2].Planned && both[1].Planned && both[3].Auto, "A resized long column is left alone too");
        require(!both[1].Auto && both[1].Min == specs[1].Natural, "What two resized columns leave over goes to the number column, which never gets narrower than its content");
        require(Layout.Plan([], 742).Length == 0 && Layout.Plan(specs, 0).Length == 4 && Layout.Plan(specs, double.PositiveInfinity).All(width => width.Planned), "No columns, no width and unknown width are all planned without failing");
        require(!Layout.Plan(specs, double.PositiveInfinity)[2].Auto, "Before the first layout the long column is already one that wraps");

        // The estimate of a line of text.
        require(Layout.TextWidth("外观不变", 14) == 56, "Four Chinese characters at 14 DIP are 56 DIP wide");
        require(Layout.TextWidth("GitLab", 14) is > 30 and < 50, "Latin letters are about half as wide as Chinese characters");
        require(Layout.TextWidth("短\n这一行长得多", 14) == 84 && Layout.TextWidth("", 14) == 0, "The widest line counts, and no text has no width");
        require(Layout.CellText(1234.5) == "1,234.5" && Layout.CellText(5d) == "5" && Layout.CellText("5") == "5" && Layout.CellText(null) == "", "Numbers show thousands separators and at most two decimals");
        require(Layout.Numeric(5d) && Layout.Numeric("¥1,200") && Layout.Numeric("12%") && !Layout.Numeric("5 项") && !Layout.Numeric(Badge("5")), "Numbers, amounts and percentages are numeric; text and components are not");

        // Rows and height.
        require(Layout.RowMinHeight == 36 && Layout.PadY(false) * 2 + 20 == Layout.RowMinHeight, "One line of text (20) and its padding make the 36 DIP row a table had before");
        require(Layout.PadY(true) * 2 + 32 == Layout.RowMinHeight, "A 32 DIP button in a cell does not make its row taller");
        require(double.IsPositiveInfinity(Layout.MaxHeight(12)) && Layout.MaxHeight(13) == 480, "Up to 12 rows are all shown; more scroll inside 480 DIP");
        require(Layout.PadLeft(0) == 16 && Layout.PadLeft(1) == 12 && Layout.PadRight(3, 4) == 16 && Layout.PadRight(0, 4) == 12, "Cells keep 16 DIP at the table's edges and 12 between columns");

        require(!Layout.Wraps(Badge("做")) && Layout.Wraps("文字") && Layout.Wraps(5d) && Layout.Wraps(null) && Layout.Wraps(new NativeUiElement("Text", new Dictionary<string, object?> { ["text"] = "文字" })),
            "A badge cannot wrap; plain values and Text components can");
        require(Layout.RoundingSlack * 1.25 >= 1, "The extra room content that cannot wrap is measured with is at least one device pixel at 125%");
        // The renderer uses the rule and no longer pins rows or shares width equally.
        var folder = Path.Combine(repo, "src/FluentCode/Pages/OpenCode/NativeUi");
        var data = File.ReadAllText(Path.Combine(folder, "NativeUiRenderer.Data.cs")); var theme = File.ReadAllText(Path.Combine(folder, "NativeUiTheme.cs"));
        require(data.Contains("child.Measure(Loose ? new(available.Width + NativeUiTableLayout.RoundingSlack, available.Height) : available);", StringComparison.Ordinal)
            && data.Contains("var loose = !NativeUiTableLayout.Wraps(value);", StringComparison.Ordinal),
            "Content that cannot wrap is measured with rounding room, so a badge in a column of its own width is not cut at 125%");
        require(data.Contains("NativeUiTableLayout.Plan(", StringComparison.Ordinal) && !data.Contains("new GridLength(1, GridUnitType.Star)", StringComparison.Ordinal), "The table renderer plans its widths instead of giving every column an equal share");
        require(theme.Contains("table.RowHeight = double.NaN", StringComparison.Ordinal) && !theme.Contains("table.RowHeight = table.RowMinHeight", StringComparison.Ordinal), "Table rows are not pinned to one line");
        require(data.Contains("column.Width.Equals(assigned[c]) ? specs[c] : specs[c] with { Taken", StringComparison.Ordinal), "A column whose width is not the one the renderer set is treated as resized by the user");
        require(data.Contains("var nextSignature = string.Join(\"\\0\", columns);", StringComparison.Ordinal), "Columns are rebuilt only when their names change, not when the number of rows does");
    }
}
