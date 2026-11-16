// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using FluentCode.Services.NativeUi;

/// <summary>
/// The message a card click sends: what goes on the wire (NativeUiComposerPolicy), and its strict reading back
/// for display (NativeUiCardSelectionText). No WinUI.
/// </summary>
internal static class CardSelectionTests
{
    private const string Marker = "[交互卡片选择]";
    // Exactly what 1.2611.23 sent for the card in the user's report: escaped spelling, "context":null.
    private const string Reported = "界面迁移剩余项：建议\n\n[交互卡片选择]\n{\"context\":null,\"formState\":{\"$choice\":\"\\u5EFA\\u8BAE\"}}";

    private static Dictionary<string, object?> State(params (string Name, object? Value)[] entries)
    {
        var state = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in entries) state.Add(name, value);
        return state;
    }

    private static NativeUiCardSelectionEntry Entry(string name, string value) => new(name, value);

    internal static void Run(Action<bool, string> require)
    {
        var checks = 0;
        void Check(bool condition, string message) { checks++; require(condition, message); }
        var limits = NativeUiCatalog.Default.Limits;
        NativeUiComposerIntent Send(string message, object? context, Dictionary<string, object?> state)
            => NativeUiComposerPolicy.Create(new NativeUiAssistantRequest(message, context, state), false, true, limits);
        static string JsonLine(string text) => text[(text.LastIndexOf('\n') + 1)..];

        // ---- what the model receives ---------------------------------------------------------------------------
        var sent = Send("  界面迁移剩余项：建议 ", null, State(("$choice", "建议")));
        Check(sent.Allowed && sent.Text == "界面迁移剩余项：建议\n\n[交互卡片选择]\n{\"formState\":{\"$choice\":\"建议\"}}",
            "A card click sends the sentence, a blank line, the marker line and one line of JSON");
        Check(!sent.Text.Contains("\\u", StringComparison.Ordinal) && !sent.Text.Contains("context", StringComparison.Ordinal),
            "Chinese text is written as it is, and there is no \"context\" member without a context");
        var withContext = Send("Continue", new Dictionary<string, object?> { ["id"] = 1d, ["plan"] = "专业版" }, State());
        Check(withContext.Text == "Continue\n\n[交互卡片选择]\n{\"context\":{\"id\":1,\"plan\":\"专业版\"},\"formState\":{}}",
            "A context comes first and the form state member is always there");
        Check(Send("只有一句话", null, State()).Text == "只有一句话", "A click without context or form state sends the sentence alone");
        Check(Send("数字不是有限值", double.NaN, State()).Text == "数字不是有限值", "A context with no JSON value counts as none");

        var oddHead = "引号\" 反斜杠\\ 换行\n制表\t 表情😀 全角　空格 <b>&'+ 行分隔\u2028 半个";
        var odd = oddHead + "\uD83D" + " 结束"; // Ends in half a surrogate pair.
        var oddSent = Send("特殊字符", null, State(("$note", odd)));
        var oddJson = JsonLine(oddSent.Text);
        Check(oddJson == "{\"formState\":{\"$note\":\"引号\\\" 反斜杠\\\\ 换行\\n制表\\t 表情😀 全角　空格 <b>&'+ 行分隔\\u2028 半个\uFFFD 结束\"}}",
            "Only quote, backslash, control characters and line separators are escaped; emoji and full-width spaces stay readable");
        Check(JsonNode.Parse(oddJson)!["formState"]!["$note"]!.GetValue<string>() == oddHead + "\uFFFD" + " 结束",
            "The written JSON reads back to the same text");
        Check(oddSent.Text.Count(c => c == '\n') == 3, "The JSON stays on one line whatever the values contain");

        // The limit is checked on the text that is sent. The escaped spelling took six characters per Chinese
        // character, so this value (18,000+ characters escaped) used to be refused.
        var chinese = Send("长文本", null, State(("$note", new string('汉', 3000))));
        Check(chinese.Allowed && chinese.Text.Length == "长文本".Length + 2 + Marker.Length + 1 + "{\"formState\":{\"$note\":\"\"}}".Length + 3000,
            "Chinese values count one character each against the limit");
        var tail = "\n\n[交互卡片选择]\n{\"formState\":{\"$k\":\"v\"}}";
        var atLimit = Send(new string('字', limits.StringLength - tail.Length), null, State(("$k", "v")));
        Check(atLimit.Allowed && atLimit.Text.Length == limits.StringLength, "A message that is exactly at the limit with its data is sent");
        var overLimit = Send(new string('字', limits.StringLength - tail.Length + 1), null, State(("$k", "v")));
        Check(!overLimit.Allowed && overLimit.Text.Length == 0 && overLimit.Notice == "消息与选项数据超过长度限制，未发送",
            "One character more is refused and nothing is sent");
        var bulky = State(); for (var i = 0; i < 5; i++) bulky.Add("$v" + i, new string('x', 4000));
        Check(!Send("数据太多", null, bulky).Allowed, "Data that exceeds the limit on its own is refused as well");

        // ---- reading it back ------------------------------------------------------------------------------------
        var reported = NativeUiCardSelectionText.Read(Reported);
        Check(reported is { Sentence: "界面迁移剩余项：建议", More: 0, IsEmpty: false } && reported.Entries.SequenceEqual(new[] { Entry("choice", "建议") }),
            "The message from the user's history is read: the sentence, and choice without its $");
        Check(reported!.Summary == "choice：建议" && reported.Announcement == "卡片选择，choice：建议", "The entry is worded as name：value under the 卡片选择 label");
        var plain = NativeUiCardSelectionText.Read(sent.Text);
        Check(plain is not null && plain.Sentence == reported.Sentence && plain.Entries.SequenceEqual(reported.Entries) && plain.More == 0,
            "The new spelling reads exactly like the escaped one");

        var trip = Send("请安排行程",
            new Dictionary<string, object?>
            {
                ["destination"] = "里斯本",
                ["traveller"] = new Dictionary<string, object?> { ["id"] = 3d, ["label"] = "专业版", ["tags"] = new object?[] { "a", "b" }, ["note"] = "", ["extra"] = "x" },
            },
            State(("$destination", "里斯本"), ("$days", 3d), ("$ratio", 0.30000000000000004), ("$annual", true), ("$insured", false),
                ("$stops", new object?[] { "贝伦", "阿尔法玛", "辛特拉" }), ("$many", new object?[] { 1d, 2d, 3d, 4d, 5d, 6d, 7d }),
                ("$rows", new object?[] { new Dictionary<string, object?> { ["a"] = 1d }, new Dictionary<string, object?> { ["a"] = 2d } }),
                ("$empty", ""), ("$none", null), ("$blankList", Array.Empty<object?>()), ("$blankObject", new Dictionary<string, object?>()),
                ("$ui:root/2:flipped", true), ("备注", "第一行\n  第二行\t尾"), ("$long", new string('长', 200))));
        var read = NativeUiCardSelectionText.Read(trip.Text);
        var expected = new[]
        {
            Entry("destination", "里斯本"), Entry("traveller", "id 3，label 专业版，tags 2 项 等 4 项"), Entry("days", "3"), Entry("ratio", "0.3"),
            Entry("annual", "是"), Entry("insured", "否"), Entry("stops", "贝伦、阿尔法玛、辛特拉"), Entry("many", "1、2、3、4、5 等 7 项"),
            Entry("rows", "2 项"), Entry("备注", "第一行 第二行 尾"), Entry("long", new string('长', 79) + "…"),
        };
        Check(trip.Allowed && read is { Sentence: "请安排行程", More: 0 }, "A click with context and many kinds of values is read");
        for (var i = 0; i < expected.Length; i++)
            Check(read!.Entries.Count > i && read.Entries[i] == expected[i], "Wording of entry " + (i + 1) + ": expected " + expected[i]
                + ", got " + (read.Entries.Count > i ? read.Entries[i].ToString() : "nothing"));
        Check(read!.Entries.Count == expected.Length,
            "Empty values, renderer bookkeeping ($ui:) and a fact repeated in context and form state are not listed");
        Check(read.Entries.All(entry => !entry.Value.Contains('\n') && entry.Value.Length <= NativeUiCardSelectionText.MaxValueLength),
            "Every value is one line of at most 80 characters");

        Check(NativeUiCardSelectionText.Read(Send("解释一下", "第三季度收入", State()).Text) is { } scalar
            && scalar.Entries.SequenceEqual(new[] { Entry("附带", "第三季度收入") }), "A context that is a single value is listed as 附带");
        Check(NativeUiCardSelectionText.Read(Send("比较", new object?[] { "甲", "乙" }, State()).Text) is { } listed
            && listed.Entries.SequenceEqual(new[] { Entry("附带", "甲、乙") }), "A context that is a list is joined");
        Check(NativeUiCardSelectionText.Read("继续\n\n[交互卡片选择]\n{\"context\":{\"id\":1},\"formState\":{}}") is { } oldContext
            && oldContext.Entries.SequenceEqual(new[] { Entry("id", "1") }), "The escaped spelling with a context object is read");
        var numbers = NativeUiCardSelectionText.Read(Send("数字", null, State(("$a", 0d), ("$b", -2d), ("$c", 2.25), ("$d", 1e21), ("$e", 1234567d), ("$f", 3.14159265))).Text);
        Check(numbers is not null && numbers.Summary == "a：0 · b：-2 · c：2.25 · d：1E+21 · e：1234567 · f：3.1416", "Numbers are short and have no thousands separators");

        var crowded = State(); for (var i = 1; i <= 15; i++) crowded.Add("$n" + i, (double)i);
        var many = NativeUiCardSelectionText.Read(Send("很多项", null, crowded).Text);
        Check(many is { More: 3 } && many.Entries.Count == NativeUiCardSelectionText.MaxEntries && many.Entries[^1] == Entry("n12", "12")
            && many.Summary.EndsWith(" · n12：12 · 另有 3 项", StringComparison.Ordinal), "Twelve entries are listed and the rest is counted");
        var hollow = NativeUiCardSelectionText.Read(Send("只有空值", null, State(("$a", ""), ("$b", null), ("$ui:x:timerInitial", 60d))).Text);
        Check(hollow is { Sentence: "只有空值", IsEmpty: true, Summary: "", Announcement: "" }, "A click whose values are all empty shows the sentence and no data part");

        object? nested = 1d; for (var i = 0; i < 60; i++) nested = new object?[] { nested };
        Check(NativeUiCardSelectionText.Read(Send("很深", null, State(("$deep", nested))).Text) is { } deep && deep.Entries.SequenceEqual(new[] { Entry("deep", "1 项") }),
            "A value nested as deep as a card allows is still read, and is only counted");
        Check(NativeUiCardSelectionText.Read("说明\n\n[交互卡片选择]\n{\"formState\":{\"$x\":\"a\\u202Eb\\u2066c\"}}") is { } marks
            && marks.Entries.SequenceEqual(new[] { Entry("x", "abc") }), "Direction overrides in a value are not shown");

        // Line ends the text may have picked up on the way, and a sentence of several lines.
        var json = "{\"formState\":{\"$choice\":\"建议\"}}";
        Check(NativeUiCardSelectionText.Read("说明\r\n\r\n" + Marker + "\r\n" + json) is { Sentence: "说明" }, "CRLF line ends are read");
        Check(NativeUiCardSelectionText.Read("说明\r\r" + Marker + "\r" + json) is { Sentence: "说明" }, "CR line ends are read");
        Check(NativeUiCardSelectionText.Read("第一行\n" + Marker + "\n第三行\n\n" + Marker + "\n" + json) is { Sentence: "第一行\n[交互卡片选择]\n第三行" },
            "Only the tail is the card data: a marker earlier in the sentence stays part of the sentence");

        // ---- everything else is an ordinary message -------------------------------------------------------------
        var ordinary = new (string Text, string Why)[]
        {
            ("普通消息", "no marker"),
            ("", "empty"),
            ("说明\n\n" + Marker + "\n" + json + "\n后面还有字", "marker in the middle of the text"),
            ("说明\n\n" + Marker + "\n" + json + "\n", "a line break after the JSON"),
            ("说明\n\n" + Marker + "\n" + json + " ", "a space after the JSON"),
            ("说明\n\n" + Marker, "marker without JSON"),
            ("说明\n\n" + Marker + "\n", "marker and an empty line"),
            ("说明\n" + Marker + "\n" + json, "no blank line before the marker"),
            ("说明\n\n\n" + Marker + "\n" + json, "two blank lines before the marker"),
            ("说明 \n\n" + Marker + "\n" + json, "white space at the end of the sentence"),
            (" 说明\n\n" + Marker + "\n" + json, "white space at the start of the sentence"),
            (Marker + "\n" + json, "no sentence"),
            ("\n\n" + Marker + "\n" + json, "empty sentence"),
            ("说明\n\n" + Marker + " \n" + json, "marker line with a space after it"),
            ("说明\n\n见" + Marker + "\n" + json, "marker not at the start of its line"),
            ("说明\n\n[交互卡片选择 ]\n" + json, "altered marker"),
            ("说明\n\n交互卡片选择\n" + json, "marker without brackets"),
            ("说明\n\n" + Marker + "\n{\"formState\":{\"$choice\":\"建议\"}", "unbalanced JSON"),
            ("说明\n\n" + Marker + "\n{\"formState\":{\"$choice\":\"建议\"}}}", "one brace too many"),
            ("说明\n\n" + Marker + "\n[{\"formState\":{}}]", "an array"),
            ("说明\n\n" + Marker + "\n{\"context\":null}", "no formState"),
            ("说明\n\n" + Marker + "\n{}", "an empty object"),
            ("说明\n\n" + Marker + "\n{\"formState\":[]}", "formState that is not an object"),
            ("说明\n\n" + Marker + "\n{\"formState\":null}", "formState that is null"),
            ("说明\n\n" + Marker + "\n{\"formState\":{},\"context\":null}", "members in the other order"),
            ("说明\n\n" + Marker + "\n{\"context\":null,\"formState\":{},\"extra\":1}", "an unknown member"),
            ("说明\n\n" + Marker + "\n{\"formState\":{},\"formState\":{}}", "formState twice"),
            ("说明\n\n" + Marker + "\n{\"context\":null,\"context\":null,\"formState\":{}}", "context twice"),
            ("说明\n\n" + Marker + "\n{\"FormState\":{}}", "a member name in another case"),
            ("说明\n\n" + Marker + "\n{\n\"formState\":{}\n}", "JSON on several lines"),
            ("说明\n\n" + Marker + "\n{\"formState\":{}} {\"formState\":{}}", "two objects"),
            ("说明\n\n" + Marker + "\n{'formState':{}}", "single quotes"),
            ("说明\n\n" + Marker + "\n{\"formState\":{},}", "a trailing comma"),
            ("说明\n\n" + Marker + "\n{\"formState\":{}/*c*/}", "a comment"),
            ("说明\n\n" + Marker + "\n{\"formState\":{\"$x\":\"\\uD83D\"}}", "half a surrogate pair written as an escape"),
            (new string('长', 140000) + "\n\n" + Marker + "\n" + json, "far longer than any card message"),
        };
        foreach (var (text, why) in ordinary)
        {
            Check(NativeUiCardSelectionText.Read(text) is null, "Ordinary message (" + why + ") is not a card selection");
            Check(ReferenceEquals(NativeUiCardSelectionText.Sentence(text), text), "Ordinary message (" + why + ") is shown whole");
        }
        Check(NativeUiCardSelectionText.Read(null) is null && NativeUiCardSelectionText.Sentence(null) is null, "No text is not a card selection");
        Check(NativeUiCardSelectionText.Sentence(Reported) == "界面迁移剩余项：建议" && NativeUiCardSelectionText.Sentence(sent.Text) == "界面迁移剩余项：建议",
            "Short places get the sentence alone, for both spellings");
        Console.WriteLine($"PASS card selection message: wire text, strict recognition and wording; {checks} checks");
    }
}
