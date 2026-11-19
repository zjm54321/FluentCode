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
        var plan = Layout.Plan(specs, 600);
        require(plan.All(width => width.Planned), "Every column of a table nobody resized is planned");
        require(plan[0].Auto && plan[1].Auto && plan[3].Auto, "Short text, numbers and badges get the width of their content");
        require(!plan[2].Auto && plan[2].Star > 0 && plan[2].Min == Layout.Floor, "The long column takes the rest and wraps, at least 96 DIP wide");
        // At the card's full width the same table fits once the long column is capped: nothing shares, the table is
        // as wide as its columns and the long text wraps inside 320.
        var full = Layout.Plan(specs, 774 - Layout.Slack);
        require(full.All(width => width.Auto) && Layout.Hugs(full) && !Layout.Hugs(plan), "A table that fits with its long column capped hugs its columns; one that does not fit fills");
        require(full[2].Max == Layout.Cap && full[0].Max == Layout.Cap && full[1].Max == 0 && full[3].Max == 0, "Only text columns are capped, at 320");
        require(Layout.Preferred(specs[2]) == Layout.Cap && Layout.Preferred(specs[0]) == specs[0].Natural && Layout.Preferred(specs[1]) == specs[1].Natural, "A column asks for its content, a text column for at most 320");

        // Everything fits: every column is as wide as its content, whatever is in it. Nothing is stretched.
        var small = Specs(["名称", "数量", "状态"], [["苹果", 3d, Badge("有货")], ["西瓜和哈密瓜", 12d, Badge("缺货")]]);
        var fits = Layout.Plan(small, 742);
        require(fits.All(width => width.Auto) && Layout.Hugs(fits), "When all columns fit, no column takes the room that is left");
        var twoText = Layout.Plan(Specs(["甲", "乙"], [["短", "这一列的文字长一些"]]), 742);
        require(twoText.All(width => width.Auto && width.Max == Layout.Cap), "Text columns that fit are as wide as their text");
        var numbers = Layout.Plan(Specs(["一月", "二月"], [[1d, 2d], [30d, 4000d]]), 742);
        require(numbers.All(width => width.Auto && width.Max == 0), "A table of numbers only is as wide as its numbers");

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
        var wide = mixed with { Floor = 400 };
        require(Layout.Preferred(wide) == 400 && Layout.Plan([wide], 742)[0].Max == 400, "The cap of a text column gives way to something in it that cannot wrap and is wider");

        // A column the user resized keeps its width; the others plan with what is left.
        var resized = specs.ToArray(); resized[0] = resized[0] with { Taken = 300 };
        var after = Layout.Plan(resized, 600);
        require(!after[0].Planned && after[1].Planned && after[1].Auto && !after[2].Auto && after[3].Auto, "A resized column is not planned again and the long column still wraps in the rest");
        resized[2] = resized[2] with { Taken = 200 };
        var both = Layout.Plan(resized, 742);
        require(!both[0].Planned && !both[2].Planned && both[1].Planned && both[3].Auto, "A resized long column is left alone too");
        require(both[1].Auto && Layout.Hugs(both), "What two resized columns leave over is given to nobody");
        require(Layout.Plan([], 742).Length == 0 && Layout.Plan(specs, 0).Length == 4 && Layout.Plan(specs, double.PositiveInfinity).All(width => width.Planned), "No columns, no width and unknown width are all planned without failing");
        require(Layout.Plan(specs, double.PositiveInfinity)[2] is { Auto: true, Max: Layout.Cap }, "Offered no limit, the long column is capped, so it wraps from the first layout on");

        // The width the rule plans for is the one the parent offers, never the table's own. A table in a parent that
        // sizes to its content (a Row) is as wide as its columns: one that shares sits at its least width, one that is
        // as wide as its content at the real width of that content. This is the card that showed what happens when
        // the plan is made from that width, as 1.2611.24 did: its first column is estimated at 63 DIP and is 50 on
        // screen, and the table went back and forth between two plans until XAML gave up.
        var steps = Specs(["No", "Step"],
        [
            ["A", "Open the box and lay out every part on the table before you begin"],
            ["B", "Fit the two side panels to the base and tighten the four screws"],
            ["C", "Slide the shelf in until it clicks, then stand the unit upright"],
        ]);
        require(steps[0].Kind == Layout.Kind.Text && steps[0].Natural == 63 && steps[1].Natural > 400, "The card of the alternating table: a text column estimated at 63 DIP beside a long one, got " + steps[0].Natural + " and " + steps[1].Natural);
        var onScreen = new[] { 50d, steps[1].Natural };
        static double OwnWidth(Layout.Width[] widths, double[] content) => widths.Select((width, c) => width.Auto ? content[c] : width.Min).Sum() + 2;
        static string Key(Layout.Width[] widths) => string.Join(" | ", widths.Select(width => !width.Planned ? "left alone" : width.Auto ? "content" : width.Star + "* min " + width.Min));
        // `reads` is the width a rule plans for, given the table's own width (none before the first layout).
        (string Plan, double Width)[] Rounds(Func<double?, double> reads)
        {
            var rounds = new (string Plan, double Width)[6]; double? own = null;
            for (var round = 0; round < rounds.Length; round++)
            {
                var made = Layout.Plan(steps, Layout.Available(reads(own)));
                own = OwnWidth(made, onScreen); rounds[round] = (Key(made), own.Value);
            }
            return rounds;
        }
        // Started narrow (a first width of 161): offered no limit the table now hugs its columns and stays there, so
        // the alternation needs a first width below what the columns would like.
        var fromOwnWidth = Rounds(own => own ?? 161);
        require(fromOwnWidth[0].Width == 148 && fromOwnWidth[1].Width == 161 && fromOwnWidth[0].Plan != fromOwnWidth[1].Plan
            && fromOwnWidth[2] == fromOwnWidth[0] && fromOwnWidth[3] == fromOwnWidth[1] && fromOwnWidth[4] == fromOwnWidth[0] && fromOwnWidth[5] == fromOwnWidth[1],
            "Planned from its own width, the table alternates between 148 and 161 DIP without end: " + string.Join(", ", fromOwnWidth.Select(round => round.Width)));
        foreach (var offer in new[] { double.PositiveInfinity, 808, 774.4, 446.4, 300, 161, 148, 100, 0 })
        {
            var fromOffer = Rounds(_ => offer);
            require(fromOffer.All(round => round == fromOffer[0]), "Planned from the offer, the table has one plan for an offer of " + offer + ": " + string.Join(", ", fromOffer.Select(round => round.Width)));
        }
        // A parent that offers no limit: everything fits, so the table is as wide as its columns, the text ones capped.
        require(double.IsPositiveInfinity(Layout.Available(double.PositiveInfinity)) && Layout.Available(774) == 774 - Layout.Slack && Layout.Available(10) == 0,
            "The room for the columns is the offer less what the control keeps; no limit stays no limit");
        var unlimited = Layout.Plan(specs, Layout.Available(double.PositiveInfinity));
        require(unlimited.Select((width, c) => width.Auto && width.Max == (specs[c].Kind == Layout.Kind.Text ? Layout.Cap : 0)).All(right => right),
            "Offered no limit, every column is as wide as its content and the text columns stop at the cap");
        require(OwnWidth(unlimited, specs.Select(Layout.Preferred).ToArray()) == specs[0].Natural + Layout.Cap + specs[1].Natural + specs[3].Natural + 2,
            "Offered no limit, the owner's table is its three short columns and one capped column wide, not the " + specs.Sum(spec => spec.Natural) + " DIP its text would need on one line");

        // Generated tables against offers. The same table and offer always give the same plan. And when every column's
        // least width fits, what the control makes of the plan fits too: nothing scrolls sideways that need not.
        // (Not covered: a wrapping column that holds something wide that cannot wrap has a floor above 96; beside a
        // text column that keeps its one line it can still be pushed past the table's width.)
        static double[] Control(Layout.Spec[] columns, Layout.Width[] made, double available)
        {
            // src/TableViewHeaderRow.cs:281-357: content columns first (here: their natural width); the sharing ones
            // split the rest by weight, and one that would get less than its least width gets that and leaves the split.
            var widths = new double[columns.Length]; var left = available; var sharing = new List<int>();
            for (var c = 0; c < columns.Length; c++) { if (made[c].Auto) { widths[c] = made[c].Max > 0 ? Math.Min(columns[c].Natural, made[c].Max) : columns[c].Natural; left -= widths[c]; } else sharing.Add(c); }
            while (true)
            {
                var weight = sharing.Sum(c => made[c].Star); var unit = weight > 0 ? left / weight : 0;
                var below = sharing.FindIndex(c => unit * made[c].Star < made[c].Min);
                if (below < 0) { foreach (var c in sharing) widths[c] = unit * made[c].Star; return widths; }
                var column = sharing[below]; widths[column] = made[column].Min; left -= made[column].Min; sharing.RemoveAt(below);
            }
        }
        var random = new Random(1); int generated = 0, fitting = 0;
        for (var table = 0; table < 4000; table++)
        {
            var columns = Enumerable.Range(0, random.Next(1, 7)).Select(_ => random.Next(4) switch
            {
                0 => new Layout.Spec(Layout.Kind.Number, random.Next(50, 201), 0),
                1 => new Layout.Spec(Layout.Kind.Box, random.Next(50, 201), 0),
                _ => new Layout.Spec(Layout.Kind.Text, random.Next(50, 901), Layout.Floor),
            }).ToArray();
            foreach (var offer in Enumerable.Range(0, 6).Select(_ => random.NextDouble() * 1400).Append(double.PositiveInfinity))
            {
                var available = Layout.Available(offer); var made = Layout.Plan(columns, available); generated++;
                require(made.SequenceEqual(Layout.Plan(columns.ToArray(), Layout.Available(offer))), "The same table and offer give the same plan");
                require(made.All(width => width.Planned) && made.Select((width, c) => width.Auto || columns[c].Kind != Layout.Kind.Box).All(right => right), "Every column is planned, and a column of components is always as wide as its content");
                var least = columns.Sum(column => column.Kind == Layout.Kind.Text ? Math.Min(column.Natural, column.Floor) : column.Natural);
                if (double.IsFinite(available) && least <= available)
                {
                    fitting++; var total = Control(columns, made, available).Sum();
                    require(total <= available + 1e-6, "A table whose least widths fit in " + available + " is planned within it, got " + total + " for " + string.Join(", ", columns));
                }
            }
        }
        require(generated == 28000 && fitting > 10000, "The generated tables cover offers that fit and offers that do not: " + fitting + " of " + generated);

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
        // The plan is made where the parent measures the table, from what it offers, and only when that has changed.
        require(data.Contains("if (!_planned || available.Width != _offer) { _offer = available.Width; _planned = true; Plans++; Plan?.Invoke(_offer); }", StringComparison.Ordinal)
            && data.Contains("var available = NativeUiTableLayout.Available(offer);", StringComparison.Ordinal) && data.Contains("tableHost.Plan = PlanWidths;", StringComparison.Ordinal)
            && data.Split("PlanWidths").Length == 3 && !data.Contains("table.ActualWidth", StringComparison.Ordinal) && !data.Contains("table.SizeChanged", StringComparison.Ordinal),
            "The table's widths are planned in its host's measure pass from the offered width; nothing plans them from the table's own width or from a size-changed handler");
        require(theme.Contains("table.RowHeight = double.NaN", StringComparison.Ordinal) && !theme.Contains("table.RowHeight = table.RowMinHeight", StringComparison.Ordinal), "Table rows are not pinned to one line");
        require(data.Contains("column.Width.Equals(assigned[c]) ? specs[c] : specs[c] with { Taken", StringComparison.Ordinal), "A column whose width is not the one the renderer set is treated as resized by the user");
        require(data.Contains("var nextSignature = string.Join(\"\\0\", columns);", StringComparison.Ordinal), "Columns are rebuilt only when their names change, not when the number of rows does");
    }
}
