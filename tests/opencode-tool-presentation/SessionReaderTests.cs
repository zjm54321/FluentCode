using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using FluentCode.Pages.OpenCode;

/// <summary>
/// session-reader 0.2.0 (OpenCode QoL v2.2.5-qol.4): numbered messages, resume brief, single message, search, diff
/// answers and the new session_list fields. All fixture text is invented; only its shape follows the plugin.
/// The 0.1.2 layouts are covered by SessionToolViews in Program.cs and must keep passing unchanged.
/// </summary>
internal static partial class Program
{
    private const string ReaderHead = "# Tidy the garden shed\nSession: ses_shed01\nDirectory: /home/kim/shed";
    private const string ReaderNotice = "Background service unavailable: showing the active context only (messages before the latest compaction are not included).";

    private static string Lines(params string[] lines) => string.Join("\n", lines);

    private static string Recipe(string rest) => "session_read({\"sessionID\":\"ses_shed01\"," + rest + "})";

    /// <summary>Everything a parsed answer would put on screen, so "nothing vanished" and "no recipe leaked" can be asserted.</summary>
    private static string Shown(OpenCodeSessionReading reading)
    {
        var text = new StringBuilder();
        void Add(string? value) { if (value is not null) text.Append(value).Append('\n'); }
        void Entries(IEnumerable<OpenCodeSessionEntry> entries)
        {
            foreach (var entry in entries)
            {
                Add(OpenCodeSessionToolData.EntryLabel(entry));
                foreach (var segment in entry.Segments)
                {
                    Add(segment.Text); Add(segment.Label); Add(segment.Error); Add(segment.Note);
                    if (segment.Tool is { } tool) { Add(tool.Name); Add(tool.Status); Add(tool.Target); Add(tool.Detail); Add(tool.Input); Add(tool.Output); Add(tool.Extra); }
                }
            }
        }

        Add(reading.Title); Add(reading.SessionId); Add(reading.Directory); Add(reading.Scope); Add(reading.Notice);
        foreach (var fact in reading.Facts) Add(fact.Label + " " + fact.Value);
        foreach (var note in reading.Notes) Add(note);
        Entries(reading.Entries);
        foreach (var hit in reading.Hits) Add(hit.Number + " " + hit.Type + " " + OpenCodeSessionToolData.HitLabel(hit) + " " + hit.Snippet);
        foreach (var section in reading.Sections)
        {
            Add(section.Title); Add(section.Caption); Add(section.Text);
            Entries(section.Entries);
            foreach (var todo in section.Todos) Add(todo.Status + " " + todo.Content);
            foreach (var row in section.Rows) Add(row.Title + " " + row.Caption);
            foreach (var note in section.Notes) Add(note);
        }

        return text.ToString();
    }

    private static void SessionReader()
    {
        ReaderListing();
        ReaderFullDetail();
        ReaderMessagePage();
        ReaderSearch();
        ReaderSummary();
        ReaderFallbacks();
        ReaderRows();
        ReaderList();
        ReaderDiff();
        ReaderOneParse();
    }

    // ------------------------------------------------------------------ mode=recent / slice, brief

    private static void ReaderListing()
    {
        var longReply = "Swept the floor HEADMARK and stacked the pots." + "\n… [1200 chars omitted] …\nThe shelf is level again TAILMARK.\n(1300 chars total). Read: " + Recipe("\"mode\":\"message\",\"message\":8,\"part\":4");
        var output = Lines(ReaderHead, "",
            "Messages #7–#9 of 9",
            "Any part in full: session_read({\"sessionID\":\"ses_shed01\",\"mode\":\"message\",\"message\":N,\"part\":P}) — N is the #number, P the [index] in front of a tool call.",
            "",
            "## #7 user · 03-04 09:15",
            "",
            "Please sort the **seed packets**.",
            "",
            "- [ ] and keep this list as text",
            "",
            "## #8 assistant · 03-04 09:16 · maple-2",
            "",
            "- [1] read completed /home/kim/shed/inventory.md → 812 chars (41 input chars)",
            "",
            "- [2] shell error ls /nowhere → 0 chars [Tool error] No such directory (640 error chars total) (22 input chars)",
            "",
            "- [3] custom.thing running  → 5 chars (2 input chars)",
            "",
            longReply,
            "",
            "## #9 idle · 03-04 09:20",
            "",
            "Outcome: succeeded");
        var reading = OpenCodeSessionToolData.ParseReading(output);
        Check(reading is { Kind: OpenCodeSessionReadKind.Messages, Title: "Tidy the garden shed", SessionId: "ses_shed01", Directory: "/home/kim/shed", Notice: null }
            && reading.Scope == "第 7–9 条，共 9 条" && reading.Brief == "第 7–9 条，共 9 条" && reading.Notes.Count == 0 && reading.Facts.Count == 0, "listing: heading, scope and row summary");
        var entries = reading!.Entries;
        Check(entries.Select(entry => (entry.Number, entry.Type)).SequenceEqual(new[] { (7, "user"), (8, "assistant"), (9, "idle") }), "listing: message numbers and types");
        Check(entries[0].Time == "03-04 09:15" && entries[0].Model is null && entries[1].Model == "maple-2"
            && OpenCodeSessionToolData.EntryLabel(entries[1]) == "第 8 条 · 助手 · 03-04 09:16 · maple-2", "listing: time, model and message label");
        Check(entries[0].Segments.Count == 1 && entries[0].Segments[0].Text == "Please sort the **seed packets**.\n\n- [ ] and keep this list as text",
            "listing: a prompt keeps its blank lines and list items as Markdown");
        var calls = entries[1].Segments;
        Check(calls.Count == 4 && calls[0].Tool == new OpenCodeSessionToolCall("read", "completed", null, "/home/kim/shed/inventory.md"), "listing: tool line becomes name, status and target");
        Check(calls[1].Tool is { Name: "shell", Failed: true, Detail: "No such directory", Target: "ls /nowhere" }, "listing: failed tool keeps its error without the bookkeeping");
        Check(calls[2].Tool is { Name: "custom.thing", Running: true, Target: null }, "listing: empty preview and dotted tool name");
        Check(calls[3].Text == "Swept the floor HEADMARK and stacked the pots.\n\n*…（中间省略 1200 字，全文 1300 字）…*\n\nThe shelf is level again TAILMARK.",
            "listing: a shortened text keeps head and tail and says how much is missing");
        Check(entries[2].Segments.Single().Note == "结果：已完成", "listing: idle outcome becomes a localized fact");
        Check(!Shown(reading).Contains("session_read(", StringComparison.Ordinal), "listing: continuation recipes are not shown");

        // Cut by the output budget: the continuation is a note, never silently dropped.
        var cut = OpenCodeSessionToolData.ParseReading(Lines(ReaderHead, "", "Messages #2–#5 of 21", "", "## #2 assistant · 03-04 09:01 · maple-2", "", "Counted the trowels.", "",
            "Stopped at #3 of #2–#5 (output budget). Continue: " + Recipe("\"mode\":\"slice\",\"from\":3,\"limit\":3,\"detail\":\"brief\",\"maxChars\":2500")));
        Check(cut is { Entries.Count: 1, Scope: "第 2 条，共 21 条", Brief: "第 2 条，共 21 条 · 未读完" }
            && cut.Notes.Single() == "已达输出上限，第 3 条及之后的消息没有读出" && cut.Entries[0].Segments.Single().Text == "Counted the trowels.", "listing: output budget cut is stated in the row and the view");
        var oversized = OpenCodeSessionToolData.ParseReading(Lines(ReaderHead, "", "Messages #4–#6 of 21", "",
            "#4 renders to 9100 chars. Read individual parts: " + Recipe("\"mode\":\"message\",\"message\":4,\"maxChars\":2000"), "",
            "Stopped at #4 of #4–#6 (output budget). Continue: " + Recipe("\"mode\":\"slice\",\"from\":4") + "\n… [truncated]"));
        Check(oversized is { Entries.Count: 0, Notice: null, Brief: "第 4–6 条，共 21 条 · 未读完" } && oversized.Notes.SequenceEqual(new[]
            { "输出过长，末尾被截断", "第 4 条消息过长（9100 字），没有读出", "已达输出上限，第 4 条及之后的消息没有读出" }), "listing: an oversized first message and a truncated tail are both stated");

        // A type / tool filter leaves gaps in the numbers.
        var filtered = OpenCodeSessionToolData.ParseReading(Lines(ReaderHead, ReaderNotice, "History safety cap reached: showing the first 50,000 stored messages.", "",
            "Messages #3–#9 of 12", "", "## #3 user · 03-04 09:02", "", "First.", "", "## #9 user · unknown time", "", "Second."));
        Check(filtered is { Entries.Count: 2, Scope: "2 条消息（第 3–9 条之间），共 12 条" } && filtered.Entries[1].Time is null
            && filtered.Notes.SequenceEqual(new[] { "后台服务不可用，只读到了当前上下文（最近一次压缩之前的消息不在内）", "消息太多，只读了最早的 50,000 条" }),
            "listing: filtered numbers, unknown time and the server's notices");
        Check(OpenCodeSessionToolData.ParseReading(Lines(ReaderHead, "", "Messages: 0 of 12.", "No conversation messages match these filters.")) is
            { Kind: OpenCodeSessionReadKind.Messages, Notice: "没有符合筛选条件的消息", Brief: "没有符合条件的消息", Entries.Count: 0 }, "listing: empty filter result");

        // Message types beyond user and assistant, each with its trailing fact; an unknown type is shown as printed.
        var types = OpenCodeSessionToolData.ParseReading(Lines(ReaderHead, "", "Messages #1–#8 of 8", "",
            "## #1 compaction · 03-04 08:00", "", "Earlier: the door was fixed.", "", "Compaction: completed", "",
            "## #2 shell · 03-04 08:01", "", "Shell: completed · exit 3", "",
            "## #3 agent-switched · 03-04 08:02", "", "Agent: build → plan", "",
            "## #4 model-switched · 03-04 08:03", "", "Model: maple-1 → maple-2", "",
            "## #5 location-switched · 03-04 08:04", "", "Location: {\"directory\":\"/a\"} → {\"directory\":\"/b\"}", "",
            "## #6 synthetic · 03-04 08:05", "", "Outcome: this line is text here, not an idle fact", "",
            "## #7 hologram · 03-04 08:06", "", "A type nobody has seen.", "",
            "## #8 assistant · 03-04 08:07 · maple-2", "", "[Assistant error] The model went quiet"));
        Check(types is { Entries.Count: 8 } && types.Entries.Select(entry => OpenCodeSessionToolData.TypeLabel(entry.Type)).SequenceEqual(new[]
            { "上下文压缩", "Shell", "切换智能体", "切换模型", "切换目录", "自动消息", "hologram", "助手" }), "listing: every message type has a label, unknown ones stay as printed");
        Check(types!.Entries[0].Segments.Select(segment => segment.Text ?? segment.Note).SequenceEqual(new[] { "Earlier: the door was fixed.", "压缩已完成" })
            && types.Entries[1].Segments.Single().Note == "状态：已完成 · 退出码 3" && types.Entries[2].Segments.Single().Note == "智能体：build → plan"
            && types.Entries[3].Segments.Single().Note == "模型：maple-1 → maple-2" && types.Entries[4].Segments.Single().Note!.StartsWith("位置：{", StringComparison.Ordinal),
            "listing: trailing facts per message type");
        Check(types.Entries[5].Segments.Single().Text == "Outcome: this line is text here, not an idle fact" && types.Entries[7].Segments.Single().Error == "The model went quiet",
            "listing: a fact prefix only counts on its own message type; message error kept");

        // A header quoted inside message text does not start a message: numbers only go up, within the stated range.
        var quoted = OpenCodeSessionToolData.ParseReading(Lines(ReaderHead, "", "Messages #5–#6 of 6", "", "## #5 assistant · 03-04 10:00 · maple-2", "",
            "The other session printed:", "", "## #2 user · 01-01 00:00", "", "## #40 user · 01-01 00:00", "", "and stopped.", "", "## #6 idle · 03-04 10:01", "", "Outcome: interrupted"));
        Check(quoted is { Entries.Count: 2 } && quoted.Entries[0].Segments.Single().Text!.Contains("## #2 user", StringComparison.Ordinal)
            && quoted.Entries[0].Segments.Single().Text!.EndsWith("and stopped.", StringComparison.Ordinal) && quoted.Entries[1].Segments.Single().Note == "结果：已中断",
            "listing: quoted message headers stay inside the text");

        // CRLF transport: same result.
        var windows = OpenCodeSessionToolData.ParseReading(output.Replace("\n", "\r\n", StringComparison.Ordinal));
        Check(windows is { Entries.Count: 3, Scope: "第 7–9 条，共 9 条" } && windows.Entries[1].Segments.Count == 4, "listing: CRLF output parses the same");
    }

    // ------------------------------------------------------------------ detail=full / tool filter

    private static void ReaderFullDetail()
    {
        var input = "{\n  \"command\": \"ls shed\"\n}";
        // The payload itself contains blank lines and something that looks like the next message.
        var result = "pots\n\n## #4 assistant · 01-01 00:00\n\n- [9] fake completed x → 1 chars (1 input chars)\n\nrakes";
        var metadata = "{\n  \"exit\": 0\n}";
        var longOutput = "first lines FULLHEAD\n… [9000 chars omitted] …\nlast lines FULLTAIL\n(15000 chars total). Read: " + Recipe("\"mode\":\"message\",\"message\":3,\"part\":5");
        var output = Lines(ReaderHead, "", "Messages #3–#4 of 4", "",
            "## #3 assistant · 03-04 11:00 · maple-2", "",
            "### [1] reasoning", "**Plan**", "", "Look before sweeping.", "",
            "### [2] shell completed", "Input (" + input.Length + " chars):", input, "Output (" + result.Length + " chars):", result, "",
            "Metadata:", metadata, "",
            "Now the summary text.", "",
            "### [5] shell error [Tool error] exit 2", "Input (2 chars):", "{}", "Output (15000 chars):", longOutput, "",
            "### [6] file", "{", "  \"mime\": \"image/png\"", "}", "",
            "## #4 assistant · 03-04 11:02 · maple-2", "",
            "### [1] shell completed", "Input (2 chars):", "{}", "Output (0 chars):", "");
        var reading = OpenCodeSessionToolData.ParseReading(output);
        Check(reading is { Kind: OpenCodeSessionReadKind.Messages, Entries.Count: 2, Scope: "第 3–4 条，共 4 条" }, "full detail: two messages despite a look-alike header inside an output");
        var parts = reading!.Entries[0].Segments;
        Check(parts.Count == 5 && parts[0] is { Label: "思考", Text: "**Plan**\n\nLook before sweeping." }, "full detail: reasoning is a named part with its blank lines");
        Check(parts[1].Tool is { Name: "shell", Status: "completed", Detail: null } first && first.Input == input && first.Output == result && first.Extra == metadata,
            "full detail: input and output cut by their declared lengths, metadata attached");
        Check(parts[2].Text == "Now the summary text.", "full detail: text after a tool block");
        Check(parts[3].Tool is { Failed: true, Detail: "exit 2", Input: "{}" } second
            && second.Output == "first lines FULLHEAD\n…（中间省略 9000 字，全文 15000 字）…\nlast lines FULLTAIL", "full detail: a shortened output ends at the plugin's terminator and says what is missing");
        Check(parts[4] is { Label: "file" } other && other.Text!.Contains("image/png", StringComparison.Ordinal), "full detail: an unknown part type is kept under its printed name");
        Check(reading.Entries[1].Segments.Single().Tool is { Output: "", Input: "{}", HasPayload: true }, "full detail: an empty output is an empty output");
        Check(!Shown(reading).Contains("session_read(", StringComparison.Ordinal), "full detail: recipes are not shown");

        // tool filter: no legend, no text parts, payloads never shortened.
        var onlyTool = OpenCodeSessionToolData.ParseReading(Lines(ReaderHead, "", "Messages #2–#2 of 9", "", "## #2 assistant · 03-04 11:10 · maple-2", "",
            "### [3] write completed", "Input (" + input.Length + " chars):", input, "Output (4 chars):", "done"));
        Check(onlyTool is { Entries.Count: 1, Scope: "第 2 条，共 9 条" } && onlyTool.Entries[0].Segments.Single().Tool is { Name: "write", Output: "done" }, "tool filter listing");

        // A tool block whose lengths do not add up is not guessed at: it stays as text under its heading.
        var broken = OpenCodeSessionToolData.ParseReading(Lines(ReaderHead, "", "Messages #2–#2 of 9", "", "## #2 assistant · 03-04 11:10 · maple-2", "",
            "### [3] write completed", "Input (999 chars):", "{}", "Output (4 chars):", "done"));
        Check(broken is { Entries.Count: 1 } && broken.Entries[0].Segments.Single() is { Tool: null, Label: "write completed" } kept
            && kept.Text == "Input (999 chars):\n{}\nOutput (4 chars):\ndone", "full detail: an unreadable tool block is shown as text, not dropped");
    }

    // ------------------------------------------------------------------ mode=message

    private static void ReaderMessagePage()
    {
        var input = "{\n  \"path\": \"notes.md\"\n}";
        var metadata = "{\n  \"lines\": 3\n}";
        var output = Lines(ReaderHead, "",
            "## #12 assistant · 03-04 12:00 · maple-2", "Message ID: msg_abc · 4 parts", "",
            "### [1] reasoning", "Think first.", "",
            "### [2] text", "Here is the plan.", "", "### Not a part heading", "", "Second paragraph.", "",
            "### [3] read completed", "Input (" + input.Length + " chars):", input, "Metadata:", metadata, "Output (40 chars total; offset 0):", "line one", "", "line two", "",
            "(40 chars total; 22 remaining). Continue: " + Recipe("\"mode\":\"message\",\"message\":12,\"part\":3,\"offset\":18,\"maxChars\":2000"),
            "Then read part [4]: " + Recipe("\"mode\":\"message\",\"message\":12,\"part\":4,\"maxChars\":2000"));
        var reading = OpenCodeSessionToolData.ParseReading(output);
        Check(reading is { Kind: OpenCodeSessionReadKind.Message, Entries.Count: 1, Scope: "第 12 条消息 · 共 4 个部分", Brief: "第 12 条消息 · 未读完", Notice: null }
            && reading.Facts.Single() == new OpenCodeSessionFact("消息 ID", "msg_abc"), "message: scope, id and unfinished marker");
        var segments = reading!.Entries[0].Segments;
        Check(segments.Count == 3 && segments[0] is { Label: "思考", Text: "Think first." }
            && segments[1] is { Label: null, Text: "Here is the plan.\n\n### Not a part heading\n\nSecond paragraph." }, "message: parts in order; a heading inside the text does not split it");
        Check(segments[2].Tool is { Name: "read", Status: "completed" } tool && tool.Input == input && tool.Extra == metadata && tool.Output == "line one\n\nline two",
            "message: tool part with input, metadata and the paged output");
        Check(reading.Notes.SequenceEqual(new[] { "这一部分共 40 字，还有 22 字没有读出", "第 4 部分及之后的内容没有读出" }) && !Shown(reading).Contains("session_read(", StringComparison.Ordinal),
            "message: what was left unread is stated without the recipe");

        // One part, read from an offset, with a tool error.
        var paged = OpenCodeSessionToolData.ParseReading(Lines(ReaderHead, "", "## #12 assistant · 03-04 12:00 · maple-2", "Message ID: msg_abc · 4 parts", "",
            "### [3] read error", "[Tool error] disk full", "Output (40 chars total; offset 18):", "twenty-two characters!"));
        Check(paged is { Brief: "第 12 条消息" } && paged.Entries[0].Segments[0].Tool is { Failed: true, Detail: "disk full", Input: null, Output: "twenty-two characters!" }
            && paged.Entries[0].Segments[1].Note == "输出从第 18 字开始" && paged.Notes.Count == 0, "message: a later page of one part");

        // A message without parts prints its fact; a message error sits under the header.
        var idle = OpenCodeSessionToolData.ParseReading(Lines(ReaderHead, "", "## #13 idle · 03-04 12:05", "Message ID: msg_idle · 0 parts", "", "Outcome: failed"));
        Check(idle is { Scope: "第 13 条消息 · 共 0 个部分" } && idle.Entries[0].Segments.Single().Note == "结果：失败", "message: idle message with its outcome");
        var failed = OpenCodeSessionToolData.ParseReading(Lines(ReaderHead, "", "## #14 assistant · 03-04 12:06 · maple-2", "Message ID: msg_err · 1 parts", "[Assistant error] quota used up", "",
            "### [1] text", "Half an answer."));
        Check(failed is { Entries.Count: 1 } && failed.Entries[0].Segments.Select(segment => segment.Error ?? segment.Text).SequenceEqual(new[] { "quota used up", "Half an answer." }),
            "message: assistant error line under the header");

        // Not found (the deployed server answers this for a number that arrived as a string) and a missing part.
        var missing = OpenCodeSessionToolData.ParseReading(Lines(ReaderHead, "", "Message not found: 3. This history has 21 messages."));
        Check(missing is { Kind: OpenCodeSessionReadKind.Message, Brief: "未找到消息 3", Notice: "没有找到消息 3（这个会话共有 21 条消息）", Entries.Count: 0 }, "message: not found");
        Check(OpenCodeSessionToolData.ParseReading(Lines(ReaderHead, "", "Message #5 has 3 parts; part 9 does not exist.")) is
            { Brief: "第 5 条消息没有第 9 部分", Notice: "第 5 条消息只有 3 个部分，没有第 9 部分" }, "message: missing part");
    }

    // ------------------------------------------------------------------ mode=search

    private static void ReaderSearch()
    {
        var output = Lines(ReaderHead, "",
            "48 hits in 9 matching messages for \"seed \\\"box\\\"\". Showing up to 3, newest first.", "",
            "#20 assistant [4] text", "put every seed \"box\" on the top shelf and label", "",
            "#18 assistant [2] opencode.shell.output", "seed \"box\" 1 seed \"box\" 2", "",
            "#3 user text", "where is the seed \"box\"", "",
            "45 more hits. Increase limit (up to 200) or read a numbered message/part.");
        var reading = OpenCodeSessionToolData.ParseReading(output);
        Check(reading is { Kind: OpenCodeSessionReadKind.Search, Query: "seed \"box\"", Brief: "搜索“seed \"box\"”：48 处命中", Scope: "48 处命中 · 9 条消息", Notice: null, Hits.Count: 3 },
            "search: query, totals and row summary");
        var hits = reading!.Hits;
        Check(hits[0] == new OpenCodeSessionHit(20, "assistant", null, "text", "put every seed \"box\" on the top shelf and label") && OpenCodeSessionToolData.HitLabel(hits[0]) == "正文",
            "search: hit in message text");
        Check(hits[1] is { Number: 18, Tool: "opencode.shell", Field: "output" } && OpenCodeSessionToolData.HitLabel(hits[1]).EndsWith("的输出", StringComparison.Ordinal)
            && hits[2] is { Number: 3, Type: "user", Tool: null }, "search: hit in a tool output and in a user message");
        Check(reading.Notes.Single() == "还有 45 处命中没有列出", "search: unlisted hits are stated");
        Check(OpenCodeSessionToolData.HitRuns("The Rake and the rake.", "rake").SequenceEqual(new[] { ("The ", false), ("Rake", true), (" and the ", false), ("rake", true), (".", false) })
            && OpenCodeSessionToolData.HitRuns("no match here", "rake").SequenceEqual(new[] { ("no match here", false) })
            && OpenCodeSessionToolData.HitRuns("rake", null).SequenceEqual(new[] { ("rake", false) }) && OpenCodeSessionToolData.HitRuns("", "rake").Count == 0,
            "search: the matched text can be emphasised, in the snippet's own casing");

        var budget = OpenCodeSessionToolData.ParseReading(Lines(ReaderHead, "", "5 hits in 2 matching messages for \"rake\". Showing up to 20, newest first.", "",
            "#9 compaction summary", "the rake was moved", "", "Search output budget reached. Read this hit: " + Recipe("\"mode\":\"message\",\"message\":8,\"part\":1,\"maxChars\":2200"), "",
            "A line from a newer server."));
        Check(budget is { Hits.Count: 1 } && OpenCodeSessionToolData.HitLabel(budget.Hits[0]) == "压缩摘要"
            && budget.Notes.SequenceEqual(new[] { "已达输出上限，其余命中没有列出", "A line from a newer server." }), "search: budget cut stated, an unknown line kept as printed");
        Check(OpenCodeSessionToolData.ParseReading(Lines(ReaderHead, "", "0 hits in 0 matching messages for \"hoe\". Showing up to 20, newest first.")) is
            { Brief: "搜索“hoe”：没有命中", Notice: "没有找到“hoe”", Hits.Count: 0, Scope: null }, "search: no hits");
    }

    // ------------------------------------------------------------------ mode=summary (resume brief)

    private static void ReaderSummary()
    {
        var prompt = Lines("Tidy the shed before spring.", "", "## Why", "The mower no longer fits.", "", "### #99", "is not a prompt heading here",
            "… [800 chars omitted] …", "(1100 chars total). Read: " + Recipe("\"mode\":\"message\",\"message\":1"));
        var output = Lines("# Tidy the garden shed", "Session: ses_shed01", "Directory: /home/kim/shed", "Parent: ses_parent9",
            "Created: 2026-03-04 08:00 · Updated: 2026-03-04 12:30",
            "21 messages (user: 2, assistant: 18, idle: 1)",
            "Message time range: 2026-03-04 08:00 – 2026-03-04 12:30",
            "Agent: gardener · Model: maple-2 · Cost: $0.05",
            "Tokens: {\"input\":197721,\"output\":8932,\"reasoning\":0,\"cache\":{\"read\":1808768,\"write\":0}}",
            "How it ended: assistant #20 finish=stop; idle #21 outcome=succeeded",
            "Unfinished tool calls in last assistant #20: [3] shell running",
            "Active context starts at #6",
            "Weather: sunny",
            "",
            "## User prompts", "### #1", prompt, "", "### #14", "Now label the shelves.", "",
            "Omitted user prompts: #5–#9, #11. Read all: " + Recipe("\"mode\":\"slice\",\"from\":1,\"type\":\"user\",\"detail\":\"full\",\"maxChars\":60000"), "",
            "## Latest todo list (#19)", "- [x] Sweep the floor", "- [~] Sort the seed packets", "- [ ] Oil the hinges", "- [-] Paint the door", "",
            "## Questions answered", "- #4 Keep the old paint?", "  Answer: [\"Throw it away\"]", "- #8 Which shelf?", "  Answer: {\"custom\":true}", "",
            "## Subagents",
            "- ses_child1 · scout · Count the pots · and pans · failed · 2026-03-04 09:30 · dispatch #6–#7: count everything · result #9",
            "- dispatch #10 [2] · scout · Measure the door · child ID not recorded · error",
            "+3 more. Read: " + Recipe("\"mode\":\"slice\",\"from\":1,\"tool\":\"subagent\",\"detail\":\"full\""), "",
            "## Files written or edited", "- /home/kim/shed/inventory.md — 3 calls, last #12", "- /home/kim/shed/plan — draft.md — 1 call, last #15",
            "+2 more. Read: " + Recipe("\"mode\":\"slice\",\"from\":1,\"detail\":\"full\",\"tool\":\"write\"") + " (also tool:\"edit\" / \"apply_patch\").", "",
            "## Running summaries", "Latest compaction (#6):", "The floor was swept SUMMARYMARK.", "… [400 chars omitted] …", "(900 chars total). Read: " + Recipe("\"mode\":\"message\",\"message\":6"),
            "- #11 [2] m00001–m00040 shed", "", "### #11 m00001–m00040 shed", "Pots are stacked.", "",
            "All running summaries: " + Recipe("\"mode\":\"slice\",\"from\":1,\"tool\":\"compress\",\"detail\":\"full\",\"maxChars\":60000"), "",
            "## Last steps (#20–#21)", "Messages #20–#21 of 21",
            "Any part in full: session_read({\"sessionID\":\"ses_shed01\",\"mode\":\"message\",\"message\":N,\"part\":P}) — N is the #number, P the [index] in front of a tool call.", "",
            "## #20 assistant · 03-04 12:29 · maple-2", "", "All done LASTMARK.", "",
            "Stopped at #21 of #20–#21 (output budget). Continue: " + Recipe("\"mode\":\"slice\",\"from\":21,\"limit\":1"), "",
            "## Read more",
            "Message: " + Recipe("\"mode\":\"message\",\"message\":21"),
            "Slice: " + Recipe("\"mode\":\"slice\",\"from\":2,\"limit\":20,\"detail\":\"full\""),
            "Search: " + Recipe("\"mode\":\"search\",\"query\":\"keyword\""),
            "Tool filter: " + Recipe("\"mode\":\"slice\",\"from\":1,\"tool\":\"compress\",\"detail\":\"full\",\"maxChars\":60000"));
        var reading = OpenCodeSessionToolData.ParseReading(output);
        Check(reading is { Kind: OpenCodeSessionReadKind.Summary, Title: "Tidy the garden shed", Scope: "21 条消息", Brief: "概要 · 21 条消息", Notice: null, Entries.Count: 0 }, "summary: kind and row summary");
        var facts = reading!.Facts.ToDictionary(fact => fact.Label.Length > 0 ? fact.Label : "?", fact => fact.Value);
        Check(facts["父会话"] == "ses_parent9" && facts["创建"] == "2026-03-04 08:00" && facts["更新"] == "2026-03-04 12:30" && facts["消息"] == "21 条（用户 2、助手 18、运行结束 1）"
            && facts["消息时间"] == "2026-03-04 08:00 – 2026-03-04 12:30" && facts["智能体"] == "gardener" && facts["模型"] == "maple-2" && facts["费用"] == "$0.05",
            "summary: header facts");
        Check(facts["Token"] == "输入 197,721 · 输出 8,932 · 缓存读取 1,808,768" && facts["结束方式"] == "已完成 · 助手在第 20 条正常结束"
            && facts["未完成的工具"] == "终端（运行中）" && facts["当前上下文"] == "从第 6 条开始" && facts["?"] == "Weather: sunny", "summary: tokens, ending, unfinished tools; an unknown header line is kept");
        Check(reading.Sections.Select(section => section.Title).SequenceEqual(new[] { "用户消息", "最新 To Do", "回答过的提问", "子智能体", "写入或修改过的文件", "阶段摘要", "最后几步" }),
            "summary: sections in order, the agent's Read more block left out");
        var prompts = reading.Sections[0];
        Check(prompts.Entries.Select(entry => entry.Number).SequenceEqual(new[] { 1, 14 }) && prompts.Entries[0].Type == "user"
            && prompts.Entries[0].Segments.Single().Text == "Tidy the shed before spring.\n\n## Why\nThe mower no longer fits.\n\n### #99\nis not a prompt heading here\n\n*…（中间省略 800 字，全文 1100 字）…*"
            && prompts.Entries[1].Segments.Single().Text == "Now label the shelves." && prompts.Notes.Single() == "没有列出的用户消息：#5–#9, #11",
            "summary: prompts split only on their own numbered headings; headings inside a prompt stay in it");
        var todos = reading.Sections[1];
        Check(todos.Todos.Select(todo => todo.Status).SequenceEqual(new[] { "completed", "in_progress", "pending", "cancelled" }) && todos.Todos[1].Content == "Sort the seed packets"
            && OpenCodeSessionToolData.SectionDigest(todos) == "1/4 完成 · 来自第 19 条消息", "summary: to do list and its digest");
        Check(reading.Sections[2].Rows.SequenceEqual(new[]
            { new OpenCodeSessionRow("Keep the old paint?", "回答：Throw it away · 第 4 条"), new OpenCodeSessionRow("Which shelf?", "回答：{\"custom\":true} · 第 8 条") }), "summary: answered questions");
        var agents = reading.Sections[3];
        Check(agents.Rows[0] == new OpenCodeSessionRow("Count the pots · and pans", "scout · 失败 · 2026-03-04 09:30 · 派发：#6–#7: count everything · 结果在第 9 条 · ses_child1", true)
            && agents.Rows[1] == new OpenCodeSessionRow("Measure the door", "scout · 失败 · 第 10 条派发 · 没有记录子会话", true) && agents.Notes.Single() == "还有 3 个子智能体没有列出",
            "summary: subagent rows keep a title that contains the separator, and flag failures");
        var files = reading.Sections[4];
        Check(files.Rows.SequenceEqual(new[] { new OpenCodeSessionRow("/home/kim/shed/inventory.md", "3 次 · 最后一次在第 12 条消息"), new OpenCodeSessionRow("/home/kim/shed/plan — draft.md", "1 次 · 最后一次在第 15 条消息") })
            && files.Notes.Single() == "还有 2 个文件没有列出" && OpenCodeSessionToolData.SectionDigest(files) == "2 个", "summary: written files");
        var running = reading.Sections[5].Text!;
        Check(running.Contains("**最近一次上下文压缩（第 6 条）**", StringComparison.Ordinal) && running.Contains("SUMMARYMARK", StringComparison.Ordinal)
            && running.Contains("（中间省略 400 字）", StringComparison.Ordinal) && running.Contains("### #11 m00001–m00040 shed\nPots are stacked.", StringComparison.Ordinal), "summary: running summaries kept as text");
        var steps = reading.Sections[6];
        Check(steps.Entries.Single().Number == 20 && steps.Caption == "第 20 条，共 21 条" && steps.Notes.Single() == "已达输出上限，第 21 条及之后的消息没有读出"
            && OpenCodeSessionToolData.SectionDigest(steps) == "第 20 条，共 21 条", "summary: last steps are a listing with its own cut note");
        var shown = Shown(reading);
        Check(!shown.Contains("session_read(", StringComparison.Ordinal) && new[] { "SUMMARYMARK", "LASTMARK", "Oil the hinges", "Weather: sunny" }.All(mark => shown.Contains(mark, StringComparison.Ordinal)),
            "summary: no recipe shown, no content lost");

        // A Read more block that is not just recipes is kept; a section cut by its budget says so.
        var odd = OpenCodeSessionToolData.ParseReading(Lines("# T", "Session: ses_t", "Directory: unknown", "Parent: none", "0 messages (none)", "Agent: unknown · Model: unknown · Cost: unknown",
            "How it ended: no assistant response", "",
            "## Files written or edited", "- a.txt — 1 call, last #2", "- b.txt — 2 calls, la", "… [5200 chars total; section truncated]. Read: session_read({\"sessionID\":\"ses_t\",\"mo", "",
            "No conversation messages in this session.", "",
            "## Read more", "Message: " + Recipe("\"mode\":\"message\",\"message\":1"), "Ask the owner first."));
        Check(odd is { Kind: OpenCodeSessionReadKind.Summary, Directory: null, Brief: "概要 · 0 条消息", Notice: null } && odd.Facts.Select(fact => fact.Label).SequenceEqual(new[] { "消息", "结束方式" })
            && odd.Facts[1].Value == "没有助手回复" && odd.Notes.Single() == "这个会话还没有对话消息", "summary: unknown values hidden, empty session stated");
        Check(odd!.Sections.Count == 2 && odd.Sections[0].Rows.Count == 1 && odd.Sections[0].Text == "- b.txt — 2 calls, la" && odd.Sections[0].Notes.Single() == "这一节过长，已截断"
            && odd.Sections[1] is { Title: "继续阅读" } more && more.Text!.Contains("Ask the owner first.", StringComparison.Ordinal), "summary: a cut section and a non-recipe Read more block are kept");
        Check(OpenCodeSessionToolData.ParseReading(Lines("# T", "Session: ses_t", "Directory: /d", "Parent: none", "0 messages (none)", "", "No conversation messages in this session.", "",
            "## Read more", "Search: " + Recipe("\"mode\":\"search\",\"query\":\"keyword\""))) is { Sections.Count: 0, Notice: "这个会话还没有对话消息" }, "summary: an empty session is a notice");
    }

    // ------------------------------------------------------------------ fallbacks

    private static void ReaderFallbacks()
    {
        // The 0.1.2 layout (blank line after the title) is not a 0.2.0 answer, and the other way round.
        Check(OpenCodeSessionToolData.ParseReading(ReadOutput) is null && OpenCodeSessionToolData.ParseRead(ReadOutput, "recent") is { Turns.Count: 2 }, "0.1.2 output is read by the 0.1.2 parser only");
        foreach (var modern in new[]
        {
            Lines(ReaderHead, "", "Messages #1–#1 of 1", "", "## #1 user · 03-04 09:15", "", "hi"),
            Lines(ReaderHead, "", "2 hits in 1 matching messages for \"a\". Showing up to 20, newest first.", "", "#1 user text", "a a"),
            Lines(ReaderHead, "", "## #1 user · 03-04 09:15", "Message ID: msg_1 · 1 parts", "", "### [1] text", "hi"),
            Lines(ReaderHead, "Parent: none", "1 messages (user: 1)", "", "## Read more", "Search: " + Recipe("\"mode\":\"search\",\"query\":\"keyword\"")),
        })
            Check(OpenCodeSessionToolData.ParseRead(modern, "recent") is null && OpenCodeSessionToolData.ParseReading(modern) is not null, "0.2.0 output is read by the 0.2.0 parser only");

        // Unrecognised shapes keep the generic view: a missing landmark is never papered over.
        foreach (var unknown in new[]
        {
            "plain text",
            Lines("# T", "Session: ses_t", "", "Messages #1–#1 of 1"),                                  // no Directory line
            Lines(ReaderHead, "", "Something the client has never seen."),                               // unknown body
            Lines(ReaderHead, "", "Messages #1–#2 of 2", "", "A paragraph before any message header."),   // listing without a message header
            Lines(ReaderHead, "", "## #1 user · 03-04 09:15", "", "hi"),                                 // message header without the Message ID line
            Lines(ReaderHead, "", "3 hits for \"a\"."),                                                  // search line in another wording
            Lines(ReaderHead, "Parent: none", "", "Some new block", "", "## User prompts", "### #1", "hi"), // brief that does not open with a section
            Lines("# T", "", "Session: ses_t", "Directory: /d", "", "Messages #1–#1 of 1"),              // 0.1.2 heading, 0.2.0 body
        })
            Check(OpenCodeSessionToolData.ParseReading(unknown) is null && OpenCodeSessionToolData.ParseRead(unknown, "recent") is null, "unrecognised output falls back: " + unknown.Split('\n')[^1]);
        Check(OpenCodeSessionToolData.ParseReading(null) is null && OpenCodeSessionToolData.ParseReading("  ") is null, "empty output falls back");

        // Whole-call failures the plugin words itself.
        Check(OpenCodeSessionToolData.ParseReading("Session read is unavailable: ses_x\nconnect ECONNREFUSED") is
            { Notice: "暂时无法读取这个会话", Brief: "无法读取这个会话", SessionId: "ses_x" } down && down.Facts.Single().Value == "connect ECONNREFUSED", "unavailable read keeps the server's reason");
        Check(OpenCodeSessionToolData.ParseReading("Invalid session_read input: limit: Too big") is { Brief: "调用参数无效" } invalid && invalid.Facts.Single().Value == "limit: Too big", "invalid input");
        Check(OpenCodeSessionToolData.ParseRead("Session not found: ses_x\n" + ReaderNotice) is { SessionId: "ses_x", Notice: "未找到这个会话" }, "0.2.0 not-found with the service notice");
        Check(OpenCodeSessionToolData.ParseRead(Lines(ReaderHead, "", "No conversation messages in this session.")) is { Title: "Tidy the garden shed", Notice: "这个会话还没有对话消息" },
            "0.2.0 empty session");
    }

    // ------------------------------------------------------------------ rows

    private static void ReaderRows()
    {
        OpenCodeToolRowModel Row(object input, string output, object metadata) => OpenCodeToolRowPresentation.Build(Tool("session_read", "completed", input, output, metadata));
        var listing = Lines(ReaderHead, "", "Messages #19–#21 of 21", "", "## #19 assistant · 03-04 09:15 · maple-2", "", "a", "", "## #20 assistant · 03-04 09:16 · maple-2", "", "b", "",
            "## #21 idle · 03-04 09:17", "", "Outcome: succeeded");
        var recent = Row(new { sessionID = "ses_shed01", mode = "recent", limit = 3 }, listing, new { sessionID = "ses_shed01", title = "Tidy the garden shed", mode = "recent", total = 21, count = 3 });
        Check(recent.Name == "读取会话" && recent.Target == "Tidy the garden shed" && recent.Summary == "第 19–21 条，共 21 条" && recent.RawToolLabel.Length == 0, "row: recent");
        Check(OpenCodeToolDetailBuiltinData.Resolve(recent) == OpenCodeBuiltinToolView.SessionRead, "row: 0.2.0 read keeps the dedicated view");
        Check(Row(new { sessionID = "ses_shed01", mode = "recent" }, listing, new { }).Target == "Tidy the garden shed", "row: title from the output when metadata lacks it");
        var brief = Row(new { sessionID = "ses_shed01" }, Lines(ReaderHead, "Parent: none", "21 messages (user: 1, assistant: 20)", "", "## Read more", "Search: " + Recipe("\"mode\":\"search\"")),
            new { title = "Tidy the garden shed", mode = "summary", total = 21, count = 21 });
        Check(brief.Summary == "概要 · 21 条消息", "row: summary");
        Check(Row(new { sessionID = "ses_shed01", mode = "message", message = 20 }, Lines(ReaderHead, "", "## #20 assistant · 03-04 09:16 · maple-2", "Message ID: msg_20 · 1 parts", "", "### [1] text", "b"),
            new { title = "Tidy the garden shed", mode = "message", count = 1, message = 20 }).Summary == "第 20 条消息", "row: message");
        Check(Row(new { sessionID = "ses_shed01", mode = "message", message = "3" }, Lines(ReaderHead, "", "Message not found: 3. This history has 21 messages."),
            new { title = "Tidy the garden shed", mode = "message", count = 0 }).Summary == "未找到消息 3", "row: message not found");
        Check(Row(new { sessionID = "ses_shed01", mode = "search", query = "parentID" }, Lines(ReaderHead, "", "48 hits in 9 matching messages for \"parentID\". Showing up to 3, newest first.", "",
            "#20 assistant [20] text", "the parentID field"), new { title = "Tidy the garden shed", mode = "search", count = 9, hits = 48 }).Summary == "搜索“parentID”：48 处命中", "row: search");
        var lost = Row(new { sessionID = "ses_gone", mode = "recent" }, "Session not found: ses_gone", new { sessionID = "ses_gone", mode = "recent", count = 0, available = false });
        Check(lost.Target == "ses_gone" && lost.Summary == "未找到这个会话", "row: session not found");
        var unknown = Row(new { sessionID = "ses_shed01", mode = "recent" }, Lines(ReaderHead, "", "A format from the future."), new { title = "Tidy the garden shed" });
        Check(unknown.Target == "Tidy the garden shed" && unknown.Summary.Length == 0, "row: unrecognised output names the session and claims nothing");

        // The card tool has a name wherever a row or badge shows it.
        Check(OpenCodeToolRowPresentation.DisplayName("native_ui") == "原生卡片" && OpenCodeToolRowPresentation.DisplayName(" Native_UI ") == "原生卡片"
            && new OpenCodeToolRowModel { ToolName = "native_ui" }.RawToolLabel.Length == 0, "native_ui has a label and no raw-id badge");
    }

    // ------------------------------------------------------------------ session_list

    private static void ReaderList()
    {
        const string rows = "[\n  {\n    \"id\": \"ses_c1\",\n    \"title\": \"Count the pots\",\n    \"directory\": \"/home/kim/shed\",\n    \"parentID\": \"ses_shed01\",\n    \"agent\": \"scout\",\n"
            + "    \"outcome\": \"failed\",\n    \"created\": \"2026-03-04T09:00:00.000Z\",\n    \"updated\": \"2026-03-04T09:30:00.000Z\"\n  },\n"
            + "  {\n    \"id\": \"ses_c2\",\n    \"title\": \"Measure the door\",\n    \"directory\": \"unknown\",\n    \"parentID\": null,\n    \"agent\": null,\n    \"outcome\": \"succeeded\",\n"
            + "    \"created\": null,\n    \"updated\": null\n  },\n"
            + "  {\n    \"id\": \"ses_c3\",\n    \"title\": \"Paint\",\n    \"directory\": \"/home/kim/shed\",\n    \"parentID\": \"ses_shed01\",\n    \"agent\": \"painter\",\n    \"outcome\": \"interrupted\",\n"
            + "    \"created\": \"2026-03-04T09:00:00.000Z\",\n    \"updated\": \"not a date\"\n  }\n]";
        var list = OpenCodeSessionToolData.ParseList(rows + "\n\nPagination: {\"next\":\"cur_9\"}", null, "ses_shed01");
        Check(list is { Sessions.Count: 3, HasMore: true, Notice: null, Note: null, ParentSession: "ses_shed01", RootsOnly: false }, "list 0.2.0: rows, cursor and parent");
        var first = list!.Sessions[0];
        var stamp = new DateTimeOffset(2026, 3, 4, 9, 30, 0, TimeSpan.Zero);
        Check(first is { IsChild: true, Agent: "scout", Outcome: "failed", Trouble: "失败" } && first.Updated == stamp.ToUnixTimeMilliseconds(), "list 0.2.0: ISO update time, agent and outcome");
        Check(OpenCodeSessionToolData.DescribeUpdated(first.Updated, stamp.AddMinutes(5)) == "5 分钟前"
            && OpenCodeSessionToolData.DescribeUpdated(1700000000000, DateTimeOffset.FromUnixTimeMilliseconds(1700000000000).AddMinutes(5)) == "5 分钟前", "relative time for the ISO and the number form");
        Check(list.Sessions[1] is { IsChild: false, Agent: null, Trouble: null, Updated: null, Directory: null } && list.Sessions[2] is { Trouble: "已中断", Updated: null },
            "list 0.2.0: null parent is a main session; unknown directory and unreadable time are left out");
        Check(OpenCodeSessionToolData.ParseList(rows + "\n\nPagination: {}\n" + ReaderNotice) is { Sessions.Count: 3, HasMore: false, Note: "后台服务不可用，这份列表可能不完整" },
            "list 0.2.0: the service notice after the cursor is a remark, not a parse failure");

        var row = OpenCodeToolRowPresentation.Build(Tool("session_list", "completed", new { parentID = "ses_4f2a9c1e07bd5566", limit = 3 }, rows + "\n\nPagination: {}", new { count = 3 }));
        Check(row.Target == "ses_4f2a9c1e 的子会话" && row.Summary == "3 个会话 · 1 个失败 · 1 个已中断", "list row: whose subagents, and how many did not end well");
        Check(OpenCodeToolRowPresentation.Build(Tool("session_list", "completed", new { parentID = "null", search = "pots" }, "[]\n\nPagination: {}", new { })).Target == "“pots” · 仅主会话",
            "list row: root sessions only");
        Check(OpenCodeSessionToolData.List(row) is { ParentSession: "ses_4f2a9c1e07bd5566" } && OpenCodeSessionToolData.ParseList("[]\n\nPagination: {}", null, "null") is { RootsOnly: true, ParentSession: null },
            "list: parent argument carried to the view");
    }

    // ------------------------------------------------------------------ session_diff / mode=diff

    private static void ReaderDiff()
    {
        const string notRecorded = "Snapshot diffs are not recorded for this session.";
        var bare = OpenCodeSessionToolData.ParseChanges(notRecorded, 0, 0, 0);
        Check(bare is { State: OpenCodeSessionChangeState.NotRecorded, Brief: "未记录文件改动", Written.Count: 0, Notes.Count: 0 }, "diff: not recorded is not 'no changes'");
        var listed = OpenCodeSessionToolData.ParseChanges(Lines(ReaderNotice, "", notRecorded, "", "## Files written or edited", "- /home/kim/shed/inventory.md — 3 calls, last #12", "- notes.md — 1 call, last #4",
            "+5 more. Read: " + Recipe("\"mode\":\"slice\",\"from\":1,\"detail\":\"full\",\"tool\":\"write\"") + " (also tool:\"edit\" / \"apply_patch\")."), 0, 0, 0);
        Check(listed is { State: OpenCodeSessionChangeState.NotRecorded, Brief: "未记录文件改动 · 写入过 2 个文件" } && listed.Written[0] == new OpenCodeSessionRow("/home/kim/shed/inventory.md", "3 次 · 最后一次在第 12 条消息")
            && listed.Notes.SequenceEqual(new[] { "后台服务不可用，只读到了当前上下文（最近一次压缩之前的消息不在内）", "还有 5 个文件没有列出" }), "diff: files found another way are counted and listed");
        Check(OpenCodeSessionToolData.ParseChanges("No snapshot diff is recorded for src/a.cs.", 0) is { State: OpenCodeSessionChangeState.NoneForFile, File: "src/a.cs", Brief: "这个文件没有记录改动" }
            && OpenCodeSessionToolData.ParseChanges("Snapshot diffs are unavailable for this session: snapshots are disabled") is { State: OpenCodeSessionChangeState.Unavailable, Reason: "snapshots are disabled", Brief: "无法读取文件改动" }
            && OpenCodeSessionToolData.ParseChanges("Snapshot diffs are unavailable: the background service could not be read.") is { State: OpenCodeSessionChangeState.Unavailable },
            "diff: none for this file, unavailable with a reason, unavailable service");
        Check(OpenCodeSessionToolData.ParseChanges("No file diffs for this session.", 0, 0, 0) is { State: OpenCodeSessionChangeState.None, Brief: "没有文件改动" }
            && OpenCodeSessionToolData.ParseChanges("No file diffs available for this session in standalone mode.") is { State: OpenCodeSessionChangeState.Unavailable, Brief: "无法读取文件改动" },
            "diff 0.1.2: no diffs and standalone mode");
        Check(OpenCodeSessionToolData.ParseChanges("## a.txt (+1/-0)\n\n```text\n--- before\n\n+++ after\nx\n```", 1, 1, 0) is { State: OpenCodeSessionChangeState.Recorded, Brief: "1 个文件 · +1 −0" }
            && OpenCodeSessionToolData.ParseChanges("## a.txt (+?/-?)\n\n```text\n--- before\n\n+++ after\nx\n```", 2) is { Brief: "2 个文件" }, "diff: recorded patches are counted by the server's metadata");
        Check(OpenCodeSessionToolData.ParseChanges("Session not found: ses_x") is { State: OpenCodeSessionChangeState.NotFound, Brief: "未找到这个会话" }
            && OpenCodeSessionToolData.ParseChanges("Session read is unavailable: ses_x\nboom") is { State: OpenCodeSessionChangeState.Unavailable, Reason: "boom" }, "diff: session not found / unreadable");
        Check(OpenCodeSessionToolData.ParseChanges("Diffs were moved elsewhere.", 0) is null && OpenCodeSessionToolData.ParseChanges(notRecorded + "\n\nAn unknown block.", 0) is null
            && OpenCodeSessionToolData.ParseChanges("## a.txt (+1/-0)\n\n```text\n--- before\n\n+++ after\nx\n```", 0) is null && OpenCodeSessionToolData.ParseChanges(null, 0) is null,
            "diff: unrecognised answers claim nothing");

        var tool = OpenCodeToolRowPresentation.Build(Tool("session_diff", "completed", new { sessionID = "ses_shed01" }, notRecorded, new { sessionID = "ses_shed01", files = 0, additions = 0, deletions = 0, source = "history" }));
        Check(tool.Name == "查看会话差异" && tool.Summary == "未记录文件改动" && OpenCodeToolDetailBuiltinData.Resolve(tool) == OpenCodeBuiltinToolView.SessionDiff, "session_diff row no longer claims 'no file changes'");
        var unreadable = OpenCodeToolRowPresentation.Build(Tool("session_diff", "completed", new { sessionID = "ses_shed01" }, "A sentence from the future.", new { sessionID = "ses_shed01", files = 0 }));
        Check(unreadable.Summary.Length == 0, "session_diff row with an unknown answer and files: 0 says nothing");
        var mode = OpenCodeToolRowPresentation.Build(Tool("session_read", "completed", new { sessionID = "ses_shed01", mode = "diff" }, notRecorded + "\n\n## Files written or edited\n- notes.md — 1 call, last #4",
            new { sessionID = "ses_shed01", title = "Tidy the garden shed", mode = "diff", total = 21, files = 0, count = 0 }));
        Check(mode.Target == "Tidy the garden shed" && mode.Summary == "未记录文件改动 · 写入过 1 个文件" && OpenCodeSessionToolData.IsSessionDiff(mode) && OpenCodeSessionToolData.Reading(mode) is null,
            "session_read mode=diff row");
        var patched = OpenCodeToolRowPresentation.Build(Tool("session_read", "completed", new { sessionID = "ses_shed01", mode = "diff" }, "## a.txt (+1/-0)\n\n```text\n--- before\n\n+++ after\nx\n```",
            new { title = "Tidy the garden shed", mode = "diff", files = 1, additions = 1, deletions = 0, count = 1 }));
        Check(patched.Summary == "1 个文件 · +1 −0" && OpenCodeSessionToolData.Changes(patched) is { State: OpenCodeSessionChangeState.Recorded }, "session_read mode=diff with patches");
    }
    // ------------------------------------------------------------------ one parse per tool result

    private static void ReaderOneParse()
    {
        var input = new { sessionID = "ses_shed01", mode = "recent" };
        var listing = Lines(ReaderHead, "", "Messages #1–#2 of 2", "", "## #1 user · 03-04 09:15", "", "Where is the rake?", "", "## #2 assistant · 03-04 09:16 · maple-2", "", "Behind the door.");
        var part = Tool("session_read", "completed", input, listing, new { });
        var before = OpenCodeSessionToolData.Parses;
        var row = OpenCodeToolRowPresentation.Build(part);
        // No title in the metadata, so the target and the summary both need the 0.1.2 reader and then the 0.2.0 reader: each runs once.
        Check(row.Target == "Tidy the garden shed" && row.Summary == "第 1–2 条，共 2 条" && OpenCodeSessionToolData.Parses - before == 2, "one parse: building a row reads its output once per reader");

        // What the detail view and every later row request ask for comes from the remembered answer.
        before = OpenCodeSessionToolData.Parses;
        var reading = OpenCodeSessionToolData.Reading(row);
        for (var i = 0; i < 3; i++)
        {
            Check(OpenCodeSessionToolData.RowTarget(row) == "Tidy the garden shed" && OpenCodeSessionToolData.RowSummary(row) == "第 1–2 条，共 2 条"
                && OpenCodeSessionToolData.Read(row) is null && ReferenceEquals(OpenCodeSessionToolData.Reading(row), reading), "one parse: repeated requests return the same answer");
        }

        Check(reading is { Entries.Count: 2 } && OpenCodeSessionToolData.Parses == before, "one parse: the second and later requests for an output do not parse again");

        // Another presentation of the same part snapshot (here: marked as moved to the background) carries the same output string.
        var variant = OpenCodeToolRowPresentation.Build(part, manualBackground: true);
        Check(!ReferenceEquals(variant, row) && ReferenceEquals(variant.OutputText, row.OutputText) && ReferenceEquals(OpenCodeSessionToolData.Reading(variant), reading)
            && OpenCodeSessionToolData.Parses == before, "one parse: every presentation of one part snapshot shares the output string and its answer");

        // A new snapshot is a new string, even with the same text: it is read on its own.
        var again = OpenCodeToolRowPresentation.Build(Tool("session_read", "completed", input, listing, new { }));
        Check(!ReferenceEquals(again.OutputText, row.OutputText) && again.OutputText == row.OutputText && OpenCodeSessionToolData.Parses - before == 2
            && !ReferenceEquals(OpenCodeSessionToolData.Reading(again), reading) && OpenCodeSessionToolData.Reading(again)!.Brief == reading!.Brief, "one parse: a new snapshot is parsed for itself");

        // Two outputs never share a result; a tool that is still streaming gets an answer per snapshot.
        var longer = listing + "\n\n## #3 idle · 03-04 09:17\n\nOutcome: succeeded";
        var other = OpenCodeToolRowPresentation.Build(Tool("session_read", "completed", input, longer.Replace("#1–#2 of 2", "#1–#3 of 3", StringComparison.Ordinal), new { }));
        var growing = OpenCodeToolRowPresentation.Build(Tool("session_read", "running", input, listing[..listing.IndexOf("\n\n## #2", StringComparison.Ordinal)], new { }));
        Check(OpenCodeSessionToolData.Reading(other) is { Entries.Count: 3, Brief: "第 1–3 条，共 3 条" } && OpenCodeSessionToolData.Reading(growing) is { Entries.Count: 1, Brief: "第 1 条，共 2 条" }
            && OpenCodeSessionToolData.Reading(row) is { Entries.Count: 2 } && ReferenceEquals(OpenCodeSessionToolData.Reading(row), reading), "one parse: different outputs keep different answers");

        // The 0.1.2 reader, the list and the diff answer also depend on the call: the same output string with other arguments is read again.
        OpenCodeToolRowModel Model(string tool, object arguments, object metadata, string output)
            => new() { ToolName = tool, State = JsonSerializer.SerializeToElement(new { status = "completed", input = arguments, metadata }), OutputText = output };
        var empty = new string("[]\n\nPagination: {}".ToCharArray());
        var bySearch = Model("session_list", new { search = "pots" }, new { }, empty);
        var byParent = Model("session_list", new { parentID = "ses_p" }, new { }, empty);
        Check(OpenCodeSessionToolData.List(bySearch) is { Search: "pots", ParentSession: null } && OpenCodeSessionToolData.List(byParent) is { Search: null, ParentSession: "ses_p" }
            && OpenCodeSessionToolData.List(bySearch) is { Search: "pots", ParentSession: null }, "one parse: a list answer is not served for another search or parent");
        before = OpenCodeSessionToolData.Parses;
        Check(ReferenceEquals(OpenCodeSessionToolData.List(bySearch), OpenCodeSessionToolData.List(bySearch)) && OpenCodeSessionToolData.Parses == before, "one parse: the same list call is read once");
        var gone = new string("Session not found:".ToCharArray());
        Check(OpenCodeSessionToolData.Read(Model("session_read", new { sessionID = "ses_a", mode = "recent" }, new { }, gone)) is { SessionId: "ses_a", Mode: "recent" }
            && OpenCodeSessionToolData.Read(Model("session_read", new { sessionID = "ses_b", mode = "slice" }, new { }, gone)) is { SessionId: "ses_b", Mode: "slice" }
            && OpenCodeSessionToolData.Read(Model("session_read", new { sessionID = "ses_b", mode = "diff" }, new { }, gone)) is null, "one parse: a transcript is not served for another mode or session id");
        var sentence = new string("Snapshot diffs are not recorded for this session.".ToCharArray());
        Check(OpenCodeSessionToolData.Changes(Model("session_diff", new { sessionID = "ses_a" }, new { files = 0 }, sentence)) is { State: OpenCodeSessionChangeState.NotRecorded }
            && OpenCodeSessionToolData.Changes(Model("session_diff", new { sessionID = "ses_a" }, new { files = 2, additions = 5, deletions = 1 }, sentence)) is { State: OpenCodeSessionChangeState.Recorded, Brief: "2 个文件 · +5 −1" }
            && OpenCodeSessionToolData.Changes(Model("session_diff", new { sessionID = "ses_a" }, new { files = 0 }, sentence)) is { Brief: "未记录文件改动" }, "one parse: a diff answer is not served for other metadata counts");
    }
}
