using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentCode.Services.OpenCode;

namespace FluentCode.Pages.OpenCode;

/// <summary>One session returned by <c>session_list</c>.</summary>
/// <param name="Updated">Epoch milliseconds. session-reader 0.1.2 sends a number, 0.2.0 an ISO string; both end up here.</param>
/// <param name="Agent">The session's agent (0.2.0 only).</param>
/// <param name="Outcome">How the session's last run ended (0.2.0 only: succeeded / failed / interrupted); null = not stated.</param>
internal sealed record OpenCodeSessionListItem(string Id, string Title, string? Directory, bool IsChild, double? Updated, string? Agent = null, string? Outcome = null)
{
    /// <summary>"失败" / "已中断" for a session whose last run did not end well; null for a normal or still-open session.</summary>
    internal string? Trouble => Outcome?.ToLowerInvariant() switch
    {
        null or "succeeded" or "completed" or "success" or "unknown" => null,
        var other => OpenCodeStepRunPresentation.DescribeAsyncState(other),
    };
}

/// <param name="Notice">Localized notice when the server could not read any session list (null = a normal list).</param>
/// <param name="Parent">The <c>parentID</c> argument (0.2.0): a session id whose subagent sessions are listed, or the literal "null" for root sessions only.</param>
internal sealed record OpenCodeSessionList(IReadOnlyList<OpenCodeSessionListItem> Sessions, string? Search, bool HasMore, string? Notice, string? Parent = null)
{
    internal bool RootsOnly => Parent == "null";

    /// <summary>Localized remark on a list that was read but may be incomplete (0.2.0's active-context fallback).</summary>
    internal string? Note { get; init; }

    /// <summary>The session whose subagent sessions this list shows (null = an ordinary list).</summary>
    internal string? ParentSession => Parent is { Length: > 0 } && !RootsOnly ? Parent : null;

    /// <summary>The one directory every listed session shares (shown once in the header instead of on every row).</summary>
    internal string? SharedDirectory => Sessions.Count > 0 && Sessions.All(s => s.Directory is not null && s.Directory == Sessions[0].Directory)
        ? Sessions[0].Directory : null;
}

internal enum OpenCodeSessionSpeaker { User, Assistant, Compaction, Shell }

/// <summary>
/// A tool call in a transcript. 0.1.2 prints a badge (<c>[Tool: name (status)] error</c>) and never the payloads; 0.2.0
/// prints <c>- [i] name status preview → N chars</c>, and with detail=full the input, output and metadata as well.
/// </summary>
/// <param name="Detail">The error text of a failed call.</param>
/// <param name="Target">What the call was about (0.2.0's one-line preview: a path, a command, a query).</param>
/// <param name="Input">The printed input (0.2.0 full detail), null when not printed.</param>
/// <param name="Output">The printed output (0.2.0 full detail), null when not printed.</param>
/// <param name="Extra">The printed tool metadata (0.2.0 full detail), null when not printed.</param>
internal sealed record OpenCodeSessionToolCall(string Name, string Status, string? Detail, string? Target = null, string? Input = null, string? Output = null, string? Extra = null)
{
    internal bool Failed => Status is "error" or "failed";
    internal bool Running => Status is "running" or "pending";
    internal bool HasPayload => Input is not null || Output is not null || Extra is not null;
}

/// <summary>
/// Exactly one of <see cref="Text"/> (Markdown; with a <see cref="Label"/> it is a named part such as reasoning),
/// <see cref="Tool"/>, <see cref="Error"/> or <see cref="Note"/> (a short localized fact or "this was cut" line).
/// </summary>
internal sealed record OpenCodeSessionSegment(string? Text, OpenCodeSessionToolCall? Tool, string? Error, string? Note = null, string? Label = null);

internal sealed record OpenCodeSessionMessage(OpenCodeSessionSpeaker Speaker, IReadOnlyList<OpenCodeSessionSegment> Segments);

internal sealed record OpenCodeSessionTurn(int Number, IReadOnlyList<OpenCodeSessionMessage> Messages);

/// <param name="Scope">Localized description of how much of the session was read (null = not stated).</param>
/// <param name="Notice">Localized empty / unavailable / not-found state (null = a normal transcript).</param>
internal sealed record OpenCodeSessionTranscript(
    string? Title, string? SessionId, string? Directory, string? Mode, string? Scope,
    IReadOnlyList<OpenCodeSessionTurn> Turns, string? Notice, bool HasMore);

/// <summary>What a session-reader 0.2.0 <c>session_read</c> answer is, decided by its landmarks (never by the requested mode alone).</summary>
internal enum OpenCodeSessionReadKind { Summary, Messages, Message, Search }

/// <summary>One numbered message (<c>## #19 assistant · 11-16 04:45 · model</c>).</summary>
/// <param name="Type">The server's message type as printed (user, assistant, idle, compaction, shell, …).</param>
/// <param name="Time">Server-local "MM-DD HH:mm", null when the server did not know it.</param>
internal sealed record OpenCodeSessionEntry(int Number, string Type, string? Time, string? Model, IReadOnlyList<OpenCodeSessionSegment> Segments);

/// <summary>One search hit (<c>#20 assistant [20] text</c> + a one-line snippet).</summary>
/// <param name="Tool">The tool whose input or output matched; null when the hit is in message text.</param>
/// <param name="Field">text / reasoning / summary / input / output, as printed.</param>
internal sealed record OpenCodeSessionHit(int Number, string Type, string? Tool, string Field, string Snippet);

/// <summary>A two-line row of a resume brief section (a subagent, a written file, an answered question).</summary>
internal sealed record OpenCodeSessionRow(string Title, string? Caption, bool Failed = false);

/// <summary>A header fact of a resume brief. An empty <see cref="Label"/> is a line the client does not know, kept as printed.</summary>
internal sealed record OpenCodeSessionFact(string Label, string Value);

/// <summary>
/// One section of the resume brief. Whatever the section parser could not place stays in <see cref="Text"/>, so a
/// section never loses content; <see cref="Notes"/> are localized "this was cut / there is more" lines.
/// </summary>
internal sealed record OpenCodeSessionSection(
    string Title, string? Caption, IReadOnlyList<OpenCodeSessionEntry> Entries, IReadOnlyList<OpenCodeTodoItem> Todos,
    IReadOnlyList<OpenCodeSessionRow> Rows, string? Text, IReadOnlyList<string> Notes);

/// <summary>A parsed session-reader 0.2.0 <c>session_read</c> answer (summary / recent / slice / message / search).</summary>
/// <param name="Scope">Localized "how much was read" for the detail header.</param>
/// <param name="Brief">Localized row summary.</param>
/// <param name="Notes">Localized notices: the output was cut, the server read only the active context, …</param>
/// <param name="Notice">Localized whole-view state (no messages, message not found); null = normal content.</param>
internal sealed record OpenCodeSessionReading(
    OpenCodeSessionReadKind Kind, string? Title, string? SessionId, string? Directory, string? Scope, string Brief,
    IReadOnlyList<OpenCodeSessionFact> Facts, IReadOnlyList<OpenCodeSessionSection> Sections,
    IReadOnlyList<OpenCodeSessionEntry> Entries, IReadOnlyList<OpenCodeSessionHit> Hits,
    IReadOnlyList<string> Notes, string? Notice, string? Query = null);

internal enum OpenCodeSessionChangeState
{
    /// <summary>Patches were returned.</summary>
    Recorded,
    /// <summary>0.1.2: the session really has no file diffs.</summary>
    None,
    /// <summary>0.2.0: no snapshot diff is recorded (which is not the same as "nothing changed").</summary>
    NotRecorded,
    /// <summary>0.2.0: diffs exist, but none for the requested file.</summary>
    NoneForFile,
    /// <summary>The diffs could not be read.</summary>
    Unavailable,
    NotFound,
}

/// <summary>A parsed <c>session_diff</c> / <c>session_read</c> mode=diff answer.</summary>
/// <param name="Written">Files the plugin found written or edited in tool inputs when no snapshot diff exists.</param>
/// <param name="Reason">The server's reason when diffs are unavailable, as printed.</param>
internal sealed record OpenCodeSessionChanges(
    OpenCodeSessionChangeState State, string Brief, string? File, string? Reason,
    IReadOnlyList<OpenCodeSessionRow> Written, IReadOnlyList<string> Notes);

/// <summary>
/// Pure readers for the OpenCode session-reader tools (<c>session_read</c> / <c>session_list</c> / <c>session_diff</c>),
/// for both plugin generations: 0.1.2 (turn transcripts, <see cref="ParseRead"/>) and 0.2.0 (numbered messages, resume
/// brief, search; <see cref="ParseReading"/>). They only accept the plugin's own text formats; anything else returns
/// null so the popup keeps the generic input/output view.
/// </summary>
internal static class OpenCodeSessionToolData
{
    internal const int CompactSessions = 6;
    internal const int CompactTurns = 2;

    // 0.2.0 appends its "active context only" notice on the line after the cursor.
    private static readonly Regex Pagination = new(@"\n\nPagination: (?<json>\{[^\n]*\})(?<notice>\nBackground service unavailable: [^\n]*)?\s*\z", RegexOptions.CultureInvariant);
    private static readonly Regex TurnHeading = new(@"(?m)^## Turn (?<n>\d+)[ \t]*$", RegexOptions.CultureInvariant);
    private static readonly Regex MessageHeading = new(@"(?m)^### (?<kind>User|Assistant|Compaction summary|Compaction|Shell)[ \t]*$", RegexOptions.CultureInvariant);
    private static readonly Regex ToolBadge = new(@"^\[Tool: (?<name>.+?) \((?<status>[A-Za-z_\-]+)\)\](?: (?<detail>.+))?$", RegexOptions.CultureInvariant);
    private static readonly Regex Showing = new(@"^Showing the last (?<n>\d+) of (?<total>\d+) active-context messages\.$", RegexOptions.CultureInvariant);
    private const string Truncated = "\n… [truncated]";

    // ------------------------------------------------------------------ one parse per tool result
    //
    // A row asks for its target and summary, and its detail asks again every time it is built; each used to parse the
    // output anew. The parsed answers are remembered against the output string instance instead. A string cannot change,
    // so an entry always belongs to exactly that text: a streaming tool's next snapshot is another instance and is read
    // on its own. The instance is the same for every presentation of one part snapshot (see
    // OpenCodeToolRowPresentation.JoinTextOutput) and is carried unchanged into the detail's model. Keys are weak, so the
    // answers go when the snapshot's text goes; the values are the pure records, which hold no control.
    //
    // Only the 0.2.0 reader depends on the output alone. The 0.1.2 reader, the list and the diff answer also take
    // arguments from the call's input or metadata, so each of those is remembered together with the arguments it was
    // read with and is read again when they differ.

    private sealed class Answers
    {
        internal bool HasReading;
        internal OpenCodeSessionReading? Reading;
        internal (string? Mode, string? Id, OpenCodeSessionTranscript? Value)? Transcript;
        internal (string? Search, string? Parent, OpenCodeSessionList? Value)? List;
        internal (int? Files, int? Additions, int? Deletions, OpenCodeSessionChanges? Value)? Changes;
    }

    private static readonly ConditionalWeakTable<string, Answers> Parsed = new();
    private static int _parses;

    /// <summary>How many times an output was actually parsed (ParseRead / ParseReading / ParseList / ParseChanges); for the headless tests.</summary>
    internal static int Parses => Volatile.Read(ref _parses);

    internal static bool IsSessionRead(string? tool) => string.Equals(tool?.Trim(), "session_read", StringComparison.OrdinalIgnoreCase);
    internal static bool IsSessionList(string? tool) => string.Equals(tool?.Trim(), "session_list", StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ row facts

    /// <summary>Row target: the session title (or id) being read / the list's search text. Null = not a session tool.</summary>
    internal static string? RowTarget(OpenCodeToolRowModel model)
    {
        var input = OpenCodeToolDetailBuiltinData.Input(model);
        if (IsSessionRead(model.ToolName))
            return Metadata(model, "title") ?? Read(model)?.Title ?? Reading(model)?.Title ?? OpenCodeToolDetailBuiltinData.StringValue(input, "sessionID") ?? string.Empty;
        if (IsSessionList(model.ToolName))
        {
            var search = OpenCodeToolDetailBuiltinData.StringValue(input, "search") is { Length: > 0 } text ? "“" + text.Trim() + "”" : null;
            var scope = OpenCodeToolDetailBuiltinData.StringValue(input, "parentID")?.Trim() switch
            {
                null or "" => null,
                "null" => "仅主会话",
                var parent => ShortId(parent) + " 的子会话",
            };
            return string.Join(" · ", new[] { search, scope }.Where(part => part is not null));
        }

        return null;
    }

    /// <summary>
    /// Row summary from the parsed result ("12 轮对话" / "第 19–21 条，共 21 条" / "8 个会话" / "未记录文件改动"); null when
    /// nothing reliable was returned.
    /// </summary>
    internal static string? RowSummary(OpenCodeToolRowModel model)
    {
        if (IsSessionDiff(model)) return Changes(model)?.Brief;
        if (IsSessionRead(model.ToolName))
        {
            if (Read(model) is { } transcript)
                return transcript.Notice ?? (transcript.Turns.Count > 0 ? transcript.Turns.Count.ToString(CultureInfo.InvariantCulture) + " 轮对话" : null);
            return Reading(model)?.Brief;
        }

        if (IsSessionList(model.ToolName) && List(model) is { } list)
            return list.Notice is not null ? "会话列表不可用"
                : list.Sessions.Count == 0 ? "没有找到会话"
                : list.Sessions.Count.ToString(CultureInfo.InvariantCulture) + " 个会话" + (list.HasMore ? "（还有更多）" : "") + Troubles(list);
        return null;
    }

    /// <summary>" · 1 个失败 · 2 个已中断": sessions whose last run did not end well are worth a glance from the row.</summary>
    private static string Troubles(OpenCodeSessionList list)
        => string.Concat(list.Sessions.Where(session => session.Trouble is not null).GroupBy(session => session.Trouble!, StringComparer.Ordinal)
            .Select(group => " · " + group.Count().ToString(CultureInfo.InvariantCulture) + " 个" + group.Key));

    /// <summary>The first twelve characters of a session id, the client's short form where a title is not known.</summary>
    internal static string ShortId(string id) => id[..Math.Min(12, id.Length)];

    // ------------------------------------------------------------------ session_list

    internal static OpenCodeSessionList? List(OpenCodeToolRowModel model)
    {
        var input = OpenCodeToolDetailBuiltinData.Input(model);
        var search = OpenCodeToolDetailBuiltinData.StringValue(input, "search");
        var parent = OpenCodeToolDetailBuiltinData.StringValue(input, "parentID");
        search = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        parent = string.IsNullOrWhiteSpace(parent) ? null : parent.Trim();
        if (model.OutputText is not { } output) return null;
        var answers = Parsed.GetOrCreateValue(output);
        lock (answers)
        {
            if (answers.List is not { } known || known.Search != search || known.Parent != parent)
                answers.List = known = (search, parent, ParseList(output, search, parent));
            return known.Value;
        }
    }

    internal static OpenCodeSessionList? ParseList(string? output, string? search = null, string? parent = null)
    {
        Interlocked.Increment(ref _parses);
        if (string.IsNullOrWhiteSpace(output)) return null;
        var text = Normalize(output);
        var hasMore = false;
        string? notice = null, note = null;
        var unavailable = text.IndexOf("\n\nSession list is unavailable:", StringComparison.Ordinal);
        if (unavailable >= 0)
        {
            notice = "暂时无法读取会话列表";
            text = text[..unavailable];
        }
        else if (Pagination.Match(text) is { Success: true } page)
        {
            hasMore = HasNext(page.Groups["json"].Value);
            if (page.Groups["notice"].Success) note = "后台服务不可用，这份列表可能不完整";
            text = text[..page.Index];
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return null;
            var sessions = new List<OpenCodeSessionListItem>();
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (String(item, "id") is not { } id) return null;
                // 0.1.2 sends epoch milliseconds, 0.2.0 an ISO string (and null when the server does not know).
                double? updated = !item.TryGetProperty("updated", out var time) ? null
                    : time.ValueKind == JsonValueKind.Number ? time.GetDouble()
                    : time.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(time.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var stamp)
                        ? stamp.ToUnixTimeMilliseconds() : null;
                sessions.Add(new OpenCodeSessionListItem(id, String(item, "title") ?? id, String(item, "directory") is { } directory && directory != "unknown" ? directory : null,
                    String(item, "parentID") is not null, updated, String(item, "agent"), String(item, "outcome")));
            }

            return new OpenCodeSessionList(sessions, search, hasMore, notice, parent) { Note = note };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>"刚刚" / "5 分钟前" / "3 小时前" / "昨天 14:20" / "3月2日" / "2025年3月2日"; null for implausible timestamps.</summary>
    internal static string? DescribeUpdated(double? epochMs, DateTimeOffset now)
    {
        if (!OpenCodeStepRunPresentation.IsPlausibleTimestamp(epochMs)) return null;
        var time = DateTimeOffset.FromUnixTimeMilliseconds((long)epochMs!.Value).ToOffset(now.Offset);
        var elapsed = now - time;
        if (elapsed < TimeSpan.FromMinutes(1)) return "刚刚";
        if (elapsed < TimeSpan.FromHours(1)) return ((int)elapsed.TotalMinutes).ToString(CultureInfo.InvariantCulture) + " 分钟前";
        if (time.Date == now.Date) return ((int)elapsed.TotalHours).ToString(CultureInfo.InvariantCulture) + " 小时前";
        if (time.Date == now.Date.AddDays(-1)) return "昨天 " + time.ToString("HH:mm", CultureInfo.InvariantCulture);
        return time.Year == now.Year
            ? time.Month.ToString(CultureInfo.InvariantCulture) + "月" + time.Day.ToString(CultureInfo.InvariantCulture) + "日"
            : time.Year.ToString(CultureInfo.InvariantCulture) + "年" + time.Month.ToString(CultureInfo.InvariantCulture) + "月" + time.Day.ToString(CultureInfo.InvariantCulture) + "日";
    }

    // ------------------------------------------------------------------ session_read

    internal static OpenCodeSessionTranscript? Read(OpenCodeToolRowModel model)
    {
        var input = OpenCodeToolDetailBuiltinData.Input(model);
        var mode = OpenCodeToolDetailBuiltinData.StringValue(input, "mode")?.Trim().ToLowerInvariant();
        var id = OpenCodeToolDetailBuiltinData.StringValue(input, "sessionID");
        if (model.OutputText is not { } output) return null;
        var answers = Parsed.GetOrCreateValue(output);
        lock (answers)
        {
            if (answers.Transcript is not { } known || known.Mode != mode || known.Id != id)
                answers.Transcript = known = (mode, id, ParseRead(output, mode, id));
            return known.Value;
        }
    }

    internal static OpenCodeSessionTranscript? ParseRead(string? output, string? mode = null, string? requestedId = null)
    {
        Interlocked.Increment(ref _parses);
        // Diff mode returns file patches, which the generic view already shows faithfully.
        if (string.IsNullOrWhiteSpace(output) || mode == "diff") return null;
        var text = Normalize(output).Trim();
        if (text.StartsWith("Session not found:", StringComparison.Ordinal))
        {
            // 0.2.0 may add its "active context only" notice on a second line; the id is the first line.
            var id = text.Split('\n')[0]["Session not found:".Length..].Trim();
            return new OpenCodeSessionTranscript(null, id.Length > 0 ? id : requestedId, null, mode, null, Array.Empty<OpenCodeSessionTurn>(), "未找到这个会话", false);
        }

        if (!text.StartsWith("# ", StringComparison.Ordinal)) return null;
        var hasMore = false;
        if (Pagination.Match(text) is { Success: true } page)
        {
            hasMore = HasNext(page.Groups["json"].Value);
            text = text[..page.Index];
        }

        var turns = TurnHeading.Matches(text);
        var preamble = turns.Count > 0 ? text[..turns[0].Index] : text;
        var lines = preamble.Split('\n');
        var title = lines[0][2..].Trim();
        string? session = null, directory = null, scope = null, notice = null;
        foreach (var raw in lines.Skip(1))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line == "---") continue;
            if (line.StartsWith("Session: ", StringComparison.Ordinal)) session = line["Session: ".Length..].Trim();
            else if (line.StartsWith("Directory: ", StringComparison.Ordinal))
                directory = line["Directory: ".Length..].Trim() is { Length: > 0 } dir && dir != "unknown" ? dir : null;
            else if (Showing.Match(line) is { Success: true } showing)
                scope = "最近 " + showing.Groups["n"].Value + " / " + showing.Groups["total"].Value + " 条消息";
            else if (line.StartsWith("In-process read:", StringComparison.Ordinal)) scope = "仅当前活动上下文";
            else if (line == "No conversation messages in this session.") notice = "这个会话还没有对话消息";
            else if (line.StartsWith("Session messages are unavailable:", StringComparison.Ordinal)) notice = "暂时无法读取这个会话的消息";
            else return null; // Unknown format: keep the faithful generic view.
        }

        var parsed = new List<OpenCodeSessionTurn>();
        for (var i = 0; i < turns.Count; i++)
        {
            var start = turns[i].Index + turns[i].Length;
            var end = i + 1 < turns.Count ? turns[i + 1].Index : text.Length;
            var body = text[start..end].Trim();
            if (body.EndsWith("\n---", StringComparison.Ordinal)) body = body[..^4].TrimEnd();
            var messages = ParseMessages(body);
            if (messages.Count > 0) parsed.Add(new OpenCodeSessionTurn(int.Parse(turns[i].Groups["n"].Value, CultureInfo.InvariantCulture), messages));
        }

        if (parsed.Count == 0 && notice is null && turns.Count > 0) return null;
        return new OpenCodeSessionTranscript(title.Length > 0 ? title : null, session ?? requestedId, directory, mode, scope, parsed, parsed.Count == 0 ? notice ?? "这个会话还没有对话消息" : notice, hasMore);
    }

    /// <summary>Human mode label for the header ("概要" / "最近消息" / "片段").</summary>
    internal static string? ModeLabel(string? mode) => mode switch
    {
        "summary" => "概要",
        "recent" => "最近消息",
        "slice" => "片段",
        "message" => "单条消息",
        "search" => "搜索",
        _ => null,
    };

    internal static string SpeakerLabel(OpenCodeSessionSpeaker speaker) => speaker switch
    {
        OpenCodeSessionSpeaker.User => "用户",
        OpenCodeSessionSpeaker.Assistant => "助手",
        OpenCodeSessionSpeaker.Compaction => "上下文压缩",
        _ => "Shell",
    };

    private static List<OpenCodeSessionMessage> ParseMessages(string body)
    {
        var result = new List<OpenCodeSessionMessage>();
        var headings = MessageHeading.Matches(body);
        for (var i = 0; i < headings.Count; i++)
        {
            var start = headings[i].Index + headings[i].Length;
            var end = i + 1 < headings.Count ? headings[i + 1].Index : body.Length;
            var content = body[start..end].Trim();
            var kind = headings[i].Groups["kind"].Value;
            var speaker = kind switch
            {
                "User" => OpenCodeSessionSpeaker.User,
                "Assistant" => OpenCodeSessionSpeaker.Assistant,
                "Shell" => OpenCodeSessionSpeaker.Shell,
                _ => OpenCodeSessionSpeaker.Compaction,
            };
            var segments = speaker == OpenCodeSessionSpeaker.User
                ? content.Length == 0 ? new List<OpenCodeSessionSegment>() : new List<OpenCodeSessionSegment> { new(Clean(content), null, null) }
                : Segments(content);
            if (segments.Count > 0) result.Add(new OpenCodeSessionMessage(speaker, segments));
        }

        return result;
    }

    /// <summary>Assistant / compaction / shell bodies: Markdown text interleaved with tool badges and error lines.</summary>
    private static List<OpenCodeSessionSegment> Segments(string content)
    {
        var segments = new List<OpenCodeSessionSegment>();
        var text = new StringBuilder();
        void Flush()
        {
            var value = Clean(text.ToString().Trim());
            if (value.Length > 0) segments.Add(new OpenCodeSessionSegment(value, null, null));
            text.Clear();
        }

        foreach (var line in content.Split('\n'))
        {
            if (ToolBadge.Match(line.Trim()) is { Success: true } badge)
            {
                Flush();
                var detail = badge.Groups["detail"].Success ? badge.Groups["detail"].Value.Trim() : null;
                segments.Add(new OpenCodeSessionSegment(null, new OpenCodeSessionToolCall(badge.Groups["name"].Value.Trim(), badge.Groups["status"].Value.ToLowerInvariant(), detail is { Length: > 0 } ? detail : null), null));
            }
            else if (line.StartsWith("[Assistant error] ", StringComparison.Ordinal) || line.StartsWith("[Failed] ", StringComparison.Ordinal))
            {
                Flush();
                segments.Add(new OpenCodeSessionSegment(null, null, line[(line.IndexOf(']', StringComparison.Ordinal) + 1)..].Trim()));
            }
            else
            {
                text.Append(line).Append('\n');
            }
        }

        Flush();
        return segments;
    }

    // ------------------------------------------------------------------ session_read (session-reader 0.2.0)
    //
    // The 0.2.0 text is written for a language model and will change again, so this reads only what the view needs and
    // anchors on the plugin's stable landmarks: the three heading lines, "Messages #a–#b of T", the "## #N type · time"
    // message headers and the "[index] tool status" lines. A missing landmark returns null (generic view). Inside a
    // recognised answer nothing is dropped: an unknown line stays as text, and only the exact continuation recipes
    // ("Read: session_read({...})"), which are instructions for the agent, are replaced by a short "this was cut" note.

    private const string ServiceNotice = "Background service unavailable: showing the active context only (messages before the latest compaction are not included).";
    private const string CapNotice = "History safety cap reached: showing the first 50,000 stored messages.";
    private const string ServiceNote = "后台服务不可用，只读到了当前上下文（最近一次压缩之前的消息不在内）";
    private const string CapNote = "消息太多，只读了最早的 50,000 条";
    private const string TruncatedNote = "输出过长，末尾被截断";
    private const string NoMessages = "这个会话还没有对话消息";

    private static readonly Regex ListingHead = new(@"\AMessages #(?<a>\d+)–#(?<b>\d+) of (?<t>\d+)(?:\nAny part in full: session_read\([^\n]*)?(?=\n\n|\z)", RegexOptions.CultureInvariant);
    private static readonly Regex EmptyListing = new(@"\AMessages: 0 of (?<t>\d+)\.\nNo conversation messages match these filters\.\z", RegexOptions.CultureInvariant);
    private static readonly Regex EntryHead = new(@"^## #(?<n>\d+) (?<type>[a-z][a-z\-]*) · (?<time>[^·]+?)(?: · (?<model>.+))?$", RegexOptions.CultureInvariant);
    private static readonly Regex MessageId = new(@"^Message ID: (?<id>.+) · (?<k>\d+) parts$", RegexOptions.CultureInvariant);
    private static readonly Regex MessageMissing = new(@"\AMessage not found: (?<what>.+)\. This history has (?<t>\d+) messages\.\z", RegexOptions.CultureInvariant);
    private static readonly Regex PartMissing = new(@"\AMessage #(?<n>\d+) has (?<k>\d+) parts; part (?<p>\d+) does not exist\.\z", RegexOptions.CultureInvariant);
    private static readonly Regex SearchHead = new(@"\A(?<h>\d+) hits in (?<m>\d+) matching messages for (?<q>""(?:[^""\\\n]|\\.)*"")\. Showing up to \d+, newest first\.(?=\n\n|\z)", RegexOptions.CultureInvariant);
    private static readonly Regex HitHead = new(@"^#(?<n>\d+) (?<type>[a-z][a-z\-]*)(?: \[\d+\])? (?<field>\S+)$", RegexOptions.CultureInvariant);
    private static readonly Regex MoreHits = new(@"^(?<n>\d+) more hits\. Increase limit ", RegexOptions.CultureInvariant);
    private static readonly Regex BriefTool = new(@"^- \[(?<i>\d+)\] (?<name>\S+) (?<status>\S+) (?<preview>.*?) → \d+ chars(?: \[Tool error\] (?<error>.*?)(?: \(\d+ error chars total\))?)? \(\d+ input chars\)$", RegexOptions.CultureInvariant);
    private static readonly Regex PartHead = new(@"^### \[(?<i>\d+)\] (?<rest>.+)$", RegexOptions.CultureInvariant);
    private static readonly Regex ToolHead = new(@"^(?<name>\S+) (?<status>[A-Za-z_\-]+)(?: \[Tool error\] (?<error>.*))?$", RegexOptions.CultureInvariant);
    private static readonly Regex InputHead = new(@"\GInput \((?<n>\d+) chars\):\n", RegexOptions.CultureInvariant);
    private static readonly Regex OutputHead = new(@"\GOutput \((?<n>\d+) chars(?<page> total; offset (?<o>\d+))?\):(?:\n|\z)", RegexOptions.CultureInvariant);
    private static readonly Regex OutputLine = new(@"\nOutput \(\d+ chars(?: total; offset \d+)?\):\n", RegexOptions.CultureInvariant);
    private static readonly Regex ExcerptEnd = new(@"\n\((?<t>\d+) chars total\)\. Read: session_read\([^\n]*", RegexOptions.CultureInvariant);
    private static readonly Regex ExcerptTail = new(@"\n… \[(?<n>\d+) chars omitted\] …(?:\n(?<tail>[\s\S]*?))??\n\((?<t>\d+) chars total\)\. Read: session_read\([^\n]*\s*\z", RegexOptions.CultureInvariant);
    private static readonly Regex InputCut = new(@"\n… \[input/metadata truncated: \d+ chars total\]\. Read: session_read\([^\n]*\z", RegexOptions.CultureInvariant);
    private static readonly Regex SectionCut = new(@"\n… \[\d+ chars total; section truncated\]\. Read: [^\n]*\z", RegexOptions.CultureInvariant);
    private static readonly Regex Stopped = new(@"^Stopped at #(?<n>\d+) of #\d+–#\d+ \(output budget\)\. Continue: session_read\(", RegexOptions.CultureInvariant);
    private static readonly Regex Oversized = new(@"^#(?<n>\d+) renders to (?<c>\d+) chars\. Read individual parts: session_read\(", RegexOptions.CultureInvariant);
    private static readonly Regex PageLeft = new(@"^\((?<t>\d+) chars total; (?<r>\d+) remaining\)\.(?: Continue: session_read\(.*)?$", RegexOptions.CultureInvariant);
    private static readonly Regex PartsLeft = new(@"^(?:Remaining parts start at \[(?<k>\d+)\]\. Continue|Then read part \[(?<k>\d+)\]): session_read\(", RegexOptions.CultureInvariant);
    private static readonly Regex MessageError = new(@"^\[(?:Assistant|[a-z][a-z\-]*) error\] ", RegexOptions.CultureInvariant);
    private static readonly Regex SectionHead = new(@"^## (?:(?<k0>User prompts)|(?<k1>Latest todo list) \(#(?<n>\d+)\)|(?<k2>Questions answered)|(?<k3>Subagents)|(?<k4>Files written or edited)|(?<k5>Running summaries)|(?<k6>Last steps) \(#\d+–#\d+\)|(?<k7>Read more))$", RegexOptions.CultureInvariant);
    private static readonly Regex PromptHead = new(@"(?m)^### #(?<n>\d+)$", RegexOptions.CultureInvariant);
    private static readonly Regex OmittedPrompts = new(@"\n\nOmitted user prompts: (?<r>[^\n]*?)\. Read all: session_read\([^\n]*\z", RegexOptions.CultureInvariant);
    private static readonly Regex TodoLine = new(@"^- \[(?<s>[x~ \-])\] (?<text>.*)$", RegexOptions.CultureInvariant);
    private static readonly Regex QuestionLine = new(@"^- #(?<n>\d+) (?<q>.*)$", RegexOptions.CultureInvariant);
    private static readonly Regex FileLine = new(@"^- (?<path>.+) — (?<n>\d+) calls?, last #(?<last>\d+)$", RegexOptions.CultureInvariant);
    private static readonly Regex MoreLine = new(@"^\+(?<n>\d+) more\. Read: session_read\(", RegexOptions.CultureInvariant);
    private static readonly Regex RecipeLine = new(@"^(?:Message|Slice|Search|Tool filter): session_read\(.*\)$", RegexOptions.CultureInvariant);
    private static readonly Regex AllSummaries = new(@"\n\nAll running summaries: session_read\([^\n]*\z", RegexOptions.CultureInvariant);
    private static readonly Regex LatestCompaction = new(@"(?m)^Latest compaction \(#(?<n>\d+)\):$", RegexOptions.CultureInvariant);
    private static readonly Regex StampedTime = new(@"^(?:\d{4}-\d\d-\d\d \d\d:\d\d|unknown time)$", RegexOptions.CultureInvariant);
    private static readonly Regex EndedAssistant = new(@"^assistant #(?<n>\d+) finish=(?<finish>[^;\s]+)", RegexOptions.CultureInvariant);
    private static readonly Regex EndedIdle = new(@"; idle #\d+ outcome=(?<outcome>[A-Za-z_\-]+)(?:; (?<error>.*))?$", RegexOptions.CultureInvariant | RegexOptions.RightToLeft);

    /// <summary>The 0.2.0 answer of a <c>session_read</c> call; null for 0.1.2 output, mode=diff and anything unrecognised.</summary>
    internal static OpenCodeSessionReading? Reading(OpenCodeToolRowModel model)
    {
        if (!IsSessionRead(model.ToolName) || model.OutputText is not { } output) return null;
        var answers = Parsed.GetOrCreateValue(output);
        lock (answers)
        {
            if (!answers.HasReading)
            {
                answers.Reading = ParseReading(output);
                answers.HasReading = true;
            }

            return answers.Reading;
        }
    }

    internal static OpenCodeSessionReading? ParseReading(string? output)
    {
        Interlocked.Increment(ref _parses);
        if (string.IsNullOrWhiteSpace(output)) return null;
        // Declared payload lengths count the characters the plugin printed, so the text is read as sent first.
        return ReadingOf(output.Trim()) ?? (output.Contains('\r', StringComparison.Ordinal) ? ReadingOf(Normalize(output).Trim()) : null);
    }

    private static OpenCodeSessionReading? ReadingOf(string text)
    {
        var notes = new List<string>();
        if (text.EndsWith(Truncated, StringComparison.Ordinal))
        {
            text = text[..^Truncated.Length].TrimEnd();
            notes.Add(TruncatedNote);
        }

        var failure = LineAt(text, 0);
        if (failure.StartsWith("Session read is unavailable: ", StringComparison.Ordinal) || failure.StartsWith("Invalid session_read input: ", StringComparison.Ordinal))
        {
            var unavailable = failure.StartsWith("Session", StringComparison.Ordinal);
            var why = unavailable ? text[failure.Length..].Trim() : failure["Invalid session_read input: ".Length..].Trim();
            return new OpenCodeSessionReading(OpenCodeSessionReadKind.Messages, null, unavailable ? failure["Session read is unavailable: ".Length..].Trim() : null, null, null,
                unavailable ? "无法读取这个会话" : "调用参数无效", why.Length > 0 ? new[] { new OpenCodeSessionFact(string.Empty, why) } : Array.Empty<OpenCodeSessionFact>(),
                Array.Empty<OpenCodeSessionSection>(), Array.Empty<OpenCodeSessionEntry>(), Array.Empty<OpenCodeSessionHit>(), notes,
                unavailable ? "暂时无法读取这个会话" : "这次调用的参数无效，没有读取会话");
        }

        // 0.2.0 prints "# title", "Session:" and "Directory:" on three consecutive lines; 0.1.2 puts a blank line after
        // the title and is read by ParseRead.
        var split = text.IndexOf("\n\n", StringComparison.Ordinal);
        var head = (split < 0 ? text : text[..split]).Split('\n');
        var body = split < 0 ? string.Empty : text[(split + 2)..].Trim('\n');
        if (head.Length < 3 || !head[0].StartsWith("# ", StringComparison.Ordinal)
            || !head[1].StartsWith("Session: ", StringComparison.Ordinal) || !head[2].StartsWith("Directory: ", StringComparison.Ordinal)) return null;
        var title = head[0][2..].Trim() is { Length: > 0 } named ? named : null;
        var session = head[1]["Session: ".Length..].Trim();
        var directory = head[2]["Directory: ".Length..].Trim() is { Length: > 0 } dir && dir != "unknown" ? dir : null;
        var summary = head.Length > 3 && head[3].StartsWith("Parent: ", StringComparison.Ordinal);
        var facts = new List<OpenCodeSessionFact>();
        int? total = null;
        foreach (var line in head.Skip(3))
        {
            if (line == ServiceNotice) notes.Add(ServiceNote);
            else if (line == CapNotice) notes.Add(CapNote);
            else if (!summary) facts.Add(new OpenCodeSessionFact(string.Empty, line));
            else if (line.StartsWith("… [", StringComparison.Ordinal) && SectionCut.IsMatch("\n" + line)) notes.Add("会话信息过长，已截断");
            else HeaderFact(line, facts, ref total);
        }

        OpenCodeSessionReading Result(OpenCodeSessionReadKind kind, string? scope, string brief, IReadOnlyList<OpenCodeSessionSection>? sections = null,
            IReadOnlyList<OpenCodeSessionEntry>? entries = null, IReadOnlyList<OpenCodeSessionHit>? hits = null, string? notice = null, string? query = null)
            => new(kind, title, session, directory, scope, brief, facts, sections ?? Array.Empty<OpenCodeSessionSection>(),
                entries ?? Array.Empty<OpenCodeSessionEntry>(), hits ?? Array.Empty<OpenCodeSessionHit>(), notes, notice, query);

        if (summary)
        {
            if (Sections(body, total, out var noMessages) is not { } sections) return null;
            var count = total is { } messages ? Count(messages) + " 条消息" : null;
            if (noMessages && sections.Count > 0) notes.Add(NoMessages);
            return Result(OpenCodeSessionReadKind.Summary, count, count is null ? "概要" : "概要 · " + count, sections, notice: noMessages && sections.Count == 0 ? NoMessages : null);
        }

        if (ListingHead.Match(body) is { Success: true } listing)
        {
            if (Listing(body, notes) is not { } entries) return null;
            var scope = ListingScope(entries, listing, out var cut, notes);
            return Result(OpenCodeSessionReadKind.Messages, scope, scope + (cut ? " · 未读完" : ""), entries: entries, notice: entries.Count == 0 && notes.Count == 0 ? "没有读到消息" : null);
        }

        if (EmptyListing.Match(body) is { Success: true })
            return Result(OpenCodeSessionReadKind.Messages, null, "没有符合条件的消息", notice: "没有符合筛选条件的消息");
        if (MessageMissing.Match(body) is { Success: true } missing)
        {
            var what = missing.Groups["what"].Value;
            return Result(OpenCodeSessionReadKind.Message, null, "未找到消息 " + what, notice: "没有找到消息 " + what + "（这个会话共有 " + missing.Groups["t"].Value + " 条消息）");
        }

        if (PartMissing.Match(body) is { Success: true } part)
            return Result(OpenCodeSessionReadKind.Message, "第 " + part.Groups["n"].Value + " 条消息", "第 " + part.Groups["n"].Value + " 条消息没有第 " + part.Groups["p"].Value + " 部分",
                notice: "第 " + part.Groups["n"].Value + " 条消息只有 " + part.Groups["k"].Value + " 个部分，没有第 " + part.Groups["p"].Value + " 部分");
        if (SearchHead.Match(body) is { Success: true } search) return Search(body, search, notes, Result);
        return MessagePage(body, facts, notes, Result);
    }

    private delegate OpenCodeSessionReading ReadingFactory(OpenCodeSessionReadKind kind, string? scope, string brief, IReadOnlyList<OpenCodeSessionSection>? sections = null,
        IReadOnlyList<OpenCodeSessionEntry>? entries = null, IReadOnlyList<OpenCodeSessionHit>? hits = null, string? notice = null, string? query = null);

    /// <summary>Human label for a 0.2.0 message type; a type the client does not know is shown as printed.</summary>
    internal static string TypeLabel(string type) => type switch
    {
        "user" => "用户",
        "assistant" => "助手",
        "compaction" => "上下文压缩",
        "idle" => "运行结束",
        "shell" => "Shell",
        "skill" => "技能",
        "system" => "系统消息",
        "synthetic" => "自动消息",
        "agent-switched" => "切换智能体",
        "model-switched" => "切换模型",
        "location-switched" => "切换目录",
        _ => type,
    };

    /// <summary>Where a search hit was found ("正文" / "思考" / "终端的输出").</summary>
    internal static string HitLabel(OpenCodeSessionHit hit) => hit.Tool is { } tool
        ? OpenCodeToolRowPresentation.DisplayName(tool) + (hit.Field == "input" ? "的输入" : hit.Field == "output" ? "的输出" : " · " + hit.Field)
        : hit.Field switch { "text" => "正文", "reasoning" => "思考", "summary" => "压缩摘要", var other => other };

    /// <summary>A snippet split around the occurrences of the query (case-insensitive, as the server searches), so the view can emphasise them.</summary>
    internal static IReadOnlyList<(string Text, bool Match)> HitRuns(string snippet, string? query)
    {
        var runs = new List<(string Text, bool Match)>();
        var pos = 0;
        while (!string.IsNullOrEmpty(query) && pos < snippet.Length && snippet.IndexOf(query, pos, StringComparison.OrdinalIgnoreCase) is var at and >= 0)
        {
            if (at > pos) runs.Add((snippet[pos..at], false));
            runs.Add((snippet.Substring(at, query.Length), true));
            pos = at + query.Length;
        }

        if (pos < snippet.Length) runs.Add((snippet[pos..], false));
        return runs;
    }

    /// <summary>"第 19 条 · 助手 · 11-16 04:45 · model".</summary>
    internal static string EntryLabel(OpenCodeSessionEntry entry)
        => string.Join(" · ", new[] { "第 " + Count(entry.Number) + " 条", TypeLabel(entry.Type), entry.Time, entry.Model }.Where(part => !string.IsNullOrEmpty(part)));

    // ---- resume brief (mode=summary)

    private static void HeaderFact(string line, List<OpenCodeSessionFact> facts, ref int? total)
    {
        void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value) && value is not ("unknown" or "unknown time")) facts.Add(new OpenCodeSessionFact(label, value.Trim()));
        }

        string? After(string prefix) => line.StartsWith(prefix, StringComparison.Ordinal) ? line[prefix.Length..] : null;
        if (After("Parent: ") is { } parent) { if (parent != "none") Add("父会话", parent); }
        else if (After("Created: ") is { } created && created.Split(" · Updated: ") is { Length: 2 } times) { Add("创建", times[0]); Add("更新", times[1]); }
        else if (Regex.Match(line, @"^(?<n>\d+) messages \((?<types>.*)\)$", RegexOptions.CultureInvariant) is { Success: true } messages)
        {
            total = int.TryParse(messages.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
            var types = messages.Groups["types"].Value.Split(", ", StringSplitOptions.RemoveEmptyEntries)
                .Select(item => item.Split(": ") is { Length: 2 } pair ? TypeLabel(pair[0]) + " " + pair[1] : item).ToArray();
            Add("消息", messages.Groups["n"].Value + " 条" + (types.Length > 0 && messages.Groups["types"].Value != "none" ? "（" + string.Join("、", types) + "）" : ""));
        }
        else if (After("Message time range: ") is { } range) Add("消息时间", range);
        else if (After("Agent: ") is { } agent && agent.Split(" · Model: ") is { Length: 2 } first && first[1].Split(" · Cost: ") is { Length: 2 } second)
        {
            Add("智能体", first[0]);
            Add("模型", second[0]);
            Add("费用", second[1]);
        }
        else if (After("Tokens: ") is { } tokens) Add("Token", Tokens(tokens));
        else if (After("How it ended: ") is { } ended) Add("结束方式", Ended(ended));
        else if (Regex.Match(line, @"^Unfinished tool calls in last assistant #\d+: (?<calls>.+)$", RegexOptions.CultureInvariant) is { Success: true } unfinished)
            Add("未完成的工具", Regex.Replace(unfinished.Groups["calls"].Value, @"\[\d+\] (\S+) (\S+)",
                call => OpenCodeToolRowPresentation.DisplayName(call.Groups[1].Value) + "（" + OpenCodeStepRunPresentation.DescribeAsyncState(call.Groups[2].Value) + "）", RegexOptions.CultureInvariant));
        else if (After("Active context starts at #") is { } starts) Add("当前上下文", "从第 " + starts + " 条开始");
        else facts.Add(new OpenCodeSessionFact(string.Empty, line));
    }

    private static string Tokens(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var parts = new List<string>();
            void Add(string label, JsonElement owner, string name)
            {
                if (owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var count) && count > 0)
                    parts.Add(label + " " + count.ToString("N0", CultureInfo.InvariantCulture));
            }

            Add("输入", root, "input");
            Add("输出", root, "output");
            Add("推理", root, "reasoning");
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("cache", out var cache))
            {
                Add("缓存读取", cache, "read");
                Add("缓存写入", cache, "write");
            }

            return parts.Count > 0 ? string.Join(" · ", parts) : json;
        }
        catch (JsonException)
        {
            return json;
        }
    }

    /// <summary>"assistant #20 finish=stop; idle #21 outcome=succeeded" → "已完成 · 助手在第 20 条正常结束"; an unknown shape stays as printed.</summary>
    private static string Ended(string text)
    {
        if (text.StartsWith("no assistant response", StringComparison.Ordinal) && !text.Contains(';', StringComparison.Ordinal)) return "没有助手回复";
        var idle = EndedIdle.Match(text);
        var rest = idle.Success ? text[..idle.Index] : text;
        var assistant = EndedAssistant.Match(rest);
        if (!assistant.Success && !rest.StartsWith("no assistant response", StringComparison.Ordinal)) return text;
        var parts = new List<string>();
        if (idle.Success)
        {
            parts.Add(OpenCodeStepRunPresentation.DescribeAsyncState(idle.Groups["outcome"].Value));
            if (idle.Groups["error"].Success) parts.Add(idle.Groups["error"].Value);
        }

        if (!assistant.Success) parts.Add("没有助手回复");
        else
        {
            var finish = assistant.Groups["finish"].Value switch
            {
                "stop" => "正常结束",
                "tool-calls" or "tool_calls" => "停在工具调用",
                "length" => "达到长度上限",
                "unfinished" => "没有结束",
                "error" => "出错",
                var other => "结束原因 " + other,
            };
            parts.Add("助手在第 " + assistant.Groups["n"].Value + " 条" + finish);
            var tail = rest[assistant.Length..];
            if (tail.StartsWith("; error=", StringComparison.Ordinal)) parts.Add("错误：" + tail["; error=".Length..]);
            else if (tail.Length > 0) parts.Add(tail.TrimStart(';', ' '));
        }

        return string.Join(" · ", parts);
    }

    /// <summary>
    /// Splits the brief into its sections. Only the plugin's own section titles count, in the order the plugin emits
    /// them, so a "## heading" inside a quoted prompt does not start a section. Null when the body does not open with one.
    /// </summary>
    private static List<OpenCodeSessionSection>? Sections(string body, int? total, out bool noMessages)
    {
        noMessages = false;
        var lines = body.Split('\n');
        var starts = new List<(int Line, int Kind, string? Anchor)>();
        var last = -1;
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0 && lines[i - 1].Length > 0) continue;
            if (lines[i] == "No conversation messages in this session." && last < 6 && (i + 1 == lines.Length || lines[i + 1].Length == 0))
            {
                starts.Add((i, 6, null));
                last = 6;
                noMessages = true;
                continue;
            }

            if (SectionHead.Match(lines[i]) is not { Success: true } match) continue;
            var kind = Enumerable.Range(0, 8).First(k => match.Groups["k" + k.ToString(CultureInfo.InvariantCulture)].Success);
            if (kind <= last) continue;
            starts.Add((i, kind, match.Groups["n"].Success ? match.Groups["n"].Value : null));
            last = kind;
        }

        if (starts.Count == 0 || starts[0].Line != 0) return null;
        var sections = new List<OpenCodeSessionSection>();
        for (var i = 0; i < starts.Count; i++)
        {
            var end = i + 1 < starts.Count ? starts[i + 1].Line : lines.Length;
            if (noMessages && starts[i].Kind == 6) continue;
            var text = string.Join('\n', lines, starts[i].Line + 1, end - starts[i].Line - 1).Trim('\n');
            if (Section(starts[i].Kind, starts[i].Anchor, text, total) is { } section) sections.Add(section);
        }

        return sections;
    }

    private static OpenCodeSessionSection? Section(int kind, string? anchor, string text, int? total)
    {
        var entries = new List<OpenCodeSessionEntry>();
        var todos = new List<OpenCodeTodoItem>();
        var rows = new List<OpenCodeSessionRow>();
        var notes = new List<string>();
        var rest = new StringBuilder();
        if (SectionCut.Match(text) is { Success: true } cut)
        {
            text = text[..cut.Index];
            notes.Add("这一节过长，已截断");
        }

        OpenCodeSessionSection Done(string title, string? caption = null)
            => new(title, caption, entries, todos, rows, rest.ToString().Trim('\n') is { Length: > 0 } left ? left : null, notes);
        void Keep(string line) => rest.Append(line).Append('\n');
        void More(string line, string unit, Action<string> otherwise)
        {
            if (MoreLine.Match(line) is { Success: true } more) notes.Add("还有 " + more.Groups["n"].Value + " " + unit + "没有列出");
            else otherwise(line);
        }

        switch (kind)
        {
            case 0:
                if (OmittedPrompts.Match(text) is { Success: true } omitted)
                {
                    text = text[..omitted.Index];
                    if (omitted.Groups["r"].Value is { Length: > 0 } ranges and not "none") notes.Add("没有列出的用户消息：" + ranges);
                }

                var prompts = PromptHead.Matches(text);
                // A quoted "### #N" inside a prompt should not split it: numbers only go up and stay within the session.
                var accepted = new List<Match>();
                foreach (Match prompt in prompts)
                    if (accepted.Count == 0 ? prompt.Index == 0
                        : Number(prompt) > Number(accepted[^1]) && (total is null || Number(prompt) <= total) && At(text, prompt.Index - 2, "\n\n")) accepted.Add(prompt);
                if (accepted.Count == 0) { Keep(text); return Done("用户消息"); }
                for (var i = 0; i < accepted.Count; i++)
                {
                    var start = accepted[i].Index + accepted[i].Length;
                    var content = text[start..(i + 1 < accepted.Count ? accepted[i + 1].Index : text.Length)].Trim('\n');
                    entries.Add(new OpenCodeSessionEntry(Number(accepted[i]), "user", null, null, new[] { new OpenCodeSessionSegment(Uncut(content, true), null, null) }));
                }

                return Done("用户消息");
            case 1:
                foreach (var line in text.Split('\n'))
                {
                    if (TodoLine.Match(line) is { Success: true } todo)
                        todos.Add(new OpenCodeTodoItem(todo.Groups["text"].Value, todo.Groups["s"].Value switch { "x" => "completed", "~" => "in_progress", "-" => "cancelled", _ => "pending" }));
                    else if (todos.Count > 0 && rest.Length == 0 && line.Length > 0) todos[^1] = todos[^1] with { Content = todos[^1].Content + "\n" + line };
                    else Keep(line);
                }

                return Done("最新 To Do", anchor is null ? null : "来自第 " + anchor + " 条消息");
            case 2:
                var questions = text.Split('\n');
                for (var i = 0; i < questions.Length; i++)
                {
                    if (QuestionLine.Match(questions[i]) is { Success: true } question && i + 1 < questions.Length && questions[i + 1].StartsWith("  Answer: ", StringComparison.Ordinal))
                        rows.Add(new OpenCodeSessionRow(question.Groups["q"].Value, "回答：" + Answer(questions[++i]["  Answer: ".Length..]) + " · 第 " + question.Groups["n"].Value + " 条"));
                    else Keep(questions[i]);
                }

                return Done("回答过的提问");
            case 3:
                foreach (var line in text.Split('\n'))
                    More(line, "个子智能体", other => { if (Subagent(other) is { } row) rows.Add(row); else Keep(other); });
                return Done("子智能体");
            case 4:
                foreach (var line in text.Split('\n'))
                    More(line, "个文件", other =>
                    {
                        if (FileLine.Match(other) is { Success: true } file) rows.Add(WrittenFile(file));
                        else Keep(other);
                    });
                return Done("写入或修改过的文件");
            case 5:
                if (AllSummaries.Match(text) is { Success: true } all) text = text[..all.Index];
                // Several shortened texts sit inside this section, so the markers are replaced where they stand.
                text = Regex.Replace(text, @"\n… \[(?<n>\d+) chars omitted\] …(?=\n|\z)", "\n\n*…（中间省略 ${n} 字）…*\n", RegexOptions.CultureInvariant);
                text = Regex.Replace(text, @"\n\(\d+ chars total\)\. Read: session_read\([^\n]*", string.Empty, RegexOptions.CultureInvariant);
                text = Regex.Replace(text, @"\n… \[\d+ chars total; section truncated\]\. Read: [^\n]*", "\n\n*…（内容过长，已截断）*\n", RegexOptions.CultureInvariant);
                Keep(LatestCompaction.Replace(text, match => "**最近一次上下文压缩（第 " + match.Groups["n"].Value + " 条）**\n"));
                return Done("阶段摘要");
            case 6:
                if (ListingHead.Match(text) is { Success: true } head && Listing(text, notes) is { } steps)
                {
                    entries.AddRange(steps);
                    return Done("最后几步", ListingScope(steps, head, out _, null));
                }

                Keep(text);
                return Done("最后几步");
            default:
                // "Read more" is a list of calls for the agent. It is dropped only when it is exactly that.
                if (text.Split('\n').All(line => line.Length == 0 || RecipeLine.IsMatch(line))) return null;
                Keep(text);
                return Done("继续阅读");
        }
    }

    private static int Number(Match match) => int.TryParse(match.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : int.MaxValue;

    private static OpenCodeSessionRow WrittenFile(Match file)
        => new(file.Groups["path"].Value, file.Groups["n"].Value + " 次 · 最后一次在第 " + file.Groups["last"].Value + " 条消息");

    /// <summary>A JSON answer as the user gave it: a string, or a list of strings; any other shape as printed.</summary>
    private static string Answer(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.String) return root.GetString() ?? json;
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0 && root.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String))
                return string.Join("、", root.EnumerateArray().Select(item => item.GetString()));
        }
        catch (JsonException)
        {
        }

        return json;
    }

    /// <summary>
    /// "- ses_x · agent · title · outcome · time[ · dispatch #a–#b: what][ · result #N]" or
    /// "- dispatch #N [p] · agent · what · childID · status". The title may itself contain " · ", so the fixed fields
    /// are taken from both ends; null when the line has neither shape.
    /// </summary>
    private static OpenCodeSessionRow? Subagent(string line)
    {
        if (!line.StartsWith("- ", StringComparison.Ordinal)) return null;
        var parts = line[2..].Split(" · ");
        if (parts[0].StartsWith("ses_", StringComparison.Ordinal))
        {
            var time = Array.FindLastIndex(parts, part => StampedTime.IsMatch(part));
            if (time < 4) return null;
            var outcome = parts[time - 1];
            var caption = new List<string?> { parts[1] == "unknown" ? null : parts[1], outcome == "unknown" ? null : OpenCodeStepRunPresentation.DescribeAsyncState(outcome), parts[time] == "unknown time" ? null : parts[time] };
            foreach (var extra in parts.Skip(time + 1))
                caption.Add(extra.StartsWith("result #", StringComparison.Ordinal) ? "结果在第 " + extra["result #".Length..] + " 条"
                    : extra.StartsWith("dispatch ", StringComparison.Ordinal) ? "派发：" + extra["dispatch ".Length..] : extra);
            caption.Add(parts[0]);
            return new OpenCodeSessionRow(string.Join(" · ", parts, 2, time - 3), string.Join(" · ", caption.Where(part => !string.IsNullOrEmpty(part))),
                outcome is "failed" or "interrupted" or "error");
        }

        if (Regex.Match(parts[0], @"^dispatch #(?<n>\d+) \[\d+\]$", RegexOptions.CultureInvariant) is not { Success: true } dispatch || parts.Length < 5) return null;
        var status = parts[^1];
        return new OpenCodeSessionRow(string.Join(" · ", parts, 2, parts.Length - 4), string.Join(" · ", new[]
        {
            parts[1], status == "unknown" ? null : OpenCodeStepRunPresentation.DescribeAsyncState(status), "第 " + dispatch.Groups["n"].Value + " 条派发",
            parts[^2] == "child ID not recorded" ? "没有记录子会话" : parts[^2],
        }.Where(part => !string.IsNullOrEmpty(part))), status is "error" or "failed");
    }

    // ---- messages (mode=recent / slice, the brief's last steps, mode=message)

    /// <summary>"第 19–21 条，共 21 条"; with a type/tool filter the numbers are not consecutive, which is said instead.</summary>
    private static string ListingScope(IReadOnlyList<OpenCodeSessionEntry> entries, Match head, out bool cut, List<string>? notes)
    {
        var total = "共 " + head.Groups["t"].Value + " 条";
        cut = notes is not null && notes.Any(note => note.StartsWith("已达输出上限", StringComparison.Ordinal) || note.EndsWith("没有读出", StringComparison.Ordinal));
        if (entries.Count == 0) return "第 " + head.Groups["a"].Value + (head.Groups["a"].Value == head.Groups["b"].Value ? "" : "–" + head.Groups["b"].Value) + " 条，" + total;
        int first = entries[0].Number, last = entries[^1].Number;
        if (first == last) return "第 " + Count(first) + " 条，" + total;
        return last - first + 1 == entries.Count
            ? "第 " + Count(first) + "–" + Count(last) + " 条，" + total
            : Count(entries.Count) + " 条消息（第 " + Count(first) + "–" + Count(last) + " 条之间），" + total;
    }

    private static List<OpenCodeSessionEntry>? Listing(string text, List<string> notes)
    {
        var head = ListingHead.Match(text);
        if (!head.Success || !int.TryParse(head.Groups["a"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var first)
            || !int.TryParse(head.Groups["b"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var last)) return null;
        return Entries(text[head.Length..], first, last, false, notes);
    }

    private sealed class EntryDraft
    {
        internal required int Number { get; init; }
        internal required string Type { get; init; }
        internal string? Time { get; init; }
        internal string? Model { get; init; }
        internal List<OpenCodeSessionSegment> Segments { get; } = new();
        internal int Part { get; set; }
        internal OpenCodeSessionEntry Build() => new(Number, Type, Time, Model, Segments);
    }

    /// <summary>
    /// Reads blank-line separated blocks: a message header starts a message, then every block is a tool line, a
    /// "### [i]" part, a trailing fact, an error line, or text. Message numbers and part indexes only go up, which keeps
    /// a quoted header inside message text from starting a message. Null when the first block is not a message.
    /// </summary>
    private static List<OpenCodeSessionEntry>? Entries(string text, int first, int last, bool page, List<string> notes)
    {
        var entries = new List<OpenCodeSessionEntry>();
        EntryDraft? draft = null;
        var next = first;
        var pos = 0;
        while (pos < text.Length)
        {
            if (text[pos] == '\n') { pos++; continue; }
            var line = LineAt(text, pos);
            if (Footer(line) is not null)
            {
                foreach (var tail in text[pos..].Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    if ((Footer(tail) ?? tail) is { Length: > 0 } note) notes.Add(note);
                break;
            }

            if (EntryStart(line, next, last) is { } started)
            {
                if (draft is not null) entries.Add(draft.Build());
                draft = started;
                next = started.Number + 1;
                pos += line.Length;
                continue;
            }

            if (draft is null) return null;
            var after = Math.Min(text.Length, pos + line.Length + 1);
            if (BriefTool.Match(line) is { Success: true } brief && Index(brief) > draft.Part)
            {
                draft.Part = Index(brief);
                var error = brief.Groups["error"].Success ? brief.Groups["error"].Value.Trim() : null;
                draft.Segments.Add(new OpenCodeSessionSegment(null, new OpenCodeSessionToolCall(brief.Groups["name"].Value, brief.Groups["status"].Value.ToLowerInvariant(),
                    error is { Length: > 0 } ? error : null, brief.Groups["preview"].Value.Trim() is { Length: > 0 } preview ? preview : null), null));
                pos = after;
            }
            else if (PartHead.Match(line) is { Success: true } part && (page && draft.Part > 0 ? Index(part) == draft.Part + 1 : Index(part) > draft.Part))
            {
                draft.Part = Index(part);
                if (Tool(text, part.Groups["rest"].Value, after, draft, next, last, page) is { } call)
                {
                    draft.Segments.Add(new OpenCodeSessionSegment(null, call.Tool, null));
                    if (call.Offset > 0) draft.Segments.Add(new OpenCodeSessionSegment(null, null, null, "输出从第 " + Count(call.Offset) + " 字开始"));
                    pos = call.End;
                }
                else
                {
                    var end = BlockEnd(text, after, draft, next, last, page);
                    var label = part.Groups["rest"].Value;
                    var content = text[after..end].Trim('\n');
                    draft.Segments.Add(label == "text" ? new OpenCodeSessionSegment(Uncut(content, true), null, null)
                        : new OpenCodeSessionSegment(Uncut(content, label == "reasoning"), null, null, null, label == "reasoning" ? "思考" : label));
                    pos = end;
                }
            }
            else if (line == "Metadata:" && draft.Segments.Count > 0 && draft.Segments[^1].Tool is { Input: not null, Extra: null } owner)
            {
                var end = text.IndexOf("\n\n", after, StringComparison.Ordinal) is var blank and >= 0 ? blank : text.Length;
                draft.Segments[^1] = new OpenCodeSessionSegment(null, owner with { Extra = Uncut(text[after..end], false) }, null);
                pos = end;
            }
            else if (Fact(draft.Type, line) is { } fact)
            {
                draft.Segments.Add(new OpenCodeSessionSegment(null, null, null, fact));
                pos = after;
            }
            else
            {
                var end = BlockEnd(text, pos, draft, next, last, page);
                var content = text[pos..end].Trim('\n');
                draft.Segments.Add(MessageError.Match(content) is { Success: true } failed
                    ? new OpenCodeSessionSegment(null, null, Uncut(content[failed.Length..], false))
                    : new OpenCodeSessionSegment(Uncut(content, true), null, null));
                pos = end;
            }
        }

        if (draft is not null) entries.Add(draft.Build());
        return entries;
    }

    private static string LineAt(string text, int pos)
        => text.IndexOf('\n', pos) is var end and >= 0 ? text[pos..end] : text[pos..];

    private static int Index(Match match) => int.TryParse(match.Groups["i"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : 0;

    private static EntryDraft? EntryStart(string line, int next, int last)
    {
        if (!line.StartsWith("## #", StringComparison.Ordinal) || EntryHead.Match(line) is not { Success: true } head) return null;
        if (!int.TryParse(head.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < next || number > last) return null;
        var time = head.Groups["time"].Value.Trim();
        return new EntryDraft
        {
            Number = number, Type = head.Groups["type"].Value, Time = time is "unknown time" or "" ? null : time,
            Model = head.Groups["model"].Success ? head.Groups["model"].Value.Trim() : null,
        };
    }

    /// <summary>The localized note for one of the plugin's "there is more" lines (empty = nothing worth saying); null when the line is not one.</summary>
    private static string? Footer(string line)
    {
        if (line.Length == 0 || line[0] is not ('S' or '#' or '(' or 'R' or 'T')) return null;
        if (Stopped.Match(line) is { Success: true } stopped) return "已达输出上限，第 " + stopped.Groups["n"].Value + " 条及之后的消息没有读出";
        if (Oversized.Match(line) is { Success: true } oversized) return "第 " + oversized.Groups["n"].Value + " 条消息过长（" + oversized.Groups["c"].Value + " 字），没有读出";
        if (PageLeft.Match(line) is { Success: true } left)
            return left.Groups["r"].Value == "0" ? string.Empty : "这一部分共 " + left.Groups["t"].Value + " 字，还有 " + left.Groups["r"].Value + " 字没有读出";
        if (PartsLeft.Match(line) is { Success: true } parts) return "第 " + parts.Groups["k"].Value + " 部分及之后的内容没有读出";
        return null;
    }

    /// <summary>The trailing fact a message type prints ("Outcome: succeeded" on idle, "Agent: a → b" on a switch).</summary>
    private static string? Fact(string type, string line)
    {
        string? After(string prefix) => line.StartsWith(prefix, StringComparison.Ordinal) ? line[prefix.Length..].Trim() : null;
        return type switch
        {
            "idle" when After("Outcome: ") is { } outcome => "结果：" + (outcome == "unknown" ? "未知" : OpenCodeStepRunPresentation.DescribeAsyncState(outcome)),
            "compaction" when After("Compaction: ") is { } status => "压缩" + OpenCodeStepRunPresentation.DescribeAsyncState(status),
            "agent-switched" when After("Agent: ") is { } agent => "智能体：" + agent,
            "model-switched" when After("Model: ") is { } model => "模型：" + model,
            "location-switched" when After("Location: ") is { } location => "位置：" + location,
            "shell" when After("Shell: ") is { } shell => "状态：" + string.Join(" · ", shell.Split(" · ").Select(item
                => item.StartsWith("exit ", StringComparison.Ordinal) ? "退出码 " + item["exit ".Length..] : OpenCodeStepRunPresentation.DescribeAsyncState(item))),
            _ => null,
        };
    }

    /// <summary>Where the block starting at <paramref name="from"/> ends: the blank line before the next landmark, or the end.</summary>
    private static int BlockEnd(string text, int from, EntryDraft draft, int next, int last, bool page)
    {
        for (var at = text.IndexOf("\n\n", from, StringComparison.Ordinal); at >= 0; at = text.IndexOf("\n\n", at + 1, StringComparison.Ordinal))
        {
            var start = at + 2;
            while (start < text.Length && text[start] == '\n') start++;
            if (start >= text.Length) return at;
            var line = LineAt(text, start);
            if (Footer(line) is not null || EntryStart(line, next, last) is not null || Fact(draft.Type, line) is not null || line == "Metadata:" || MessageError.IsMatch(line)
                || BriefTool.Match(line) is { Success: true } brief && Index(brief) > draft.Part
                || PartHead.Match(line) is { Success: true } part && (page ? Index(part) == draft.Part + 1 : Index(part) > draft.Part)) return at;
        }

        return text.Length;
    }

    /// <summary>
    /// A tool call printed with its payloads. Input and output are cut by the lengths the plugin declares; when a
    /// payload was shortened, by the plugin's own "(N chars total). Read:" terminator. Null when neither fits, and the
    /// caller then keeps the whole block as text.
    /// </summary>
    private static (OpenCodeSessionToolCall Tool, int End, int Offset)? Tool(string text, string heading, int pos, EntryDraft draft, int next, int last, bool page)
    {
        string? error = null;
        // mode=message prints the error on its own line; a listing prints it on the heading.
        if (page && LineAt(text, Math.Min(pos, text.Length)) is var errorLine && errorLine.StartsWith("[Tool error] ", StringComparison.Ordinal) && ToolHead.IsMatch(heading))
        {
            var input = text.IndexOf("\nInput (", pos, StringComparison.Ordinal);
            var output = OutputLine.Match(text, pos);
            var stop = input >= 0 && (!output.Success || input < output.Index) ? input : output.Success ? output.Index : -1;
            if (stop < 0) return null;
            error = text[(pos + "[Tool error] ".Length)..stop].Trim();
            pos = stop + 1;
        }

        if (ToolHead.Match(heading) is not { Success: true } head) return null;
        if (head.Groups["error"].Success) error = head.Groups["error"].Value.Trim();
        string? payload = null, extra = null;
        if (InputHead.Match(text, pos) is { Success: true } declared)
        {
            var start = pos + declared.Length;
            if (!int.TryParse(declared.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var length)) return null;
            int end;
            if (start + length <= text.Length && (At(text, start + length, "\nOutput (") || page && At(text, start + length, "\nMetadata:\n"))) end = start + length;
            else if (Shortened(text, start, length, "\nOutput (") is { } shortened) end = shortened;
            else if (page && OutputLine.Match(text, start) is { Success: true } cutOutput && InputCut.Match(text[start..cutOutput.Index]) is { Success: true } cutInput)
            {
                payload = text[start..(start + cutInput.Index)] + "\n…（输入过长，已截断）";
                end = cutOutput.Index;
            }
            else return null;

            payload ??= Uncut(text[start..end], false);
            pos = end + 1;
            if (page && At(text, pos, "Metadata:\n"))
            {
                if (OutputLine.Match(text, pos) is not { Success: true } output) return null;
                extra = text[(pos + "Metadata:\n".Length)..output.Index];
                pos = output.Index + 1;
            }
        }
        else if (!page) return null;

        if (OutputHead.Match(text, pos) is not { Success: true } result || result.Groups["page"].Success != page) return null;
        var from = pos + result.Length;
        if (!int.TryParse(result.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var size)) return null;
        var offset = result.Groups["o"].Success && int.TryParse(result.Groups["o"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var skipped) ? skipped : 0;
        var exact = from + Math.Max(0, size - offset);
        // mode=message pages the raw output: when it did not fit, the plugin's "(P chars total; R remaining)" line follows.
        var left = page ? text.IndexOf("\n\n(" + result.Groups["n"].Value + " chars total; ", from, StringComparison.Ordinal) : -1;
        int until;
        if (exact == text.Length || exact < text.Length && At(text, exact, "\n\n")) until = exact;
        else if (left >= 0 && PageLeft.IsMatch(LineAt(text, left + 2))) until = left;
        else if (!page && Shortened(text, from, size, null) is { } shortened) until = shortened;
        else until = BlockEnd(text, from, draft, next, last, page);
        var printed = text[from..until];
        return (new OpenCodeSessionToolCall(head.Groups["name"].Value, head.Groups["status"].Value.ToLowerInvariant(), error is { Length: > 0 } ? error : null,
            null, payload, Uncut(printed, false), extra), until, offset);
    }

    private static bool At(string text, int pos, string value)
        => pos >= 0 && pos <= text.Length && string.CompareOrdinal(text, pos, value, 0, value.Length) == 0;

    /// <summary>End of a shortened payload: just past the plugin's "(N chars total). Read: …" line for this payload.</summary>
    private static int? Shortened(string text, int from, int length, string? followedBy)
    {
        for (var match = ExcerptEnd.Match(text, from); match.Success; match = match.NextMatch())
        {
            if (match.Groups["t"].Value != length.ToString(CultureInfo.InvariantCulture)) continue;
            var end = match.Index + match.Length;
            if (followedBy is null ? end == text.Length || At(text, end, "\n\n") : At(text, end, followedBy)) return end;
        }

        return null;
    }

    /// <summary>
    /// The plugin shortens long text as "head\n… [N chars omitted] …\ntail\n(T chars total). Read: session_read({...})".
    /// The recipe is for the agent; the reader gets the head, a note saying how much is missing, and the tail.
    /// </summary>
    private static string Uncut(string text, bool markdown)
    {
        if (ExcerptTail.Match(text) is not { Success: true } cut)
            return text.EndsWith(Truncated, StringComparison.Ordinal) ? text[..^Truncated.Length].TrimEnd() + (markdown ? "\n\n*…（内容过长，已截断）*" : "\n…（内容过长，已截断）") : text;
        var head = text[..cut.Index];
        var note = "…（中间省略 " + cut.Groups["n"].Value + " 字，全文 " + cut.Groups["t"].Value + " 字）…";
        var tail = cut.Groups["tail"].Success ? cut.Groups["tail"].Value : string.Empty;
        if (!markdown) return head + "\n" + note + (tail.Length > 0 ? "\n" + tail : "");
        // A cut inside a fenced block would swallow the note (and the tail) into the code.
        var open = head.Split('\n').Count(line => line.TrimStart().StartsWith("```", StringComparison.Ordinal)) % 2 == 1;
        return head.TrimEnd() + (open ? "\n```" : "") + "\n\n*" + note + "*" + (tail.Length > 0 ? "\n\n" + tail : "");
    }

    private static OpenCodeSessionReading? MessagePage(string body, List<OpenCodeSessionFact> facts, List<string> notes, ReadingFactory result)
    {
        var lines = body.Split('\n');
        if (lines.Length < 2 || EntryHead.Match(lines[0]) is not { Success: true } head || MessageId.Match(lines[1]) is not { Success: true } id
            || !int.TryParse(head.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)) return null;
        // The header block is "header / Message ID / optional error"; the rest is the same block grammar as a listing.
        var rest = body[(lines[0].Length + 1 + lines[1].Length)..].TrimStart('\n');
        if (Entries(lines[0] + "\n\n" + rest, number, number, true, notes) is not { Count: 1 } entries) return null;
        facts.Add(new OpenCodeSessionFact("消息 ID", id.Groups["id"].Value));
        var entry = entries[0];
        var scope = "第 " + Count(number) + " 条消息";
        var cut = notes.Any(note => note.EndsWith("没有读出", StringComparison.Ordinal));
        return result(OpenCodeSessionReadKind.Message, scope + " · 共 " + id.Groups["k"].Value + " 个部分", scope + (cut ? " · 未读完" : ""), entries: entries,
            notice: entry.Segments.Count == 0 && notes.Count == 0 ? "这条消息没有内容" : null);
    }

    // ---- search (mode=search)

    private static OpenCodeSessionReading? Search(string body, Match head, List<string> notes, ReadingFactory result)
    {
        string query;
        try
        {
            using var document = JsonDocument.Parse(head.Groups["q"].Value);
            query = document.RootElement.GetString() ?? string.Empty;
        }
        catch (JsonException)
        {
            return null;
        }

        var hits = new List<OpenCodeSessionHit>();
        var lines = body[head.Length..].Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].Length == 0) continue;
            if (HitHead.Match(lines[i]) is { Success: true } hit && i + 1 < lines.Length && (i == 0 || lines[i - 1].Length == 0)
                && int.TryParse(hit.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                var field = hit.Groups["field"].Value;
                var dot = field.LastIndexOf('.');
                var tool = dot > 0 && field[(dot + 1)..] is "input" or "output" ? field[..dot] : null;
                hits.Add(new OpenCodeSessionHit(number, hit.Groups["type"].Value, tool, tool is null ? field : field[(dot + 1)..], lines[++i]));
            }
            else if (MoreHits.Match(lines[i]) is { Success: true } more) notes.Add("还有 " + more.Groups["n"].Value + " 处命中没有列出");
            else if (lines[i].StartsWith("Search output budget reached. Read this hit: session_read(", StringComparison.Ordinal)) notes.Add("已达输出上限，其余命中没有列出");
            else notes.Add(lines[i]);
        }

        var total = head.Groups["h"].Value;
        var brief = "搜索“" + query + "”：" + (total == "0" ? "没有命中" : total + " 处命中");
        return result(OpenCodeSessionReadKind.Search, total == "0" ? null : total + " 处命中 · " + head.Groups["m"].Value + " 条消息", brief, hits: hits,
            notice: total == "0" ? "没有找到“" + query + "”" : null, query: query);
    }

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>The one-line size of a brief section for its title ("3/3 完成 · 来自第 19 条消息", "4 个", "第 10–21 条，共 21 条").</summary>
    internal static string? SectionDigest(OpenCodeSessionSection section)
    {
        var size = section.Todos.Count > 0 ? Count(section.Todos.Count(todo => todo.Status == "completed")) + "/" + Count(section.Todos.Count) + " 完成"
            : section.Rows.Count > 0 ? Count(section.Rows.Count) + " 个"
            : section.Entries.Count > 0 && section.Caption is null ? Count(section.Entries.Count) + " 条" : null;
        return string.Join(" · ", new[] { size, section.Caption }.Where(part => part is not null)) is { Length: > 0 } digest ? digest : null;
    }

    // ------------------------------------------------------------------ session_diff / session_read mode=diff

    internal static bool IsSessionDiff(OpenCodeToolRowModel model)
        => string.Equals(model.ToolName?.Trim(), "session_diff", StringComparison.OrdinalIgnoreCase)
            || IsSessionRead(model.ToolName) && OpenCodeToolDetailBuiltinData.StringValue(OpenCodeToolDetailBuiltinData.Input(model), "mode")?.Trim().ToLowerInvariant() == "diff";

    /// <summary>What a diff call really answered; null when it is not a diff call or the answer is unrecognised.</summary>
    internal static OpenCodeSessionChanges? Changes(OpenCodeToolRowModel model)
    {
        if (!IsSessionDiff(model)) return null;
        int? Int(string name) => model.State is { ValueKind: JsonValueKind.Object } state && state.TryGetProperty("metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object
            && metadata.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;
        int? files = Int("files"), additions = Int("additions"), deletions = Int("deletions");
        // Without an output there is nothing to remember against (and nothing to parse: the counts alone decide).
        if (model.OutputText is not { } output) return ParseChanges(null, files, additions, deletions);
        var answers = Parsed.GetOrCreateValue(output);
        lock (answers)
        {
            if (answers.Changes is not { } known || known.Files != files || known.Additions != additions || known.Deletions != deletions)
                answers.Changes = known = (files, additions, deletions, ParseChanges(output, files, additions, deletions));
            return known.Value;
        }
    }

    internal static OpenCodeSessionChanges? ParseChanges(string? output, int? files = null, int? additions = null, int? deletions = null)
    {
        Interlocked.Increment(ref _parses);
        // Real patches: the counts are the server's (metadata.files > 0), never a guess from the text.
        if (files is > 0)
            return new OpenCodeSessionChanges(OpenCodeSessionChangeState.Recorded, Count(files.Value) + " 个文件"
                + (additions is { } plus && deletions is { } minus ? " · +" + Count(plus) + " −" + Count(minus) : ""), null, null, Array.Empty<OpenCodeSessionRow>(), Array.Empty<string>());
        if (string.IsNullOrWhiteSpace(output)) return null;
        var text = Normalize(output).Trim();
        var notes = new List<string>();
        if (text.StartsWith(ServiceNotice + "\n\n", StringComparison.Ordinal))
        {
            text = text[(ServiceNotice.Length + 2)..];
            notes.Add(ServiceNote);
        }

        var written = new List<OpenCodeSessionRow>();
        OpenCodeSessionChanges Result(OpenCodeSessionChangeState state, string brief, string? file = null, string? reason = null)
            => new(state, brief + (written.Count > 0 ? " · 写入过 " + Count(written.Count) + " 个文件" : ""), file, reason, written, notes);


        var first = LineAt(text, 0);
        var rest = text[first.Length..];
        if (rest.Length > 0)
        {
            const string heading = "\n\n## Files written or edited\n";
            if (first.StartsWith("Session read is unavailable: ", StringComparison.Ordinal))
                return Result(OpenCodeSessionChangeState.Unavailable, "无法读取这个会话", reason: rest.Trim());
            if (first.StartsWith("Session not found: ", StringComparison.Ordinal) && rest.Trim() == ServiceNotice)
            {
                notes.Add(ServiceNote);
                return Result(OpenCodeSessionChangeState.NotFound, "未找到这个会话");
            }

            if (!rest.StartsWith(heading, StringComparison.Ordinal)) return null;
            var list = rest[heading.Length..];
            if (SectionCut.Match(list) is { Success: true } cut)
            {
                list = list[..cut.Index];
                notes.Add("文件列表过长，已截断");
            }

            foreach (var line in list.Split('\n'))
            {
                if (FileLine.Match(line) is { Success: true } file) written.Add(WrittenFile(file));
                else if (MoreLine.Match(line) is { Success: true } more) notes.Add("还有 " + more.Groups["n"].Value + " 个文件没有列出");
                else if (line.Length > 0) notes.Add(line);
            }
        }

        const string unavailable = "Snapshot diffs are unavailable for this session: ";
        const string noneFor = "No snapshot diff is recorded for ";
        if (first == "Snapshot diffs are not recorded for this session.") return Result(OpenCodeSessionChangeState.NotRecorded, "未记录文件改动");
        if (first.StartsWith(unavailable, StringComparison.Ordinal)) return Result(OpenCodeSessionChangeState.Unavailable, "无法读取文件改动", reason: first[unavailable.Length..].Trim());
        if (first == "Snapshot diffs are unavailable: the background service could not be read.") return Result(OpenCodeSessionChangeState.Unavailable, "无法读取文件改动", reason: "后台服务不可用");
        if (first.StartsWith(noneFor, StringComparison.Ordinal) && first.EndsWith('.')) return Result(OpenCodeSessionChangeState.NoneForFile, "这个文件没有记录改动", first[noneFor.Length..^1]);
        if (rest.Length > 0) return null;
        if (first == "No file diffs for this session.") return Result(OpenCodeSessionChangeState.None, "没有文件改动");
        if (first == "No file diffs available for this session in standalone mode.") return Result(OpenCodeSessionChangeState.Unavailable, "无法读取文件改动", reason: "后台服务不可用");
        if (first.StartsWith("Session not found: ", StringComparison.Ordinal)) return Result(OpenCodeSessionChangeState.NotFound, "未找到这个会话");
        return null;
    }

    // ------------------------------------------------------------------ shared

    /// <summary>The plugin's English truncation marker becomes a short Chinese note; message text itself is never altered.</summary>
    private static string Clean(string text)
        => text.EndsWith(Truncated, StringComparison.Ordinal) ? text[..^Truncated.Length].TrimEnd() + "\n\n*…（内容过长，已截断）*" : text;

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static bool HasNext(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object && String(document.RootElement, "next") is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string? Metadata(OpenCodeToolRowModel model, string name)
        => model.State is { ValueKind: JsonValueKind.Object } state && state.TryGetProperty("metadata", out var metadata)
            ? String(metadata, name) : null;

    private static string? String(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { } text && !string.IsNullOrWhiteSpace(text) ? text : null;
}
