using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Text;

namespace FluentCode.Pages.OpenCode;

/// <summary>
/// 读取会话 / 会话列表 / 查看会话差异 detail views, for both session-reader generations (0.1.2 turn transcripts; 0.2.0
/// numbered messages, resume brief, single message, search). The plugin's text output is parsed by
/// <see cref="OpenCodeSessionToolData"/>; when it does not match a known format these return null and the popup keeps
/// the generic input/output view (the large view's 原始数据 toggle still shows the raw payload).
/// </summary>
internal static partial class OpenCodeToolDetailBuiltins
{
    private const int ToolRunInlineRows = 6;

    // ------------------------------------------------------------------ session_read

    private static FrameworkElement? SessionRead(OpenCodeToolRowModel model, bool compact)
    {
        if (OpenCodeSessionToolData.IsSessionDiff(model)) return SessionChanges(model, compact);
        if (OpenCodeSessionToolData.Read(model) is { } transcript) return SessionTranscript(transcript, compact);
        return OpenCodeSessionToolData.Reading(model) is { } reading ? SessionReading(model, reading, compact) : null;
    }

    /// <summary>session-reader 0.1.2: the transcript grouped by turn.</summary>
    private static FrameworkElement SessionTranscript(OpenCodeSessionTranscript transcript, bool compact)
    {
        var panel = new StackPanel { Spacing = 16 };
        var facts = new[]
        {
            OpenCodeSessionToolData.ModeLabel(transcript.Mode),
            transcript.Scope,
            transcript.Turns.Count > 0 ? transcript.Turns.Count.ToString(CultureInfo.InvariantCulture) + " 轮对话" : null,
            transcript.HasMore ? "还有更早的消息" : null,
        };
        panel.Children.Add(Header(OpenCodeExecuteInnerCatalog.SessionGlyph, transcript.Title ?? "会话", Join(facts),
            Join(new[] { transcript.SessionId, transcript.Directory })));
        if (transcript.Notice is { } notice) panel.Children.Add(Notice("\uE946", notice, null));

        var shown = compact ? Math.Min(transcript.Turns.Count, OpenCodeSessionToolData.CompactTurns) : transcript.Turns.Count;
        var hidden = transcript.Turns.Count - shown;
        if (shown == 0) return panel;
        var turns = new StackPanel { Spacing = compact ? 14 : 22 };
        AutomationProperties.SetAutomationId(turns, "OpenCodeToolDetailSessionTurns");
        // The hover preview shows the latest turns (most relevant to "what happened"), oldest first.
        if (hidden > 0)
        {
            var earlier = OpenCodeToolDetailContent.Caption("前面还有 " + hidden.ToString(CultureInfo.InvariantCulture) + " 轮 · 点击查看全部");
            AutomationProperties.SetAutomationId(earlier, "OpenCodeToolDetailMore");
            turns.Children.Add(earlier);
        }

        foreach (var turn in transcript.Turns.Skip(hidden)) turns.Children.Add(SessionTurn(turn, compact));
        panel.Children.Add(turns);
        return panel;
    }

    /// <summary>“第 N 轮” rule, then the user's prompt in a soft bubble and the assistant's reply / tool runs below it.</summary>
    private static FrameworkElement SessionTurn(OpenCodeSessionTurn turn, bool compact)
    {
        var panel = new StackPanel { Spacing = 10 };
        AutomationProperties.SetAutomationId(panel, "OpenCodeToolDetailSessionTurn." + turn.Number.ToString(CultureInfo.InvariantCulture));
        var label = "第 " + turn.Number.ToString(CultureInfo.InvariantCulture) + " 轮";
        AutomationProperties.SetName(panel, label);
        var rule = new Grid { ColumnSpacing = 10 };
        rule.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rule.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var caption = OpenCodeInteractionUi.StyledText(label, OpenCodeInteractionUi.CaptionStyleKey);
        OpenCodeToolTheme.Apply(caption, OpenCodeToolTheme.Text(OpenCodeToolTheme.TextTertiary, OpenCodeInteractionUi.CaptionStyleKey));
        rule.Children.Add(caption);
        var line = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Center };
        OpenCodeToolTheme.Apply(line, OpenCodeInteractionUi.TryStyle("OpenCodeDividerSurfaceStyle"));
        Grid.SetColumn(line, 1);
        rule.Children.Add(line);
        panel.Children.Add(rule);
        foreach (var message in turn.Messages) panel.Children.Add(SessionMessage(message, compact));
        return panel;
    }

    private static FrameworkElement SessionMessage(OpenCodeSessionMessage message, bool compact)
    {
        var body = new StackPanel { Spacing = 8 };
        var speaker = OpenCodeSessionToolData.SpeakerLabel(message.Speaker);
        AutomationProperties.SetName(body, speaker);
        var who = OpenCodeInteractionUi.StyledText(speaker, OpenCodeInteractionUi.CaptionStyleKey);
        OpenCodeToolTheme.Apply(who, OpenCodeInteractionUi.TryStyle(OpenCodeInteractionUi.CaptionSubtleStyleKey));
        body.Children.Add(who);

        var tools = new List<OpenCodeSessionToolCall>();
        void FlushTools()
        {
            if (tools.Count == 0) return;
            body.Children.Add(ToolRun(tools.ToArray(), compact));
            tools.Clear();
        }

        foreach (var segment in message.Segments)
        {
            if (segment.Tool is { } tool) { tools.Add(tool); continue; }
            FlushTools();
            if (segment.Error is { } error)
                body.Children.Add(StateLine(StatusGlyph("\uE783", OpenCodeToolTheme.Critical), error, OpenCodeToolTheme.Critical));
            else if (segment.Text is { } text)
                body.Children.Add(message.Speaker == OpenCodeSessionSpeaker.Compaction && !compact
                    ? Disclosure("压缩摘要 · " + text.Length.ToString(CultureInfo.InvariantCulture) + " 字符", MarkdownBody(text), false)
                    : MarkdownBody(compact ? OpenCodeToolDetailBuiltinData.Excerpt(text, 3).Excerpt : text));
        }

        FlushTools();
        if (message.Speaker != OpenCodeSessionSpeaker.User) return body;
        // The prompt reads as a bubble, the same soft fill the conversation uses for user turns.
        var bubble = new Border { Child = body, Padding = new Thickness(12, 8, 12, 10), CornerRadius = new CornerRadius(8) };
        OpenCodeToolTheme.Apply(bubble, OpenCodeInteractionUi.TryStyle("OpenCodeSubtleSurfaceStyle"));
        return bubble;
    }

    /// <summary>
    /// Consecutive tool badges. Hover: one summary line. Large view: up to six compact rows inline; longer runs fold into
    /// an expander (opened when a call failed). Tool payloads are never part of the transcript.
    /// </summary>
    private static FrameworkElement ToolRun(IReadOnlyList<OpenCodeSessionToolCall> tools, bool compact)
    {
        var failed = tools.Count(tool => tool.Failed);
        var names = tools.Select(tool => OpenCodeToolRowPresentation.DisplayName(tool.Name)).Distinct(StringComparer.Ordinal).ToArray();
        var summary = "调用了 " + tools.Count.ToString(CultureInfo.InvariantCulture) + " 个工具 · "
            + string.Join("、", names.Take(3)) + (names.Length > 3 ? " 等" : "")
            + (failed > 0 ? " · " + failed.ToString(CultureInfo.InvariantCulture) + " 个失败" : "");
        if (compact)
        {
            var line = StateLine(new FontIcon { Glyph = "\uE90F", FontSize = 12 }, summary, failed > 0 ? OpenCodeToolTheme.Critical : OpenCodeToolTheme.TextSecondary);
            AutomationProperties.SetName(line, summary);
            return line;
        }

        var rows = new StackPanel { Spacing = 2 };
        AutomationProperties.SetName(rows, summary);
        foreach (var tool in tools) rows.Children.Add(ToolCallRow(tool));
        if (tools.Count <= ToolRunInlineRows) return rows;
        return Disclosure(summary, rows, failed > 0);
    }

    private static FrameworkElement ToolCallRow(OpenCodeSessionToolCall tool)
    {
        var grid = new Grid { ColumnSpacing = 8, MinHeight = 22 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var glyph = OpenCodeExecuteInnerCatalog.FindNonFile(tool.Name)?.Glyph ?? OpenCodeToolPartView.KindGlyph(OpenCodeToolRowPresentation.Classify(tool.Name));
        var icon = StatusGlyph(glyph, tool.Failed ? OpenCodeToolTheme.Critical : OpenCodeToolTheme.TextSecondary);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 3, 0, 0);
        grid.Children.Add(icon);
        var name = OpenCodeToolRowPresentation.DisplayName(tool.Name);
        var labels = new StackPanel { Spacing = 0 };
        labels.Children.Add(OpenCodeInteractionUi.StyledText(name, OpenCodeInteractionUi.BodyStyleKey));
        if (tool.Target is { } target)
        {
            // What the call was about (a path, a command, a query), on one line; the full text is in the tooltip.
            var about = OpenCodeToolDetailContent.Caption(target);
            about.TextWrapping = TextWrapping.NoWrap;
            about.TextTrimming = TextTrimming.CharacterEllipsis;
            ToolTipService.SetToolTip(about, target);
            labels.Children.Add(about);
        }

        if (tool.Detail is { } detail)
        {
            // Error snippet for failed calls, or a fact such as a shell's exit code.
            var note = OpenCodeToolDetailContent.Caption(detail);
            if (tool.Failed) OpenCodeToolTheme.Apply(note, OpenCodeToolTheme.Text(OpenCodeToolTheme.Critical, OpenCodeInteractionUi.CaptionStyleKey));
            labels.Children.Add(note);
        }

        Grid.SetColumn(labels, 1);
        grid.Children.Add(labels);
        var status = tool.Failed ? "失败" : tool.Running ? "运行中" : tool.Status is "completed" ? "" : tool.Status;
        if (status.Length > 0)
        {
            var text = OpenCodeToolDetailContent.Caption(status);
            if (tool.Failed) OpenCodeToolTheme.Apply(text, OpenCodeToolTheme.Text(OpenCodeToolTheme.Critical, OpenCodeInteractionUi.CaptionStyleKey));
            Grid.SetColumn(text, 2);
            grid.Children.Add(text);
        }

        AutomationProperties.SetName(grid, name + (tool.Target is null ? "" : "，" + tool.Target) + (status.Length > 0 ? "，" + status : ""));
        if (!tool.HasPayload) return grid;

        // detail=full / mode=message: what went in and what came back, folded so the run still reads as a list.
        var payload = new StackPanel { Spacing = 12 };
        if (tool.Input is { Length: > 0 } input) payload.Children.Add(Section("输入", OpenCodeToolDetailContent.CodeBlock(input)));
        if (tool.Output is { } output)
            payload.Children.Add(Section("输出", output.Length > 0 ? OpenCodeToolDetailContent.CodeBlock(output) : OpenCodeToolDetailContent.Caption("没有输出")));
        if (tool.Extra is { Length: > 0 } extra) payload.Children.Add(Section("元数据", OpenCodeToolDetailContent.CodeBlock(extra)));
        var row = new StackPanel { Spacing = 4 };
        row.Children.Add(grid);
        var fold = Disclosure("输入与输出", payload, false);
        fold.Margin = new Thickness(24, 0, 0, 4);
        row.Children.Add(fold);
        return row;
    }

    // ------------------------------------------------------------------ session_read (session-reader 0.2.0)

    private const int CompactHits = 4;
    private const int CompactRows = 6;

    private static FrameworkElement SessionReading(OpenCodeToolRowModel model, OpenCodeSessionReading reading, bool compact)
    {
        var input = OpenCodeToolDetailBuiltinData.Input(model);
        var panel = new StackPanel { Spacing = 16 };
        var requested = OpenCodeToolDetailBuiltinData.StringValue(input, "mode")?.Trim().ToLowerInvariant();
        string? mode = reading.Kind switch
        {
            OpenCodeSessionReadKind.Summary => "概要",
            OpenCodeSessionReadKind.Search => reading.Query is { Length: > 0 } query ? "搜索“" + query + "”" : "搜索",
            OpenCodeSessionReadKind.Messages => requested is "recent" or "slice" ? OpenCodeSessionToolData.ModeLabel(requested) : null,
            _ => null,
        };
        // A type / tool filter explains why the message numbers are not consecutive.
        var filters = reading.Kind is OpenCodeSessionReadKind.Messages or OpenCodeSessionReadKind.Search ? new[]
        {
            OpenCodeToolDetailBuiltinData.StringValue(input, "type") is { Length: > 0 } type ? "只看" + OpenCodeSessionToolData.TypeLabel(type.Trim()) : null,
            OpenCodeToolDetailBuiltinData.StringValue(input, "tool") is { Length: > 0 } tool ? "只看“" + OpenCodeToolRowPresentation.DisplayName(tool) + "”调用" : null,
        } : Array.Empty<string?>();
        panel.Children.Add(Header(OpenCodeExecuteInnerCatalog.SessionGlyph, reading.Title ?? "会话", Join(new[] { mode, reading.Scope }.Concat(filters)),
            Join(new[] { reading.SessionId, reading.Directory })));
        if (reading.Notice is { } notice) panel.Children.Add(Notice("\uE946", notice, null));
        var facts = compact && reading.Kind == OpenCodeSessionReadKind.Summary
            ? reading.Facts.Where(fact => fact.Label is "结束方式" or "智能体" or "模型").ToArray() : reading.Facts;
        if (facts.Count > 0) panel.Children.Add(SessionFacts(facts));
        if (reading.Notes.Count > 0) panel.Children.Add(SessionNotes(reading.Notes));

        switch (reading.Kind)
        {
            case OpenCodeSessionReadKind.Summary:
                for (var i = 0; i < reading.Sections.Count; i++)
                    panel.Children.Add(compact ? SessionSectionLine(reading.Sections[i]) : SessionSection(reading.Sections[i], i));
                if (compact && reading.Sections.Count > 0)
                {
                    var more = OpenCodeToolDetailContent.Caption("点击查看完整概要");
                    AutomationProperties.SetAutomationId(more, "OpenCodeToolDetailMore");
                    panel.Children.Add(more);
                }

                break;
            case OpenCodeSessionReadKind.Search:
                if (reading.Hits.Count == 0) break;
                var hits = new StackPanel { Spacing = 10 };
                AutomationProperties.SetAutomationId(hits, "OpenCodeToolDetailSessionHits");
                var shown = compact ? Math.Min(reading.Hits.Count, CompactHits) : reading.Hits.Count;
                for (var i = 0; i < shown; i++) hits.Children.Add(SessionHit(reading.Hits[i], reading.Query, i));
                panel.Children.Add(hits);
                AddMore(panel, reading.Hits.Count - shown, "处命中");
                break;
            default:
                if (reading.Entries.Count > 0) panel.Children.Add(SessionEntries(reading.Entries, compact, "OpenCodeToolDetailSessionMessage"));
                break;
        }

        return panel;
    }

    /// <summary>Label | value lines for the brief's header (how it ended, agent, model, cost, …). A line the client does not know is shown as printed.</summary>
    private static FrameworkElement SessionFacts(IReadOnlyList<OpenCodeSessionFact> facts)
    {
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 4 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        AutomationProperties.SetAutomationId(grid, "OpenCodeToolDetailSessionFacts");
        for (var i = 0; i < facts.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var value = OpenCodeInteractionUi.StyledText(facts[i].Value, OpenCodeInteractionUi.CaptionStyleKey, true);
            value.TextWrapping = TextWrapping.Wrap;
            Grid.SetRow(value, i);
            if (facts[i].Label.Length == 0) Grid.SetColumnSpan(value, 2);
            else
            {
                var label = OpenCodeToolDetailContent.Caption(facts[i].Label);
                label.TextWrapping = TextWrapping.NoWrap;
                label.IsTextSelectionEnabled = false;
                Grid.SetRow(label, i);
                grid.Children.Add(label);
                Grid.SetColumn(value, 1);
            }

            grid.Children.Add(value);
        }

        return grid;
    }

    /// <summary>What the server left out or cut (output budget, active context only): one quiet line each, never hidden.</summary>
    private static FrameworkElement SessionNotes(IReadOnlyList<string> notes)
    {
        var panel = new StackPanel { Spacing = 4 };
        AutomationProperties.SetAutomationId(panel, "OpenCodeToolDetailSessionNotes");
        foreach (var note in notes) panel.Children.Add(StateLine(StatusGlyph("\uE946", OpenCodeToolTheme.TextSecondary), note, OpenCodeToolTheme.TextSecondary));
        return panel;
    }

    /// <summary>Hover preview of a brief: one line per section ("最新 To Do · 3/3 完成").</summary>
    private static FrameworkElement SessionSectionLine(OpenCodeSessionSection section)
        => SectionTitle(section.Title, OpenCodeSessionToolData.SectionDigest(section));

    private static FrameworkElement SessionSection(OpenCodeSessionSection section, int index)
    {
        var panel = new StackPanel { Spacing = 8 };
        // The same message number can appear in two sections (a prompt and a last step), so ids carry the section.
        var id = "OpenCodeToolDetailSessionSection." + index.ToString(CultureInfo.InvariantCulture);
        AutomationProperties.SetAutomationId(panel, id);
        AutomationProperties.SetName(panel, section.Title);
        panel.Children.Add(SectionTitle(section.Title, OpenCodeSessionToolData.SectionDigest(section)));
        if (section.Entries.Count > 0) panel.Children.Add(SessionEntries(section.Entries, false, id + ".Message"));
        if (section.Todos.Count > 0)
        {
            var todos = new StackPanel { Spacing = 2 };
            for (var i = 0; i < section.Todos.Count; i++) todos.Children.Add(OpenCodeSessionInsightsView.TodoRow(section.Todos[i], i, "OpenCodeToolDetailTodoItem."));
            panel.Children.Add(todos);
        }

        if (section.Rows.Count > 0) panel.Children.Add(SessionRows(section.Rows, section.Rows.Count));
        if (section.Text is { } text)
            panel.Children.Add(text.Length > 600 ? Disclosure("展开 · " + text.Length.ToString(CultureInfo.InvariantCulture) + " 字", MarkdownBody(text), false) : MarkdownBody(text));
        foreach (var note in section.Notes) panel.Children.Add(OpenCodeToolDetailContent.Caption(note));
        return panel;
    }

    /// <summary>Title over a caption (a subagent and how it ended, a file and how often it was written, a question and its answer).</summary>
    private static FrameworkElement SessionRows(IReadOnlyList<OpenCodeSessionRow> rows, int shown)
    {
        var panel = new StackPanel { Spacing = 6 };
        foreach (var row in rows.Take(shown))
        {
            var text = new StackPanel { Spacing = 0 };
            var title = OpenCodeInteractionUi.StyledText(row.Title, OpenCodeInteractionUi.BodyStyleKey, true);
            title.TextWrapping = TextWrapping.Wrap;
            if (row.Failed) OpenCodeToolTheme.Apply(title, OpenCodeToolTheme.Text(OpenCodeToolTheme.Critical, OpenCodeInteractionUi.BodyStyleKey));
            text.Children.Add(title);
            if (row.Caption is { } caption) text.Children.Add(OpenCodeToolDetailContent.Caption(caption));
            AutomationProperties.SetName(text, row.Title + (row.Caption is null ? "" : "，" + row.Caption));
            panel.Children.Add(text);
        }

        return panel;
    }

    /// <summary>Numbered messages, oldest first. The hover preview keeps the latest two.</summary>
    private static FrameworkElement SessionEntries(IReadOnlyList<OpenCodeSessionEntry> entries, bool compact, string id)
    {
        var panel = new StackPanel { Spacing = compact ? 14 : 20 };
        AutomationProperties.SetAutomationId(panel, id + "s");
        var hidden = compact ? Math.Max(0, entries.Count - OpenCodeSessionToolData.CompactTurns) : 0;
        if (hidden > 0)
        {
            var earlier = OpenCodeToolDetailContent.Caption("前面还有 " + hidden.ToString(CultureInfo.InvariantCulture) + " 条 · 点击查看全部");
            AutomationProperties.SetAutomationId(earlier, "OpenCodeToolDetailMore");
            panel.Children.Add(earlier);
        }

        foreach (var entry in entries.Skip(hidden)) panel.Children.Add(SessionEntry(entry, compact, id));
        return panel;
    }

    /// <summary>"第 19 条 · 助手 · 11-16 04:45 · model" over the message: text, tool runs, named parts (folded), facts and errors.</summary>
    private static FrameworkElement SessionEntry(OpenCodeSessionEntry entry, bool compact, string id)
    {
        var body = new StackPanel { Spacing = 8 };
        var label = OpenCodeSessionToolData.EntryLabel(entry);
        AutomationProperties.SetAutomationId(body, id + "." + entry.Number.ToString(CultureInfo.InvariantCulture));
        AutomationProperties.SetName(body, label);
        var who = OpenCodeInteractionUi.StyledText(label, OpenCodeInteractionUi.CaptionStyleKey);
        OpenCodeToolTheme.Apply(who, OpenCodeInteractionUi.TryStyle(OpenCodeInteractionUi.CaptionSubtleStyleKey));
        body.Children.Add(who);

        var tools = new List<OpenCodeSessionToolCall>();
        void FlushTools()
        {
            if (tools.Count == 0) return;
            body.Children.Add(ToolRun(tools.ToArray(), compact));
            tools.Clear();
        }

        foreach (var segment in entry.Segments)
        {
            if (segment.Tool is { } tool) { tools.Add(tool); continue; }
            FlushTools();
            if (segment.Error is { } error)
                body.Children.Add(StateLine(StatusGlyph("\uE783", OpenCodeToolTheme.Critical), error, OpenCodeToolTheme.Critical));
            else if (segment.Note is { } note) body.Children.Add(OpenCodeToolDetailContent.Caption(note));
            else if (segment.Text is { } text)
            {
                var size = text.Length.ToString(CultureInfo.InvariantCulture) + " 字";
                // Reasoning and other named parts, and a compaction's summary, are supporting material: folded.
                var folded = segment.Label ?? (entry.Type == "compaction" ? "压缩摘要" : null);
                if (folded is null) body.Children.Add(MarkdownBody(compact ? OpenCodeToolDetailBuiltinData.Excerpt(text, 3).Excerpt : text));
                else if (compact) body.Children.Add(OpenCodeToolDetailContent.Caption(folded + " · " + size));
                else body.Children.Add(Disclosure(folded + " · " + size, segment.Label is null or "思考" ? MarkdownBody(text) : OpenCodeToolDetailContent.CodeBlock(text), false));
            }
        }

        FlushTools();
        if (entry.Type != "user") return body;
        var bubble = new Border { Child = body, Padding = new Thickness(12, 8, 12, 10), CornerRadius = new CornerRadius(8) };
        OpenCodeToolTheme.Apply(bubble, OpenCodeInteractionUi.TryStyle("OpenCodeSubtleSurfaceStyle"));
        return bubble;
    }

    /// <summary>"第 20 条 · 助手 · 正文" over the one-line snippet around the match, with the matched text in semibold.</summary>
    private static FrameworkElement SessionHit(OpenCodeSessionHit hit, string? query, int index)
    {
        var panel = new StackPanel { Spacing = 2 };
        var where = "第 " + hit.Number.ToString(CultureInfo.InvariantCulture) + " 条 · " + OpenCodeSessionToolData.TypeLabel(hit.Type) + " · " + OpenCodeSessionToolData.HitLabel(hit);
        panel.Children.Add(OpenCodeToolDetailContent.Caption(where));
        var snippet = OpenCodeInteractionUi.StyledText(string.Empty, OpenCodeInteractionUi.BodyStyleKey, true);
        snippet.TextWrapping = TextWrapping.Wrap;
        // The snippet is a window cut out of a longer text: the ellipses say so.
        snippet.Inlines.Add(new Run { Text = "…" });
        foreach (var (text, match) in OpenCodeSessionToolData.HitRuns(hit.Snippet, query))
        {
            var run = new Run { Text = text };
            if (match) run.FontWeight = FontWeights.SemiBold;
            snippet.Inlines.Add(run);
        }

        snippet.Inlines.Add(new Run { Text = "…" });
        panel.Children.Add(snippet);
        AutomationProperties.SetAutomationId(panel, "OpenCodeToolDetailSessionHit." + index.ToString(CultureInfo.InvariantCulture));
        AutomationProperties.SetName(panel, where + "，" + hit.Snippet);
        return panel;
    }

    // ------------------------------------------------------------------ session_diff / session_read mode=diff

    /// <summary>
    /// What a diff call answered when it returned no patches: not recorded, unavailable, none for this file, plus the
    /// files the plugin found written another way. Real patches return null and keep the generic view.
    /// </summary>
    private static FrameworkElement? SessionChanges(OpenCodeToolRowModel model, bool compact)
    {
        if (OpenCodeSessionToolData.Changes(model) is not { } changes || changes.State == OpenCodeSessionChangeState.Recorded) return null;
        var input = OpenCodeToolDetailBuiltinData.Input(model);
        var panel = new StackPanel { Spacing = 12 };
        var title = OpenCodeSessionToolData.IsSessionRead(model.ToolName) && OpenCodeSessionToolData.RowTarget(model) is { Length: > 0 } named ? named : "会话";
        panel.Children.Add(Header(OpenCodeExecuteInnerCatalog.SessionGlyph, title, "文件改动",
            Join(new[] { OpenCodeToolDetailBuiltinData.StringValue(input, "sessionID"), OpenCodeToolDetailBuiltinData.StringValue(input, "file") })));
        (string Title, string? Caption) answer = changes.State switch
        {
            OpenCodeSessionChangeState.None => ("这个会话没有文件改动", null),
            OpenCodeSessionChangeState.NotRecorded => ("这个会话没有记录文件改动", changes.Written.Count > 0
                ? "下面是从工具调用里查到的写入记录，看不到具体改了什么" : "服务端没有保存它的改动快照，这不代表没有改过文件"),
            OpenCodeSessionChangeState.NoneForFile => ("这个文件没有记录改动", changes.File),
            OpenCodeSessionChangeState.NotFound => ("未找到这个会话", null),
            _ => ("暂时无法读取文件改动", changes.Reason),
        };
        panel.Children.Add(Notice("\uE946", answer.Title, answer.Caption));
        if (changes.Notes.Count > 0) panel.Children.Add(SessionNotes(changes.Notes));
        if (changes.Written.Count == 0) return panel;
        var shown = compact ? Math.Min(changes.Written.Count, CompactRows) : changes.Written.Count;
        var files = new StackPanel { Spacing = 8 };
        AutomationProperties.SetAutomationId(files, "OpenCodeToolDetailSessionWritten");
        files.Children.Add(SectionTitle("写入或修改过的文件", changes.Written.Count.ToString(CultureInfo.InvariantCulture) + " 个"));
        files.Children.Add(SessionRows(changes.Written, shown));
        panel.Children.Add(files);
        AddMore(panel, changes.Written.Count - shown, "个文件");
        return panel;
    }

    // ------------------------------------------------------------------ session_list

    private static FrameworkElement? SessionList(OpenCodeToolRowModel model, bool compact)
    {
        if (OpenCodeSessionToolData.List(model) is not { } list) return null;
        var panel = new StackPanel { Spacing = 12 };
        var shared = list.SharedDirectory;
        var count = list.Sessions.Count > 0 ? list.Sessions.Count.ToString(CultureInfo.InvariantCulture) + " 个会话" + (list.HasMore ? " · 还有更多" : "") : null;
        // parentID lists one session's subagent sessions: the header says whose (by id; the list does not carry the parent's title).
        var heading = list.Search is { } search ? "搜索“" + search + "”" : list.ParentSession is not null ? "子会话" : list.RootsOnly ? "主会话" : "会话列表";
        panel.Children.Add(Header(list.ParentSession is null ? OpenCodeExecuteInnerCatalog.SessionGlyph : OpenCodeStepRunPresentation.SubagentGlyph, heading,
            Join(new[] { count, list.Search is not null && list.RootsOnly ? "仅主会话" : null }), Join(new[] { list.ParentSession is { } parent ? "父会话 " + parent : null, shared })));
        if (list.Notice is { } notice) { panel.Children.Add(Notice("\uE946", notice, null)); return panel; }
        if (list.Note is { } remark) panel.Children.Add(SessionNotes(new[] { remark }));
        if (list.Sessions.Count == 0)
        {
            panel.Children.Add(OpenCodeToolDetailContent.Caption(list.Search is not null ? "没有标题匹配的会话" : list.ParentSession is not null ? "这个会话没有子会话" : "没有找到会话"));
            return panel;
        }

        var rows = new StackPanel { Spacing = 2 };
        AutomationProperties.SetAutomationId(rows, "OpenCodeToolDetailSessionList");
        var now = DateTimeOffset.Now;
        var shown = compact ? Math.Min(list.Sessions.Count, OpenCodeSessionToolData.CompactSessions) : list.Sessions.Count;
        for (var i = 0; i < shown; i++) rows.Children.Add(SessionRow(list.Sessions[i], shared is null, now, i));
        panel.Children.Add(rows);
        AddMore(panel, list.Sessions.Count - shown, "个会话");
        return panel;
    }

    /// <summary>
    /// Icon | title over a mono line (a subagent's agent, the id, and the folder when sessions span several) | relative
    /// update time, with “失败” / “已中断” under it when the session's last run did not end well.
    /// </summary>
    private static FrameworkElement SessionRow(OpenCodeSessionListItem session, bool showDirectory, DateTimeOffset now, int index)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var trouble = session.Trouble;
        var troubleBrush = session.Outcome == "failed" ? OpenCodeToolTheme.Critical : OpenCodeToolTheme.Caution;
        var icon = StatusGlyph(session.IsChild ? OpenCodeStepRunPresentation.SubagentGlyph : OpenCodeExecuteInnerCatalog.SessionGlyph,
            trouble is null ? OpenCodeToolTheme.TextSecondary : troubleBrush);
        icon.FontSize = 14;
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 3, 0, 0);
        grid.Children.Add(icon);

        var text = new StackPanel { Spacing = 0 };
        var title = OpenCodeInteractionUi.StyledText(session.Title, OpenCodeInteractionUi.BodyStyleKey, true);
        title.TextWrapping = TextWrapping.NoWrap;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        text.Children.Add(title);
        // The agent tells subagent sessions apart; a main session's agent adds nothing to the row.
        var detail = OpenCodeToolDetailContent.Mono((session.IsChild && session.Agent is { } agent ? agent + " · " : "") + session.Id
            + (showDirectory && session.Directory is { } directory ? " · " + directory : ""));
        OpenCodeToolTheme.Apply(detail, OpenCodeToolTheme.Text(OpenCodeToolTheme.TextTertiary, OpenCodeInteractionUi.CodeStyleKey));
        detail.FontSize = 12;
        detail.TextWrapping = TextWrapping.NoWrap;
        detail.TextTrimming = TextTrimming.CharacterEllipsis;
        text.Children.Add(detail);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var updated = OpenCodeSessionToolData.UpdatedTimestamp(session.Updated);
        if (updated is not null || trouble is not null)
        {
            var side = new StackPanel { Spacing = 0, HorizontalAlignment = HorizontalAlignment.Right };
            if (updated is { } stamp)
            {
                var time = OpenCodeToolDetailContent.Caption("");
                time.TextWrapping = TextWrapping.NoWrap;
                time.HorizontalAlignment = HorizontalAlignment.Right;
                new OpenCodeTimestampView(time).Bind(stamp, now);
                side.Children.Add(time);
            }

            if (trouble is not null)
            {
                var ended = OpenCodeInteractionUi.StyledText(trouble, OpenCodeInteractionUi.CaptionStyleKey);
                OpenCodeToolTheme.Apply(ended, OpenCodeToolTheme.Text(troubleBrush, OpenCodeInteractionUi.CaptionStyleKey));
                ended.HorizontalAlignment = HorizontalAlignment.Right;
                side.Children.Add(ended);
            }

            Grid.SetColumn(side, 2);
            grid.Children.Add(side);
        }

        var row = new Border { Child = grid, Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(6) };
        if (session.Directory is { } path) ToolTipService.SetToolTip(row, session.Title + "\n" + path);
        AutomationProperties.SetAutomationId(row, "OpenCodeToolDetailSessionList." + index.ToString(CultureInfo.InvariantCulture));
        AutomationProperties.SetName(row, session.Title + (session.IsChild ? "（子会话）" : "") + (trouble is null ? "" : "，" + trouble)
            + (updated is null ? "" : "，" + updated + "更新") + "，" + session.Id);
        return row;
    }

    // ------------------------------------------------------------------ shared

    /// <summary>Glyph + one line of text in the given brush (state lines: waiting, skipped, failed, tool runs).</summary>
    private static FrameworkElement StateLine(FrameworkElement icon, string text, string brushKey)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        icon.Margin = new Thickness(0, 2, 0, 0);
        if (icon is FontIcon glyph) OpenCodeToolTheme.Apply(glyph, OpenCodeToolTheme.Icon(brushKey));
        grid.Children.Add(icon);
        var caption = OpenCodeInteractionUi.StyledText(text, OpenCodeInteractionUi.CaptionStyleKey, true);
        caption.TextWrapping = TextWrapping.Wrap;
        OpenCodeToolTheme.Apply(caption, OpenCodeToolTheme.Text(brushKey, OpenCodeInteractionUi.CaptionStyleKey));
        Grid.SetColumn(caption, 1);
        grid.Children.Add(caption);
        return grid;
    }

    /// <summary>A quiet card for whole-view states (encrypted reasoning, session not found / unavailable).</summary>
    private static FrameworkElement Notice(string glyph, string title, string? caption)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = StatusGlyph(glyph, OpenCodeToolTheme.TextSecondary);
        icon.FontSize = 16;
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 2, 0, 0);
        grid.Children.Add(icon);
        var text = new StackPanel { Spacing = 2 };
        var heading = OpenCodeInteractionUi.StyledText(title, OpenCodeInteractionUi.BodyStyleKey, true);
        heading.TextWrapping = TextWrapping.Wrap;
        text.Children.Add(heading);
        if (caption is not null) text.Children.Add(OpenCodeToolDetailContent.Caption(caption));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var card = new Border { Child = grid, Padding = new Thickness(12, 10, 12, 10), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
        OpenCodeToolTheme.Apply(card, OpenCodeInteractionUi.TryStyle("OpenCodeSubtleCardChromeStyle"));
        AutomationProperties.SetAutomationId(card, "OpenCodeToolDetailNotice");
        AutomationProperties.SetName(card, title + (caption is null ? "" : "。" + caption));
        return card;
    }

    private static string? Join(IEnumerable<string?> parts)
        => string.Join(" · ", parts.Where(part => !string.IsNullOrWhiteSpace(part))) is { Length: > 0 } joined ? joined : null;
}
