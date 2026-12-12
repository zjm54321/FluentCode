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
    private static OpenCodeMessage DateInstruction(double time) => new()
    {
        Id = "msg_notice_date", Type = OpenCodeMessageTypes.System, Text = "Today's date: 2026-12-12.\r\n",
        Time = new() { Created = time },
        Metadata = JsonSerializer.SerializeToElement(new { notice = "instructions", instructionSources = new[] { "core/date" } }),
    };

    private static OpenCodeMessage ModelNotice(string id, double time) => new()
    {
        Id = id, Type = OpenCodeMessageTypes.ModelSwitched, Time = new() { Created = time },
        Model = new() { Id = "selected-model", ProviderId = "test", Variant = "high" },
        Previous = JsonSerializer.SerializeToElement(new { id = "previous-model" }),
    };

    private static void InformationalNotices()
    {
        var before = _assertions;
        LeadingAndTrailingNotices();
        NoticeBoundariesAndStreaming();
        MixedStandaloneNotices();
        LeadingNoticesAcrossWindow();
        Console.WriteLine($"PASS informational notices: {_assertions - before} assertions (real conversation projection; inert UI).");
    }

    private static void LeadingAndTrailingNotices()
    {
        var user = new OpenCodeMessage { Id = "msg_notice_user", Type = OpenCodeMessageTypes.User, Text = "go" };
        var thought = new OpenCodeContentPart
        {
            Id = "part_notice_thought", Type = "reasoning", Text = "Inspect.", Time = new() { Created = 5000, Completed = 6000 },
        };
        var first = Assistant("msg_notice_read", 7000, thought, Tool("part_notice_read", "read", "completed", 6000, 7000));
        var last = Assistant("msg_notice_edit", 10000, Tool("part_notice_edit", "edit", "error", 9000, 10000));
        var idle = new OpenCodeMessage { Id = "msg_notice_idle", Type = OpenCodeMessageTypes.Idle, Outcome = "failed" };
        var date = DateInstruction(1000);
        var catalog = CatalogMessage("msg_notice_catalog", CatalogAdded, 1100);
        var file = FileInstruction();
        var plan = MachineMessage("msg_notice_plan", MachinePlanLeave);
        var goal = MachineMessage("msg_notice_goal", MachineGoalText, goal: true);
        var skill = new OpenCodeMessage { Id = "msg_notice_skill", Type = OpenCodeMessageTypes.Skill, Name = "review", Text = "Skill body." };
        var model = ModelNotice("msg_notice_model", 1300);
        var agent = new OpenCodeMessage { Id = "msg_notice_agent", Type = OpenCodeMessageTypes.AgentSwitched, Agent = "fixer" };
        var compaction = new OpenCodeMessage { Id = "msg_notice_compaction", Type = OpenCodeMessageTypes.Compaction,
            Status = OpenCodeCompactionStatuses.Completed, Summary = "## Summary\nThe whole text." };
        var mid = skill with { Id = "msg_notice_mid", Name = "mid" };
        var tail = catalog with { Id = "msg_notice_tail", Time = new() { Created = 10500 } };

        ConversationViewTestProbe.Reset();
        var view = new OpenCodeConversationView();
        view.ApplyMessages(new[] { user, first, last, idle });
        var leader = HeaderGroups().Single();
        var baseline = leader.Summary!;
        var currentStep = leader.CurrentStep;
        leader.ToggleForTest();
        var history = new[] { user, date, catalog, file, plan, goal, skill, model, agent, compaction, first, mid, last, tail, idle };
        view.ApplyMessages(history);
        Check(HeaderGroups().SequenceEqual(new[] { leader }) && leader.IsExpanded && leader.Summary == baseline
            && leader.CurrentStep == currentStep && baseline is { SuccessCount: 1, ErrorCount: 1 },
            "notice.prefix-keeps-the-real-header-duration-counts-and-user-expansion");
        var instructions = Constructed<OpenCodeInstructionNoticeView>().ToArray();
        var switches = Constructed<OpenCodeTurnChipView>().ToArray();
        var chips = VisibleChips(view);
        var reasoning = Constructed<OpenCodeReasoningRowView>().Single().Element;
        FrameworkElement ToolElement(string id) => ((OpenCodeToolPartView)ConversationViewTestProbe.Records.First(record =>
            record.Subject is OpenCodeToolPartView && record.Input is OpenCodeContentPart part && part.Id == id).Subject).Element;
        Check(chips.Select(row => row.Label).SequenceEqual(new[] { OpenCodeCodeModeCatalogNotice.Title, "计划模式提醒", "目标续跑",
                "加载技能", "已压缩上下文", "加载技能", OpenCodeCodeModeCatalogNotice.Title }),
            "notice.all-chip-kinds-render-individually-in-the-chain");
        var prefixAndFirst = new[] { instructions[0].Element, chips[0].Element, instructions[1].Element, chips[1].Element,
            chips[2].Element, chips[3].Element, switches[0].Element, switches[1].Element, chips[4].Element, reasoning, ToolElement("part_notice_read") };
        var expected = prefixAndFirst.Concat(new[] { chips[5].Element, ToolElement("part_notice_edit"), chips[6].Element }).ToArray();
        Check(leader.ItemsHost.Children.SequenceEqual(prefixAndFirst) && VisibleOrder(view, expected).SequenceEqual(expected)
            && instructions.All(row => row.Folded) && switches.All(row => row.Folded)
            && switches.Select(row => row.AutomationId).SequenceEqual(new[] { "OpenCodeModelSwitch", "OpenCodeAgentSwitch" }),
            "notice.exact-leading-processing-mid-turn-and-tail-order");
        Check(history.Skip(1).Take(9).All(message => ConversationPerformanceTests.Window(view).Height(message.Id!) == 0)
            && EntryKeys(view).SequenceEqual(history.Select(message => message.Id)),
            "notice.leading-sources-keep-keys-without-separate-height");
        leader.ToggleForTest();
        Check(!leader.IsExpanded && leader.Summary == baseline && !VisibleChips(view).Any(),
            "notice.no-separate-rows-leak-after-collapse");
        view.ClearMessages();
    }

    private static void NoticeBoundariesAndStreaming()
    {
        var user = new OpenCodeMessage { Id = "msg_boundary_user", Type = OpenCodeMessageTypes.User, Text = "go" };
        var idle = new OpenCodeMessage { Id = "msg_boundary_idle", Type = OpenCodeMessageTypes.Idle, Outcome = "succeeded" };
        var date = DateInstruction(1000);
        var file = FileInstruction();
        var thought = new OpenCodeContentPart { Id = "part_notice_stream", Type = "reasoning", Text = "" };
        var assistant = Assistant("msg_notice_stream", 3000, thought);

        ConversationViewTestProbe.Reset();
        var view = new OpenCodeConversationView();
        view.ApplyMessages(new[] { user, date });
        var dateView = Constructed<OpenCodeInstructionNoticeView>().Single();
        Check(!dateView.Folded && ConversationViewTestProbe.IsAttachedTo(dateView.Element, view), "notice.date-standalone-before-append");
        var running = assistant with { Time = new() { Created = 5 }, Content = new() { thought with { Text = "Now thinking." } } };
        view.ApplyMessages(new[] { user, date, running });
        var leader = HeaderGroups().Single();
        Check(leader.IsExpanded && ReferenceEquals(leader.ItemsHost.Children[0], dateView.Element) && dateView.Folded,
            "notice.live-append-folds-the-existing-date-row-without-rebuilding-it");

        view.ApplyMessages(new[] { user, date, assistant });
        Check(!dateView.Folded && VisibleOrder(view, new[] { dateView.Element }).Length == 1,
            "notice.blank-stream-can-leave-date-standalone");
        var owner = new object();
        view.BindIncrementalSnapshot(owner, 1);
        Check(view.TryApplyMessageChanges(new[] { running }, owner, 1, 2)
            && ReferenceEquals(HeaderGroups().Last().ItemsHost.Children[0], dateView.Element),
            "notice.incremental-reasoning-materialization-refolds-the-leading-date");
        view.ClearMessages();

        var tool = Tool("part_notice_after_prose", "read", "completed", 2000, 3000);
        var proseThenTool = Assistant("msg_notice_prose_first", 3000, Text("part_notice_prose", "Words first."), tool);
        var onlyTool = Assistant("msg_notice_only_tool", 3000, tool);
        var plain = new OpenCodeMessage { Id = "msg_notice_plain_synthetic", Type = OpenCodeMessageTypes.Synthetic, Text = "Unrecognized prose." };
        var prose = Assistant("msg_notice_plain_assistant", 2000, Text("part_only_prose", "Words."));
        foreach (var boundary in new[] { user with { Id = "msg_boundary_new_user" }, idle, prose, plain })
        {
            ConversationViewTestProbe.Reset();
            view = new OpenCodeConversationView();
            view.ApplyMessages(new[] { user, date, boundary, file, onlyTool });
            var views = Constructed<OpenCodeInstructionNoticeView>().ToArray();
            HeaderGroups().Single().ToggleForTest();
            Check(!views[0].Folded && views[1].Folded, "notice.leading-fold-does-not-cross-" + boundary.Type);
            view.ClearMessages();
        }
        ConversationViewTestProbe.Reset();
        view = new OpenCodeConversationView();
        view.ApplyMessages(new[] { user, date, file, proseThenTool });
        Check(VisibleChips(view).Single().Content is { Name: "指令已更新（已合并 2 项）", Summary: "date、AGENTS.md" },
            "notice.prose-first-assistant-does-not-absorb-leading-instructions");
        view.ClearMessages();
    }

    private static void MixedStandaloneNotices()
    {
        ConversationViewTestProbe.Reset();
        var view = new OpenCodeConversationView();
        var now = DateTimeOffset.UtcNow;
        var created = now.AddHours(-13).ToUnixTimeMilliseconds();
        var date = DateInstruction(created);
        var catalog = CatalogMessage("msg_notice_idle_catalog", CatalogAdded, created + 1000);
        var plan = MachineMessage("msg_notice_idle_plan", MachinePlanLeave) with { Time = new() { Created = created + 2000 } };
        var model = ModelNotice("msg_notice_idle_model", created + 3000);
        var history = new[] { date, catalog, plan, model };
        view.ApplyMessages(history.Take(1).ToArray());
        var single = Constructed<OpenCodeInstructionNoticeView>().Single();
        Check(ConversationViewTestProbe.IsAttachedTo(single.Element, view), "notice.single-file-keeps-own-presentation");
        view.ApplyMessages(history.Take(3).ToArray());
        var merged = VisibleChips(view).Single();
        view.ApplyMessages(history);
        var latest = DateTimeOffset.FromUnixTimeMilliseconds(created + 3000);
        Check(VisibleChips(view).Single() == merged && merged.AutomationId == "OpenCodeCoalescedNotice"
            && merged.Label == "系统更新与提醒（已合并 4 项）" && merged.BoundTimestamp == latest
            && merged.Content.Summary == "指令 date · Code Mode 工具目录更新 · 计划模式提醒 · 切换模型",
            "notice.incremental-mixed-run-merges-under-first-key-with-latest-timestamp");
        var timestamp = merged.TimestampText!;
        Check(timestamp.Text == OpenCodeTimestampFormatter.FormatDisplay(latest, now, exact: false)
            && timestamp.TapForTest() && timestamp.Text == OpenCodeTimestampFormatter.FormatDisplay(latest, now, exact: true),
            "notice.older-merged-timestamp-toggles-date-to-exact");
        var properties = merged.Content.Properties;
        Check(properties.Where(p => p.Kind == OpenCodeToolPropertyKind.Group).Select(p => p.Key)
                .SequenceEqual(new[] { "记录 1", "记录 2", "记录 3", "记录 4" })
            && properties.Where(p => p.Key == "类型").Select(p => p.Value)
                .SequenceEqual(new[] { "指令 date", OpenCodeCodeModeCatalogNotice.Title, "计划模式提醒", "切换模型" })
            && properties.Where(p => p.Key == "时间").Select(p => p.Value).SequenceEqual(history.Select(message =>
                DateTimeOffset.FromUnixTimeMilliseconds((long)message.Time!.Created).ToLocalTime()
                    .ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture)))
            && properties.Where(p => p.Key == "原文").Select(p => p.Value).SequenceEqual(history.Take(3).Select(message => message.Text))
            && properties.Any(p => p.Key == "来源" && p.Value == "core/date")
            && properties.Any(p => p.Key == "新增工具" && p.Value == "tools.browser.open、tools.browser.close")
            && properties.Any(p => p.Key == "先前模型" && p.Value == model.Previous!.Value.GetRawText()),
            "notice.mixed-detail-keeps-every-record-including-full-bodies-and-changes");
        Check(EntryKeys(view).SequenceEqual(history.Select(message => message.Id))
            && history.Skip(1).All(message => ConversationPerformanceTests.Window(view).Height(message.Id!) == 0),
            "notice.standalone-merge-changes-no-keys-and-zeroes-follower-heights");

        var idle = new OpenCodeMessage { Id = "msg_notice_idle_boundary", Type = OpenCodeMessageTypes.Idle, Outcome = "succeeded" };
        view.ApplyMessages(new[] { date, idle, plan });
        Check(VisibleChips(view).Single().AutomationId == "OpenCodeMachineNotice"
            && ConversationViewTestProbe.IsAttachedTo(single.Element, view),
            "notice.re-separating-a-merged-run-restores-single-presentations");
        view.ClearMessages();
    }

    private static void LeadingNoticesAcrossWindow()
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
        var user = new OpenCodeMessage { Id = "msg_window_notice_user", Type = OpenCodeMessageTypes.User, Text = "go" };
        var first = Assistant("msg_window_notice_tool", 4000, Tool("part_window_notice", "read", "completed", 3000, 4000));
        var history = new[] { user, DateInstruction(1000), CatalogMessage("msg_window_notice_catalog", CatalogAdded, 2000), first }
            .Concat(Enumerable.Range(0, 120).Select(index => user with { Id = "msg_older_notice_user_" + index })).ToArray();
        view.ApplyMessages(history);
        viewport.LayoutForTest();
        view.IsLoaded = true;
        view.FollowToBottom(viewport, () => true);
        view.RefreshViewport(viewport);
        CompositionTarget.Frame();
        viewport.ScrollForTest(0, intermediate: false);
        view.RefreshViewport(viewport);
        CompositionTarget.Frame();
        var group = HeaderGroups().Single(group => ConversationViewTestProbe.IsAttachedTo(group.Element, view));
        group.ToggleForTest();
        var catalog = VisibleChips(view).Single();
        Check(group.ItemsHost.Children[0] is FrameworkElement instruction
            && Constructed<OpenCodeInstructionNoticeView>().Any(row => ReferenceEquals(instruction, row.Element))
            && ReferenceEquals(group.ItemsHost.Children[1], catalog.Element)
            && catalog.BoundTimestamp is null && EntryKeys(view).SequenceEqual(history.Select(message => message.Id)),
            "notice.realized-processing-header-can-show-leading-zero-height-sources-again");
        view.IsLoaded = false;
        view.RaiseUnloadedForTest();
        view.ClearMessages();
    }
}
