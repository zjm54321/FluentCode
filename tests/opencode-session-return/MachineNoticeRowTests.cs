using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

internal static partial class Program
{
    private static void MachineNoticeRows(string repo)
    {
        var before = _assertions;
        var plan = MachineMessage("msg_machine_plan_row", MachinePlanEnter("/home/server/.opencode/plan"));
        var leave = MachineMessage("msg_machine_leave_row", MachinePlanLeave);
        var goal = MachineMessage("msg_machine_goal_row", MachineGoalText, goal: true);
        var persistent = new OpenCodeMessage
        {
            Id = "msg_machine_persistent_row",
            Type = OpenCodeMessageTypes.Synthetic,
            Text = "Persistent mode reminder: keep working until complete.",
            Time = new() { Created = 25 },
            Metadata = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>("{\"openai.persistent-reminder\":{\"clock\":60000,\"budget\":300000}}"),
        };
        var user = new OpenCodeMessage { Id = "msg_machine_user_row", Type = "user", Text = "Implement the client reminder rows.", Time = new() { Created = 1 } };

        ConversationViewTestProbe.Reset();
        var view = new OpenCodeConversationView();
        var history = new[] { user, plan, leave, goal, persistent };
        view.ApplyMessages(history);
        var rows = Constructed<OpenCodeTimelineChipView>().Where(row => row.AutomationId == "OpenCodeMachineNotice").ToArray();
        Check(rows.Length == 4 && rows.Select(row => row.Label).SequenceEqual(new[] { "计划模式提醒", "计划模式提醒", "目标续跑", "持续模式提醒" }),
            "machine.preserves-each-consecutive-message-presentation");
        var combined = VisibleChips(view).Single();
        Check(combined.Label == "系统更新与提醒（已合并 4 项）" && !Constructed<OpenCodeToolGroupView>().Any(),
            "machine.standalone-reminders-merge-without-starting-a-processing-group");
        foreach (var (row, message) in rows.Zip(history.Skip(1)))
            Check(row.Content is { Target: "", Summary: "", Status: null, DetailMarkdown: false } content
                && content.AccessibleName == content.Name && content.DetailTitle == content.Name
                && content.Properties.Count == 0 && content.DetailText == message.Text
                && row.LinkInvoked is null, "machine.only-the-chinese-label-is-visible-and-full-original-text-is-in-detail");
        Check(!MachineRawTextShown(view), "machine.no-english-reminder-body-in-transcript");
        Check(view.TurnOutline.Count == 1 && OpenCodeConversationView.IsUserBubble(user)
            && !OpenCodeConversationView.IsUserBubble(plan) && !OpenCodeConversationView.IsUserBubble(goal) && !OpenCodeConversationView.IsUserBubble(persistent),
            "machine.notices-are-neither-user-turns-nor-rollback-points");

        // Repeated accepted snapshots reuse the same rows. Prepending history adds rows without replacing the tail.
        Check(view.TryApplyRefreshedMessages(history.Select(message => message with { }).ToArray())
            && Constructed<OpenCodeTimelineChipView>().Count() == 5 && rows.All(row => row.DisposeCount == 0),
            "machine.unchanged-authoritative-history-reuses-rows");
        var older = MachineMessage("msg_machine_older_row", MachinePlanLeave);
        history = new[] { older }.Concat(history).ToArray();
        view.ApplyMessages(history);
        Check(Constructed<OpenCodeTimelineChipView>().Count() == 6 && rows.All(row => row.DisposeCount == 0)
            && !MachineRawTextShown(view), "machine.history-prepend-keeps-each-existing-reminder-and-detail");

        var reply = new OpenCodeMessage { Id = "msg_machine_stream", Type = "assistant", Time = new() { Created = 30 },
            Content = new() { new() { Id = "part_machine_stream", Type = "text", Text = "Working on the client." } } };
        history = history.Append(reply).ToArray();
        view.ApplyMessages(history);
        var owner = new object();
        view.BindIncrementalSnapshot(owner, 1);
        var grown = reply with { Content = new() { reply.Content![0] with { Text = "Working on the client. The row is ready." } } };
        Check(view.TryApplyMessageChanges(new[] { grown }, owner, 1, 2)
            && rows.All(row => row.DisposeCount == 0) && !MachineRawTextShown(view),
            "machine.assistant-streaming-does-not-rebuild-or-expand-reminder-bodies");
        view.ClearMessages();
        Check(Constructed<OpenCodeTimelineChipView>().All(row => row.DisposeCount == 1), "machine.clear-disposes-each-row-once");

        ConversationViewTestProbe.Reset();
        view = new OpenCodeConversationView();
        var now = DateTimeOffset.Now;
        var clock = now.ToUnixTimeMilliseconds();
        var deadline = now.AddHours(24).ToUnixTimeMilliseconds();
        var active = persistent with { Metadata = System.Text.Json.JsonSerializer.SerializeToElement(
            new Dictionary<string, object> { ["openai.persistent-reminder"] = new { clock, budget = new { deadline, renewed = clock } } }) };
        view.ApplyMessages(new[] { active });
        var budgetRow = VisibleChips(view).Single().Content;
        Check(budgetRow.Name == "持续模式提醒" && budgetRow.Target.StartsWith("剩 ", StringComparison.Ordinal)
            && budgetRow.AccessibleName == "持续模式提醒 · " + budgetRow.Target
            && budgetRow.Properties.Select(p => p.Key).SequenceEqual(new[] { "状态", "剩余预算", "任务截止", "上次续期", "记录时间" })
            && budgetRow.Properties[0].Value == "持续模式进行中" && budgetRow.DetailText == persistent.Text,
            "machine.active-persistent-notice-keeps-label-and-renders-budget-summary-and-detail");
        var ended = active with { Id = "msg_machine_persistent_ended",
            Metadata = System.Text.Json.JsonSerializer.SerializeToElement(
                new Dictionary<string, object> { ["openai.persistent-reminder"] = new { clock } }) };
        view.ApplyMessages(new[] { active, ended });
        var foldedBudget = VisibleChips(view).Single().Content;
        var endedRow = Constructed<OpenCodeTimelineChipView>().Single(row => row.Content.Target == "预算已结束").Content;
        Check(endedRow.Name == "持续模式提醒" && endedRow.Properties.Select(p => p.Key).SequenceEqual(new[] { "状态", "记录时间" })
            && endedRow.Properties[0].Value == "已结束"
            && foldedBudget.Properties.Any(p => p is { Depth: 1, Key: "任务截止" })
            && foldedBudget.Properties.Any(p => p is { Depth: 1, Key: "状态", Value: "已结束" }),
            "machine.ended-persistent-notice-and-folded-details-retain-budget-state");
        view.ClearMessages();

        ConversationViewTestProbe.Reset();
        view = new OpenCodeConversationView();
        var current = CurrentPlanMessage("msg_plan_current_row", CurrentPlanEnter("/home/server/.opencode/plan"), "core/agent");
        var currentLeave = CurrentPlanMessage("msg_plan_current_leave", CurrentPlanLeave, "core/agent");
        var reducer = new OpenCodeEventReducer("ses_plan");
        var received = new[] { current, currentLeave }.Select(OpenCodeInstructionNoticeProjection.SanitizeForClient).ToArray();
        view.ApplyMessages(reducer.MergeSnapshot(received, reducer.Version));
        var currentRows = Constructed<OpenCodeTimelineChipView>().Where(row => row.AutomationId == "OpenCodeMachineNotice").ToArray();
        Check(currentRows.Length == 2 && currentRows.All(row => row.Label == "计划模式提醒")
            && currentRows.Zip(new[] { current, currentLeave }).All(pair => pair.First.DetailText == pair.Second.Text)
            && VisibleChips(view).Single().Label == "计划模式提醒（已合并 2 项）"
            && !MachineRawTextShown(view), "machine.current-plan-renders-own-collapsed-row-after-rest-sanitization-and-event-merge");
        view.ClearMessages();

        // Strict text matching must switch the visual kind, rather than keeping a stale raw-text or notice entry.
        ConversationViewTestProbe.Reset();
        view = new OpenCodeConversationView();
        var partial = plan with { Text = plan.Text![..^"</system-reminder>".Length] };
        view.ApplyMessages(new[] { partial });
        Check(!Constructed<OpenCodeTimelineChipView>().Any() && MachineRawTextShown(view),
            "machine.partial-plan-template-keeps-the-existing-plain-text-fallback");
        view.ApplyMessages(new[] { plan });
        var matched = Constructed<OpenCodeTimelineChipView>().Single();
        Check(matched.AutomationId == "OpenCodeMachineNotice" && matched.Content.DetailText == plan.Text
            && VisibleChips(view).Single() == matched && !MachineRawTextShown(view),
            "machine.complete-template-replaces-raw-text-with-a-row");
        var sameIdGoal = goal with { Id = plan.Id };
        view.ApplyMessages(new[] { sameIdGoal });
        Check(Constructed<OpenCodeTimelineChipView>().Single() == matched && matched.Label == "目标续跑"
            && matched.DetailText == MachineGoalText, "machine.matched-message-update-refreshes-label-and-detail-in-place");
        var unmarked = sameIdGoal with { Metadata = null };
        Check(!view.TryApplyRefreshedMessages(new[] { unmarked }), "machine.changed-marker-requires-the-full-classification-path");
        view.ApplyMessages(new[] { unmarked });
        Check(matched.DisposeCount == 1 && MachineRawTextShown(view), "machine.lost-marker-restores-ordinary-text-and-disposes-row");
        view.ClearMessages();

        // Human quotations, even with goal metadata, stay visible prose. Goal kickoff stays outside this change.
        foreach (var message in new[] { plan, goal })
        {
            ConversationViewTestProbe.Reset();
            view = new OpenCodeConversationView();
            var quote = message with { Type = "user" };
            view.ApplyMessages(new[] { quote });
            Check(OpenCodeConversationView.IsUserBubble(quote) && !Constructed<OpenCodeTimelineChipView>().Any() && MachineRawTextShown(view),
                "machine.user-quotation-is-still-a-visible-user-bubble");
            view.ClearMessages();
        }
        ConversationViewTestProbe.Reset();
        view = new OpenCodeConversationView();
        view.ApplyMessages(new[] { goal with { Description = "Goal: Ship the client" } });
        Check(!Constructed<OpenCodeTimelineChipView>().Any(), "machine.described-goal-kickoff-keeps-its-existing-presentation");
        view.ClearMessages();

        MachineNoticeVirtualization(plan);

        // The inert row does not exercise native popup/automation; assert the reused production routing itself.
        var chipSource = File.ReadAllText(Path.Combine(repo, "src/FluentCode/Pages/OpenCode/OpenCodeTimelineChipView.cs"));
        Check(chipSource.Contains("_chip.Click += (_, _) => OpenCodeToolDetailPopup.Shared.TogglePinned(Source);", StringComparison.Ordinal)
            && chipSource.Contains("AutomationProperties.SetName(_chip, content.AccessibleName);", StringComparison.Ordinal),
            "machine.existing-button-pins-shared-detail-and-uses-label-accessibility");
        Check(chipSource.Contains("OpenCodeInteractionUi.StyledText(_content.DetailText, OpenCodeInteractionUi.BodyStyleKey, true)", StringComparison.Ordinal)
            && chipSource.Contains("OpenCodeToolDetailPopup.Shared.Refresh(Source);", StringComparison.Ordinal),
            "machine.existing-detail-builder-shows-plain-original-body-and-refreshes-it");
        Console.WriteLine($"PASS machine notice rows: {_assertions - before} assertions; real ConversationView/window, inert existing rows, source-linked popup routing; nothing drawn on a screen.");
    }

    private static void MachineNoticeVirtualization(OpenCodeMessage notice)
    {
        ConversationViewTestProbe.Reset();
        var view = new OpenCodeConversationView { TestTop = 0 };
        var viewport = new ScrollView { Content = view, ViewportHeight = 480 };
        viewport.LayoutForTest = () =>
        {
            foreach (var element in view.Children.OfType<FrameworkElement>())
                if (element.Height <= 0) element.ActualHeight = 80;
            viewport.ScrollableHeight = Math.Max(0, view.Children.OfType<FrameworkElement>()
                .Sum(element => (element.Height > 0 ? element.Height : element.ActualHeight)
                    + element.Margin.Top + element.Margin.Bottom) - viewport.ViewportHeight);
            view.RaiseLayoutUpdatedForTest();
        };
        var history = Enumerable.Range(0, 120).Select(index => new OpenCodeMessage
        {
            Id = "msg_machine_history_" + index, Type = "user", Text = "History request " + index,
            Time = new() { Created = index + 1 },
        }).ToArray();
        history[5] = notice;
        view.ApplyMessages(history);
        viewport.LayoutForTest(); // Native Loaded follows initial layout; inert rows otherwise begin with height zero.
        view.IsLoaded = true;
        view.FollowToBottom(viewport, () => true);
        view.RefreshViewport(viewport);
        CompositionTarget.Frame();
        var entry = MachineEntries(view).Single(item => (string)item.GetType().GetProperty("Key")!.GetValue(item)! == notice.Id);
        Check(entry.GetType().GetProperty("Element")!.GetValue(entry) is null
            && (bool)entry.GetType().GetProperty("IsMachineNotice")!.GetValue(entry)!,
            "machine.offscreen-history-retains-notice-classification-without-a-body-control");
        viewport.ScrollForTest(0, intermediate: false);
        view.RefreshViewport(viewport);
        CompositionTarget.Frame();
        var row = Constructed<OpenCodeTimelineChipView>().Last(chip => chip.DisposeCount == 0);
        Check(row.Label == "计划模式提醒" && row.DetailText == notice.Text
            && ConversationViewTestProbe.IsAttachedTo(row.Element, view) && !MachineRawTextShown(view),
            "machine.realizing-older-history-restores-the-same-collapsed-row-and-original-detail");
        view.IsLoaded = false;
        view.RaiseUnloadedForTest();
        view.ClearMessages();
    }

    private static bool MachineRawTextShown(OpenCodeConversationView view)
    {
        static bool Raw(string? text) => text is not null && (text.Contains("You are in Plan mode.", StringComparison.Ordinal)
            || text.Contains("You are NO LONGER in Plan mode.", StringComparison.Ordinal)
            || text.Contains("Continue working toward the active goal.", StringComparison.Ordinal)
            || text.Contains("Persistent mode reminder:", StringComparison.Ordinal));
        static bool Walk(object? element) => element switch
        {
            TextBlock block => Raw(block.Text),
            Panel panel => panel.Children.Cast<object>().Any(Walk),
            Border border => Walk(border.Child),
            ContentControl control => Walk(control.Content),
            _ => false,
        };
        return MachineEntries(view).Any(entry => Walk(entry.GetType().GetProperty("Element")!.GetValue(entry)))
            || ConversationViewTestProbe.Records.Any(record => record.Operation == "Render" && Raw(record.Input as string));
    }

    private static IEnumerable<object> MachineEntries(OpenCodeConversationView view)
        => ((IEnumerable)typeof(OpenCodeConversationView).GetField("_entries", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!).Cast<object>();
}
