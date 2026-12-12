using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

internal static partial class Program
{
    private const string CatalogPrefix = "The Code Mode tool catalog has changed.";
    private const string CatalogAdded = "New tools are available:\n- browser (2 tools)\n  - tools.browser.open(input)\n  - tools.browser.close(input)";
    private const string CatalogRemoved = "The following tool namespaces are no longer available and must not be used: `browser`.";
    private const string CatalogReplaced = "This catalog supersedes the previous Code Mode tool catalog.\n\n# Code Mode\n\n## Available tools";

    private static OpenCodeMessage CatalogMessage(string id, string delta, double time, string? source = null) => new()
    {
        Id = id, Type = "system", Text = CatalogPrefix + "\n\n" + delta, Time = new() { Created = time },
        Metadata = source is null ? null : JsonSerializer.SerializeToElement(new { source }),
    };

    private static OpenCodeMessage FileInstruction() => new()
    {
        Id = "msg_catalog_file", Type = "system", Text = "Project instructions.",
        Metadata = JsonSerializer.SerializeToElement(new { notice = "instructions", instructionSources = new[] { "/repo/AGENTS.md" } }),
    };

    private static void CodeModeCatalogNotices()
    {
        var before = _assertions;
        var grouped = OpenCodeCodeModeCatalogNotice.Parse(CatalogPrefix + "\n\n" + CatalogAdded + "\n\n" + CatalogRemoved);
        Check(grouped.Summary == "新增 browser · 移除 browser" && grouped.Changes.SequenceEqual(new[]
        {
            (OpenCodeCatalogChange.AddedNamespace, "browser"), (OpenCodeCatalogChange.AddedTool, "tools.browser.open"),
            (OpenCodeCatalogChange.AddedTool, "tools.browser.close"), (OpenCodeCatalogChange.RemovedNamespace, "browser"),
        }), "catalog.added-namespace-and-nested-tools-and-removed-namespace");

        const string toolDelta = "New tools are available in addition to those previously listed:\r\n  - tools[\"with-dash\"].open(a)\r\n\r\n"
            + "Changed tool listings supersede the previously listed ones:\r\n  - tools.browser.open(updated)\r\n\r\n"
            + "The following tools are no longer available and must not be called: tools.browser.old, tools.browser[\"old-tool\"].";
        var tools = OpenCodeCodeModeCatalogNotice.Parse(CatalogPrefix + "\r\n\r\n" + toolDelta);
        Check(tools.Changes.SequenceEqual(new[]
        {
            (OpenCodeCatalogChange.AddedTool, "tools[\"with-dash\"].open"), (OpenCodeCatalogChange.ChangedTool, "tools.browser.open"),
            (OpenCodeCatalogChange.RemovedTool, "tools.browser.old"), (OpenCodeCatalogChange.RemovedTool, "tools.browser[\"old-tool\"]"),
        }) && tools.Body.EndsWith(toolDelta, StringComparison.Ordinal), "catalog.tool-delta-paths-and-verbatim-crlf");

        var partial = OpenCodeCodeModeCatalogNotice.Parse(CatalogPrefix + "\n\n"
            + "New tool namespaces are available: `browser` (7 tools), `automation` (5 tools).\n\n"
            + "The following namespace inventories changed; search them again before relying on previous results: `nixos` now has 2 tools.");
        Check(partial.Changes.SequenceEqual(new[]
        {
            (OpenCodeCatalogChange.AddedNamespace, "browser"), (OpenCodeCatalogChange.AddedNamespace, "automation"),
            (OpenCodeCatalogChange.ChangedNamespace, "nixos"),
        }), "catalog.partial-catalog-namespace-deltas");

        var skills = OpenCodeCodeModeCatalogNotice.Parse(CatalogPrefix + "\n\n"
            + "New skills are available in addition to those previously listed:\n  <skill>\n    <id>browser</id>\n"
            + "    <name>Browser</name>\n    <description>Browser controls.</description>\n  </skill>\n"
            + "The following skill IDs are no longer available and must not be used: older, old-skill.");
        Check(skills.Changes.SequenceEqual(new[]
        {
            (OpenCodeCatalogChange.AddedSkill, "browser"), (OpenCodeCatalogChange.RemovedSkill, "older"),
            (OpenCodeCatalogChange.RemovedSkill, "old-skill"),
        }), "catalog.skill-deltas");
        var replacement = OpenCodeCodeModeCatalogNotice.Parse(CatalogPrefix + " " + CatalogReplaced);
        Check(replacement.Replaced && replacement.Summary == "已替换为最新目录" && replacement.Changes.IsEmpty,
            "catalog.replacement-is-not-a-list-of-additions");
        var future = OpenCodeCodeModeCatalogNotice.Parse(CatalogPrefix + "\nUnknown format with tools.browser.open.");
        Check(future.Summary == "工具目录已更新" && future.Changes.IsEmpty && future.Body.Contains("Unknown format", StringComparison.Ordinal),
            "catalog.unknown-shape-retains-raw-body-with-clean-fallback");

        foreach (var source in new[] { null, "core/codemode", "codemode", "code-mode" })
        {
            var raw = CatalogMessage("msg_catalog_wire", CatalogAdded, 1000, source);
            var safe = OpenCodeInstructionNoticeProjection.SanitizeForClient(raw);
            var reducer = new OpenCodeEventReducer("ses_catalog");
            var accepted = reducer.MergeSnapshot(new[] { safe }, reducer.Version).Single();
            Check(accepted.Text is null && accepted.InstructionBody == raw.Text && accepted.Time?.Created == 1000
                && !JsonSerializer.Serialize(accepted, OpenCodeJson.Options).Contains(CatalogPrefix, StringComparison.Ordinal)
                && OpenCodeInstructionNoticeProjection.TryGetInstructionsNotice(accepted, out var notice)
                && (source is null ? notice.SourceKeys.IsEmpty : notice.SourceKeys.SequenceEqual(new[] { source })),
                "catalog.preserves-bounded-detail-and-optional-source-through-the-safe-reducer-projection");
            Check(!OpenCodeInstructionNoticeProjection.TryGetInstructionsNotice(raw with { Type = "user" }, out _)
                && !OpenCodeInstructionNoticeProjection.TryGetInstructionsNotice(raw with { Text = "Quote:\n" + raw.Text }, out _),
                "catalog.source-is-not-sufficient-and-user-quotation-stays-user-text");
        }

        CatalogsWithinProcessing();
        CatalogsOutsideProcessing();
        CatalogsAcrossWindow();
        Console.WriteLine($"PASS Code Mode catalog notices: {_assertions - before} assertions (wire parser and real conversation projection; inert UI).");
    }

    private static void CatalogsWithinProcessing()
    {
        var user = new OpenCodeMessage { Id = "msg_catalog_user", Type = "user", Text = "go" };
        var first = Assistant("msg_catalog_read", 2500, new OpenCodeContentPart
        {
            Id = "part_catalog_thought", Type = "reasoning", Text = "Review the change.", Time = new() { Created = 1000, Completed = 1400 },
        }, Tool("part_catalog_read", "read", "completed", 1500, 2000));
        var last = Assistant("msg_catalog_edit", 5000, Tool("part_catalog_edit", "edit", "error", 4000, 5000));
        var idle = new OpenCodeMessage { Id = "msg_catalog_idle", Type = "idle", Outcome = "failed", Time = new() { Created = 5500 } };
        var catalog = CatalogMessage("msg_catalog_tools", CatalogAdded, 3000);
        var secondCatalog = CatalogMessage("msg_catalog_tools_second", CatalogRemoved, 3100);
        var file = FileInstruction();
        var machine = MachineMessage("msg_catalog_goal", MachineGoalText, goal: true);

        ConversationViewTestProbe.Reset();
        var view = new OpenCodeConversationView();
        view.ApplyMessages(new[] { user, first, last, idle });
        var leader = HeaderGroups().Single();
        var baseline = leader.Summary!;
        var baselineStep = leader.CurrentStep;
        Check(baseline.SuccessCount == 1 && baseline.ErrorCount == 1 && baseline.HeaderText.StartsWith("已处理", StringComparison.Ordinal),
            "catalog.baseline-processed-header-has-real-step-tallies");
        var history = new[] { user, first, catalog, secondCatalog, file, machine, last, idle };
        view.ApplyMessages(history);
        Check(HeaderGroups().SequenceEqual(new[] { leader }) && leader.Summary == baseline && !leader.IsExpanded,
            "catalog.mid-turn-notices-do-not-split-or-change-completed-header");
        Check(VisibleChips(view).Length == 0, "catalog.folded-notices-are-hidden-when-the-real-group-is-collapsed");
        leader.ToggleForTest();
        var chips = VisibleChips(view);
        var instructions = Constructed<OpenCodeInstructionNoticeView>().Single();
        var reasoning = Constructed<OpenCodeReasoningRowView>().Single();
        FrameworkElement ToolElement(string id) => ((OpenCodeToolPartView)ConversationViewTestProbe.Records.First(record =>
            record.Subject is OpenCodeToolPartView && record.Input is OpenCodeContentPart part && part.Id == id).Subject).Element;
        var ordered = new FrameworkElement[]
        {
            reasoning.Element, ToolElement("part_catalog_read"), chips[0].Element, chips[1].Element,
            instructions.Element, chips[2].Element, ToolElement("part_catalog_edit"),
        };
        Check(chips.Select(chip => chip.Label).SequenceEqual(new[] { OpenCodeCodeModeCatalogNotice.Title, OpenCodeCodeModeCatalogNotice.Title, "目标续跑" })
            && chips.All(chip => chip.BoundTimestamp is null) && instructions.Folded,
            "catalog.in-chain-consecutive-updates-stay-individual-and-informational");
        Check(ordered.All(element => element.Parent is Panel panel
                && Constructed<OpenCodeToolGroupView>().Any(group => ReferenceEquals(group.ItemsHost, panel)))
            && VisibleOrder(view, ordered).SequenceEqual(ordered),
            "catalog.expanded-group-order-is-reasoning-read-catalog-catalog-file-machine-edit");
        Check(leader.Summary == baseline, "catalog.expansion-does-not-change-the-processed-tallies-or-duration");
        Check(leader.CurrentStep == baselineStep,
            $"catalog.notice-leaves-are-not-current-step: expected {baselineStep}, got {leader.CurrentStep}");
        Check(EntryKeys(view).SequenceEqual(history.Select(message => message.Id)), "catalog.folding-preserves-all-message-keys");
        view.ClearMessages();

        ConversationViewTestProbe.Reset();
        view = new OpenCodeConversationView();
        var final = Assistant("msg_catalog_final", 2100, Text("part_final", "Final prose."));
        view.ApplyMessages(new[] { user, first, final, catalog, secondCatalog });
        Check(VisibleChips(view).Single().Label == "Code Mode 工具目录已更新（已合并 2 次）"
            && HeaderGroups().Length == 1, "catalog.assistant-final-prose-closes-the-chain");
        view.ClearMessages();
    }

    private static void CatalogsOutsideProcessing()
    {
        ConversationViewTestProbe.Reset();
        var view = new OpenCodeConversationView();
        var now = DateTimeOffset.UtcNow;
        var first = CatalogMessage("msg_catalog_one", CatalogAdded, now.AddHours(-13).ToUnixTimeMilliseconds());
        var middle = CatalogMessage("msg_catalog_two", CatalogRemoved, now.AddHours(-2).ToUnixTimeMilliseconds());
        var latest = CatalogMessage("msg_catalog_three", CatalogReplaced, now.AddMinutes(-2.5).ToUnixTimeMilliseconds());
        var idle = new OpenCodeMessage { Id = "msg_catalog_split_idle", Type = "idle", Outcome = "succeeded" };
        var history = new[] { idle, first, middle, latest };
        view.ApplyMessages(history);
        var row = VisibleChips(view).Single();
        var expectedLatest = DateTimeOffset.FromUnixTimeMilliseconds((long)latest.Time!.Created);
        var timestampText = row.TimestampText!;
        Check(row.Label == "Code Mode 工具目录已更新（已合并 3 次）" && row.Glyph == "\uE946"
            && row.Content.Status is null && row.Content.Summary == "已替换为最新目录"
            && row.BoundTimestamp == expectedLatest && timestampText.Text == "2 分钟前",
            "catalog.idle-run-is-one-quiet-row-with-latest-relative-time");
        Check(timestampText.TapForTest() && timestampText.Text == OpenCodeTimestampFormatter.FormatDisplay(expectedLatest, now, exact: true)
            && timestampText.TapForTest() && timestampText.Text == "2 分钟前", "catalog.timestamp-tap-toggles-exact-and-relative");
        var properties = row.Content.Properties;
        Check(properties.Where(p => p.Kind == OpenCodeToolPropertyKind.Group).Select(p => p.Key)
                .SequenceEqual(new[] { "更新 1", "更新 2", "更新 3" })
            && properties.Where(p => p.Key == "原文").Select(p => p.Value).SequenceEqual(history.Skip(1).Select(m => m.Text))
            && properties.Where(p => p.Key == "摘要").Select(p => p.Value)
                .SequenceEqual(new[] { "新增 browser", "移除 browser", "已替换为最新目录" })
            && properties.Where(p => p.Key == "时间").Select(p => p.Value).SequenceEqual(history.Skip(1).Select(m =>
                DateTimeOffset.FromUnixTimeMilliseconds((long)m.Time!.Created).ToLocalTime()
                    .ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture))),
            "catalog.detail-retains-all-chronological-timestamps-parsed-summaries-and-verbatim-updates");
        Check(properties.Any(p => p.Key == "新增命名空间" && p.Value == "browser")
            && properties.Any(p => p.Key == "新增工具" && p.Value == "tools.browser.open、tools.browser.close")
            && properties.Any(p => p.Key == "移除命名空间" && p.Value == "browser"), "catalog.detail-uses-structured-catalog-facts");
        Check(!Constructed<OpenCodeToolGroupView>().Any() && EntryKeys(view).SequenceEqual(history.Select(m => m.Id))
            && ConversationPerformanceTests.Window(view).Height(middle.Id!) == 0
            && ConversationPerformanceTests.Window(view).Height(latest.Id!) == 0, "catalog.idle-run-only-hides-follower-presentation");

        var latestChanged = OpenCodeInstructionNoticeProjection.SanitizeForClient(latest with { Text = CatalogPrefix + "\nupdated body" });
        view.ApplyMessages(new[] { idle, first, middle, latestChanged });
        Check(VisibleChips(view).Single() == row && row.Content.Summary == "工具目录已更新"
            && row.Content.Properties.Last().Value == latestChanged.InstructionBody, "catalog.retained-row-updates-from-body-only-revision");
        var file = FileInstruction();
        var machine = MachineMessage("msg_catalog_separator_machine", MachineGoalText, goal: true);
        var user = new OpenCodeMessage { Id = "msg_catalog_separator_user", Type = "user", Text = "separator" };
        var assistant = Assistant("msg_catalog_separator_assistant", 5000, Text("part_catalog_separator", "separator"));
        foreach (var separator in new[] { user, idle, file, machine, assistant })
        {
            view.ApplyMessages(new[] { first, separator, middle, latest });
            var catalogRows = VisibleChips(view).Where(chip => chip.Label.StartsWith("Code Mode", StringComparison.Ordinal)).ToArray();
            Check(catalogRows.Select(chip => chip.Label).SequenceEqual(new[]
            {
                OpenCodeCodeModeCatalogNotice.Title, "Code Mode 工具目录已更新（已合并 2 次）",
            }), "catalog.intervening-user-idle-instruction-machine-or-assistant-breaks-run");
            Check(catalogRows[0].BoundTimestamp is { } old && catalogRows[0].TimestampText!.Text ==
                OpenCodeTimestampFormatter.FormatDisplay(old, now, exact: false), "catalog.single-old-idle-row-shows-absolute-date-time");
        }
        view.ApplyMessages(new[] { file with { Id = first.Id }, latest });
        var instruction = Constructed<OpenCodeInstructionNoticeView>().Last();
        Check(row.DisposeCount == 1 && VisibleChips(view).Single().Label == OpenCodeCodeModeCatalogNotice.Title
            && !instruction.Folded && ConversationViewTestProbe.IsAttachedTo(instruction.Element, view)
            && EntryKeys(view).SequenceEqual(new[] { first.Id, latest.Id }),
            "catalog.same-id-transition-replaces-catalog-controller-with-the-original-standalone-file-chip");
        view.ClearMessages();
    }

    private static void CatalogsAcrossWindow()
    {
        ConversationViewTestProbe.Reset();
        var view = new OpenCodeConversationView { TestTop = 0 };
        var viewport = new ScrollView { Content = view, ViewportHeight = 480 };
        viewport.LayoutForTest = () =>
        {
            foreach (var element in view.Children.OfType<FrameworkElement>())
                if (element.Height <= 0) element.ActualHeight = 80;
            viewport.ScrollableHeight = Math.Max(0, view.Children.OfType<FrameworkElement>()
                .Where(element => element.Visibility == Visibility.Visible)
                .Sum(element => element.Height > 0 ? element.Height : element.ActualHeight) - viewport.ViewportHeight);
            view.RaiseLayoutUpdatedForTest();
        };
        var first = CatalogMessage("msg_catalog_page_one", CatalogAdded, 1000);
        var middle = CatalogMessage("msg_catalog_page_two", CatalogRemoved, 2000);
        var latest = CatalogMessage("msg_catalog_page_three", CatalogReplaced, 3000);
        var rest = Enumerable.Range(0, 120).Select(index => new OpenCodeMessage
        {
            Id = "msg_catalog_paged_" + index, Type = "user", Text = "History item " + index, Time = new() { Created = 4000 + index },
        }).ToArray();
        view.ApplyMessages(new[] { middle, latest }.Concat(rest).ToArray());
        viewport.LayoutForTest();
        view.IsLoaded = true;
        view.FollowToBottom(viewport, () => true);
        view.RefreshViewport(viewport);
        CompositionTarget.Frame();
        var paged = new[] { first, middle, latest }.Concat(rest).ToArray();
        view.ApplyMessages(paged);
        Check(EntryKeys(view).SequenceEqual(paged.Select(m => m.Id)) && ConversationPerformanceTests.Window(view).Height(middle.Id!) == 0
            && ConversationPerformanceTests.Window(view).Height(latest.Id!) == 0,
            "catalog.pagination-prepend-preserves-all-order-and-reprojects-offscreen-followers");
        viewport.ScrollForTest(0, intermediate: false);
        view.RefreshViewport(viewport);
        CompositionTarget.Frame();
        var leader = VisibleChips(view).Single();
        Check(leader.Label == "Code Mode 工具目录已更新（已合并 3 次）"
            && leader.Content.Properties.Where(p => p.Key == "原文").Select(p => p.Value).SequenceEqual(paged.Take(3).Select(m => m.Text)),
            "catalog.realizing-paged-leader-includes-all-offscreen-follower-bodies");
        view.IsLoaded = false;
        view.RaiseUnloadedForTest();
        view.ClearMessages();
    }

    private static string[] EntryKeys(OpenCodeConversationView view) =>
        MachineEntries(view).Select(entry => (string)entry.GetType().GetProperty("Key")!.GetValue(entry)!).ToArray();

    private static OpenCodeTimelineChipView[] VisibleChips(OpenCodeConversationView view)
    {
        var chips = Constructed<OpenCodeTimelineChipView>().ToDictionary(chip => chip.Element);
        return VisibleOrder(view, chips.Keys.ToArray()).Select(element => chips[element]).ToArray();
    }

    private static FrameworkElement[] VisibleOrder(FrameworkElement parent, FrameworkElement[] wanted)
    {
        if (parent.Visibility == Visibility.Collapsed) return Array.Empty<FrameworkElement>();
        if (wanted.Contains(parent)) return new[] { parent };
        return parent switch
        {
            Panel panel => panel.Children.OfType<FrameworkElement>().SelectMany(child => VisibleOrder(child, wanted)).ToArray(),
            Border { Child: FrameworkElement child } => VisibleOrder(child, wanted),
            ContentControl { Content: FrameworkElement child } => VisibleOrder(child, wanted),
            _ => Array.Empty<FrameworkElement>(),
        };
    }
}
