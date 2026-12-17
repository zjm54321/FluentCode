using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;

internal static partial class Program
{
    private static void PendingImageBubbles()
    {
        var before = _assertions;
        ConversationViewTestProbe.Reset();
        var view = new OpenCodeConversationView();
        var payload = JsonSerializer.SerializeToElement(new { text = "[Image 1] [Image 2]", files = new[] { new { name = "clipboard", mime = "image/png", data = "AA==" } } });
        var image = new OpenCodeInboxItem { Id = "msg_image_pending", SessionId = "ses_image", Type = "user", Delivery = "steer", Payload = payload };
        var plain = image with { Id = "msg_plain_pending", Payload = JsonSerializer.SerializeToElement(new { text = "[Image 1]" }) };
        view.ApplyAdmittedSteer("ses_image", new[] { image, plain });
        var presenters = Constructed<OpenCodeRichTextPresenter>().ToArray();
        var pending = presenters.Single(p => p.Source == "[Image 1] [Image 2]");
        Check(pending.AttachmentCounts == (1, 0), "pending-image.real-transcript-supplies-own-attachment-count-to-shared-chip-renderer");
        Check(presenters.Single(p => p.Source == "[Image 1]").AttachmentCounts == (0, 0),
            "pending-image.another-message-with-literal-token-does-not-inherit-image-chip");
        Check(pending.RenderedAsComplete == true && presenters.Single(p => p.Source == "[Image 1]").RenderedAsComplete == true,
            "pending-image.pending-bubble-text-is-complete-so-no-link-waits-for-streaming-to-end");
        var thumbnails = ConversationViewTestProbe.Records.Where(c => c.Operation == "Attachments").Select(c => c.Subject)
            .OfType<OpenCodeUserAttachmentsView>().Distinct().ToArray();
        var imageView = thumbnails.Single(t => t.Attachments.Count == 1);
        Check(imageView.Attachments[0] is { Name: "图片", Image.Reference: "data:image/png;base64,AA==" },
            "pending-image.real-transcript-uses-shared-thumbnail-source-not-raw-clipboard-caption");
        view.ApplyAdmittedSteer("ses_image", new[] { image with { Payload = JsonSerializer.SerializeToElement(new { text = "[Image 1] [Image 2]" }) }, plain });
        Check(pending.AttachmentCounts == (0, 0) && imageView.Attachments.Count == 0,
            "pending-image.same-text-removal-of-file-updates-chip-eligibility-and-thumbnail");
        view.ApplyAdmittedSteer("ses_image", new[] { image, plain });
        Check(pending.AttachmentCounts == (1, 0) && imageView.Attachments.Count == 1,
            "pending-image.same-text-restoration-of-file-restores-chip-eligibility-and-thumbnail");
        view.ApplyAdmittedSteer("ses_image", Array.Empty<OpenCodeInboxItem>());
        Check(imageView.DisposeCount > 0, "pending-image.withdrawal-disposes-thumbnail-details");
        view.ApplyMessages(new[] { new OpenCodeMessage { Id = image.Id, Type = "user", Text = "[Image 1] [Image 2]", Files = payload.GetProperty("files") } });
        var sent = Constructed<OpenCodeRichTextPresenter>().Last();
        Check(sent.AttachmentCounts == pending.AttachmentCounts && sent.Source == pending.Source,
            "pending-image.delivered-bubble-receives-identical-text-and-attachment-chip-rule");
        Check(sent.RenderedAsComplete == true, "pending-image.delivered-bubble-text-is-complete-too");
        Console.WriteLine($"PASS pending image bubbles: {_assertions - before} assertions; production ConversationView/projection, inert rich-text and thumbnail UI boundaries.");
    }

    // Transcript message menu (right-click == touch press-and-hold): 复制整段 text and the /undo-/redo gating.
    private static void TranscriptMessageMenus()
    {
        var before = _assertions;
        ConversationViewTestProbe.Reset();
        var view = new OpenCodeConversationView();
        OpenCodeRollbackContext? context = new(Running: false, ActionPending: false, RevertStaged: false);
        view.RollbackContext = () => context;
        OpenCodeRollbackRequest? requested = null;
        view.RollbackRequested += (_, request) => requested = request;
        (string Id, string? Text)? forkRequested = null;
        view.ForkMessageRequested += (id, text) => forkRequested = (id, text);
        OpenCodeMessage User(string id, string text, long at) => new() { Id = id, Type = "user", Text = text, Time = new() { Created = at } };
        var first = User("msg_menu_u1", "第一条 **消息**", 1);
        var answer = new OpenCodeMessage
        {
            Id = "msg_menu_a1", Type = "assistant", Time = new() { Created = 2, Completed = 3 },
            Content = new() { new() { Id = "part_menu_text", Type = "text", Text = "回答段落\n\n```cs\nvar x = 1;\n```" } },
        };
        var last = User("msg_menu_u2", "最后一条", 4);
        view.ApplyMessages(new[] { first, answer, last });

        var menus = Constructed<OpenCodeMessageMenuProbe>().ToArray();
        var presenters = Constructed<OpenCodeRichTextPresenter>().ToArray();
        Check(menus.Length == 3 && presenters.All(p => p.TextContextFlyout is OpenCodeMessageMenuProbe),
            "menu.every-user-bubble-and-assistant-text-shares-one-menu-with-its-text");
        // A user's message is finished text: the renderer is told so, and makes a chip of a link at its very end at once.
        Check(presenters.Single(p => p.Source == first.Text).RenderedAsComplete == true
            && presenters.Single(p => p.Source == last.Text).RenderedAsComplete == true,
            "transcript.user-bubble-text-is-complete-so-a-link-at-its-end-is-a-chip-at-once");
        var firstMenu = menus.Single(m => m.WholeText() == first.Text);
        var answerMenu = menus.Single(m => m.WholeText() == answer.Content![0].Text);
        var lastMenu = menus.Single(m => m.WholeText() == last.Text);
        Check(firstMenu.ForkAction is not null && lastMenu.ForkAction is not null && answerMenu.ForkAction is null,
            "menu.fork-only-on-real-user-bubbles-with-host");
        firstMenu.ForkAction!();
        Check(forkRequested == (first.Id!, first.Text), "menu.fork-names-chosen-message-and-seeds-its-text");
        // r29-u (R1): every bubble of a message the user sent is a point to go back to; an answer is not.
        Check(firstMenu.Rollback!() is { UndoVisible: true, UndoEnabled: true, UndoLabel: "撤回这条及之后", UndoHint: null, RedoVisible: false }
            && lastMenu.Rollback!() is { UndoVisible: true, UndoEnabled: true, UndoLabel: "撤回这条及之后" },
            "menu.undo-offered-on-every-user-message-older-ones-too");
        Check(firstMenu.Rollback!()!.UndoTooltip == "这条消息和它之后的内容都会撤回；可能改回文件时，先让你选择（/undo）", "menu.undo-tooltip-says-file-changes-ask-first");
        Check(answerMenu.Rollback!() is { UndoVisible: false }, "menu.undo-never-on-assistant-text");

        // Running: still enabled, and the label says that choosing it stops the run (R4).
        context = context with { Running = true };
        Check(firstMenu.Rollback!() is { UndoVisible: true, UndoEnabled: true, UndoLabel: "停止运行并撤回", UndoHint: null }
            && firstMenu.Rollback!()!.UndoTooltip.StartsWith("先选择是否改回文件，再停止当前运行", StringComparison.Ordinal), "menu.undo-while-running-says-choice-precedes-stop");
        context = context with { Running = false, RevertStaged = true };
        Check(answerMenu.Rollback!() is { RedoVisible: true, RedoEnabled: true, RedoHint: null }
            && firstMenu.Rollback!() is { RedoVisible: true, RedoEnabled: true, UndoVisible: true, UndoEnabled: true },
            "menu.redo-offered-on-every-message-while-revert-staged-and-undo-can-step-further-back");
        // 恢复 never stops a run (R7): disabled, with the sentence that says what to do first.
        context = context with { Running = true };
        Check(answerMenu.Rollback!() is { RedoVisible: true, RedoEnabled: false, RedoHint: "先停止运行" }, "menu.redo-disabled-while-running-says-stop-first");
        context = context with { Running = false, ActionPending = true };
        Check(answerMenu.Rollback!() is { RedoEnabled: false, RedoHint: "另一操作进行中" }
            && lastMenu.Rollback!() is { UndoVisible: true, UndoEnabled: false, UndoHint: "另一操作进行中" }, "menu.both-disabled-while-other-action-pending");

        firstMenu.RollbackRequested!(true);
        Check(requested == new OpenCodeRollbackRequest(true, first.Id), "menu.undo-names-its-own-message-not-the-newest");
        lastMenu.RollbackRequested!(true);
        Check(requested == new OpenCodeRollbackRequest(true, last.Id), "menu.undo-on-newest-names-the-newest");
        answerMenu.RollbackRequested!(false);
        Check(requested == new OpenCodeRollbackRequest(false, null), "menu.redo-routes-to-page-native-redo");
        firstMenu.RollbackRequested!(false);
        Check(requested == new OpenCodeRollbackRequest(false, null), "menu.redo-from-a-user-bubble-carries-no-message");

        // Edited text is what 复制整段 copies; a later user message is one more target and takes none away.
        view.ApplyMessages(new[] { first, answer, last with { Text = "最后一条（已更新）" },
            User("msg_menu_u3", "更新后的最后一条", 5) });
        context = context with { ActionPending = false, RevertStaged = false };
        Check(lastMenu.WholeText() == "最后一条（已更新）", "menu.copy-whole-tracks-updated-text");
        lastMenu.ForkAction!();
        Check(forkRequested == (last.Id!, "最后一条（已更新）"), "menu.fork-captures-current-edited-message-text");
        Check(lastMenu.Rollback!() is { UndoVisible: true, UndoEnabled: true }, "menu.undo-stays-on-a-message-that-is-no-longer-the-newest");

        // r29-u (R1, orchestrator ruling 2): "a message the user sent himself" is the view's own decision. The view
        // draws a row as something other than his bubble for four reasons (instruction notice, async completion,
        // 转入后台 notice, internal initiator). One fixture of type "user" per reason, and each reason's natural row:
        // what /undo may take is exactly what the view drew as a bubble that offers 撤回. Never a second list.
        const string backgroundNotice = "User requested that active blocking work be moved to the background.\n\nBackgrounded work:\n- subagent: menu task"
            + "\n\nThe backgrounded work is still unfinished. Move on to other work if you can. If there is nothing else useful to do, finish your response. "
            + "Do not wait, sleep, poll, or report the backgrounded work as complete until a later completion notification is added to the conversation.";
        static System.Text.Json.JsonElement Meta(string json) => System.Text.Json.JsonDocument.Parse(json).RootElement.Clone();
        var instructionMeta = Meta("{\"notice\":\"instructions\",\"sources\":[\"AGENTS.md\"]}");
        var instructionPathsMeta = Meta("{\"instruction\":{\"paths\":[\"/work/AGENTS.md\"]}}");
        var completionMeta = Meta("{\"source\":\"shell\",\"shellID\":\"sh_menu\",\"state\":\"completed\",\"exit\":0}");
        var fixtures = new (string Reason, OpenCodeMessage Row)[]
        {
            ("instruction notice, type user", new() { Id = "msg_kind_u_instruction", Type = "user", Text = "用户类型的指令通知", Metadata = instructionMeta, Time = new() { Created = 10 } }),
            ("instruction file row, type user", new() { Id = "msg_kind_u_paths", Type = "user", Text = "Instructions from: /work/AGENTS.md (user)", Metadata = instructionPathsMeta, Time = new() { Created = 11 } }),
            ("async completion, type user", new() { Id = "msg_kind_u_completion", Type = "user", Text = "用户类型的后台完成", Metadata = completionMeta, Time = new() { Created = 12 } }),
            ("转入后台 notice, type user", new() { Id = "msg_kind_u_background", Type = "user", Text = backgroundNotice, Time = new() { Created = 13 },
                Content = new() { new() { Id = "part_kind_bg", Type = "text", Text = backgroundNotice, Synthetic = true } } }),
            ("internal initiator, type user", new() { Id = "msg_kind_u_initiator", Type = "user", Text = "SLIM_INTERNAL_INITIATOR continue", Time = new() { Created = 14 } }),
            ("instruction notice", new() { Id = "msg_kind_instruction", Type = "system", Text = "指令通知正文", Metadata = instructionMeta, Time = new() { Created = 15 } }),
            ("instruction file row", new() { Id = "msg_kind_paths", Type = "synthetic", Text = "Instructions from: /work/AGENTS.md", Metadata = instructionPathsMeta, Time = new() { Created = 16 } }),
            ("async completion", new() { Id = "msg_kind_completion", Type = "synthetic", Text = "Background task completed", Metadata = completionMeta, Time = new() { Created = 17 } }),
            ("转入后台 notice", new() { Id = "msg_kind_background", Type = "synthetic", Text = backgroundNotice.Replace("menu task", "menu task two"), Time = new() { Created = 18 } }),
            ("internal initiator", new() { Id = "msg_kind_initiator", Type = "synthetic", Text = "SLIM_INTERNAL_INITIATOR continue (synthetic)", Time = new() { Created = 19 } }),
        };
        var newest = User("msg_menu_u3", "更新后的最后一条", 5);
        var history = new List<OpenCodeMessage> { first, answer, last with { Text = "最后一条（已更新）" }, newest };
        history.AddRange(fixtures.Select(fixture => fixture.Row));
        view.ApplyMessages(history);
        Check(fixtures.Select(fixture => fixture.Row.Text).Distinct().Count() == fixtures.Length, "menu.fixture-texts-are-distinct-so-a-menu-names-one-row");
        var drawn = Constructed<OpenCodeMessageMenuProbe>().ToArray();
        bool Bubble(OpenCodeMessage row) => drawn.Any(menu => menu.WholeText() == row.Text && menu.Rollback!() is { UndoVisible: true });
        Check(OpenCodeConversationView.IsUserBubble(first) && Bubble(first) && !OpenCodeConversationView.IsUserBubble(answer),
            "menu.predicate-his-own-message-is-a-bubble-an-answer-is-not");
        foreach (var (reason, row) in fixtures)
            Check(OpenCodeConversationView.IsUserBubble(row) == Bubble(row),
                "menu.predicate-equals-what-the-view-drew: " + reason + " predicate=" + OpenCodeConversationView.IsUserBubble(row) + " bubble=" + Bubble(row));
        foreach (var (reason, row) in fixtures.Where(fixture => fixture.Row.Type != "user" || fixture.Reason.StartsWith("转入后台", StringComparison.Ordinal)
            || fixture.Reason.StartsWith("internal", StringComparison.Ordinal)))
        {
            Check(!OpenCodeConversationView.IsUserBubble(row) && !Bubble(row), "menu.machine-row-is-not-a-target-and-shows-no-undo: " + reason);
            Check(!drawn.Any(menu => menu.WholeText() == row.Text && menu.ForkAction is not null), "menu.machine-row-has-no-fork: " + reason);
        }
        // /undo takes the newest row the view drew as his bubble, skipping every machine row above it.
        var onlyMachineAbove = new List<OpenCodeMessage> { first, answer, newest };
        onlyMachineAbove.AddRange(fixtures.Where(fixture => !OpenCodeConversationView.IsUserBubble(fixture.Row)).Select(fixture => fixture.Row));
        Check(OpenCodeMessageRollbackPolicy.LatestRegularUserMessage(onlyMachineAbove, OpenCodeConversationView.IsUserBubble)?.Id == newest.Id
            && OpenCodeMessageRollbackPolicy.LatestRegularUserMessage(onlyMachineAbove.Skip(3).Prepend(answer).ToList(), OpenCodeConversationView.IsUserBubble) is null,
            "menu.policy-undo-command-takes-the-newest-bubble-of-his-and-nothing-when-there-is-none");
        Check(OpenCodeMessageRollbackPolicy.LatestRegularUserMessage(new[] { first, new OpenCodeMessage { Type = "user", Text = "no id" } }, OpenCodeConversationView.IsUserBubble)?.Id == first.Id,
            "menu.policy-a-row-without-an-id-cannot-be-named-to-the-server");
        Check(OpenCodeMessageRollbackPolicy.Evaluate(null, true) is null
            && OpenCodeMessageRollbackPolicy.Evaluate(new(false, false, false), false) is { UndoVisible: false, RedoVisible: false }, "menu.policy-nothing-to-offer-on-an-answer-with-no-stage");

        view.RollbackContext = null; // Child / read-only windows.
        Check(lastMenu.Rollback!() is null, "menu.no-rollback-without-main-page-host");

        // Assistant text that is still being written stays "possibly streaming": only then does the renderer hold back
        // a link at its very end until the text pauses, instead of flickering a half-written address into a chip.
        var writing = new OpenCodeMessage
        {
            Id = "msg_menu_a2", Type = "assistant", Time = new() { Created = 6 },
            Content = new() { new() { Id = "part_menu_writing", Type = "text", Text = "正在输出 https://a.com/x" } },
        };
        view.ApplyMessages(new[] { first, answer, last with { Text = "最后一条（已更新）" }, User("msg_menu_u3", "更新后的最后一条", 5), writing });
        Check(Constructed<OpenCodeRichTextPresenter>().Single(p => p.Source == writing.Content![0].Text).RenderedAsComplete == false,
            "transcript.assistant-text-still-being-written-is-not-declared-complete");

        // Sessions named in a message: a user's bubble and an assistant's text are given the page's answers about
        // sessions before they render (their renderer makes the chips). A view that has none gives none.
        Check(Constructed<OpenCodeRichTextPresenter>().All(p => p.RenderedSessions is null), "transcript.no-session-answers-no-session-chips");
        var sessions = new OpenCodeSessionLinkHost(() => null, _ => null, _ => System.Threading.Tasks.Task.FromResult<string?>(null), _ => { });
        view.SessionLinks = sessions;
        var asks = User("msg_menu_u4", "从 ses_e1bc90e51ffe7jwd31wg9OqQ2m 恢复", 7);
        var names = new OpenCodeMessage
        {
            Id = "msg_menu_a3", Type = "assistant", Time = new() { Created = 8, Completed = 9 },
            Content = new() { new() { Id = "part_menu_names", Type = "text", Text = "见 `ses_e1bc90e51ffe7jwd31wg9OqQ2m`" } },
        };
        view.ApplyMessages(new[] { first, answer, last with { Text = "最后一条（已更新）" }, User("msg_menu_u3", "更新后的最后一条", 5), writing, asks, names });
        Check(ReferenceEquals(Constructed<OpenCodeRichTextPresenter>().Single(p => p.Source == asks.Text).RenderedSessions, sessions)
            && ReferenceEquals(Constructed<OpenCodeRichTextPresenter>().Single(p => p.Source == names.Content![0].Text).RenderedSessions, sessions),
            "transcript.user-bubble-and-assistant-text-take-the-session-answers-before-rendering");
        var local = User("local_user", "local-only user text", 30);
        view.ApplyMessages(new[] { local });
        Check(Constructed<OpenCodeMessageMenuProbe>().Single(menu => menu.WholeText() == local.Text).ForkAction is null,
            "menu.local-only-user-message-has-no-fork");
        var noHost = new OpenCodeConversationView();
        noHost.ApplyMessages(new[] { User("msg_no_host", "read-only user text", 31) });
        Check(Constructed<OpenCodeMessageMenuProbe>().Single(menu => menu.WholeText() == "read-only user text").ForkAction is null,
            "menu.read-only-view-without-fork-event-host-has-no-fork");
        Console.WriteLine($"PASS transcript message menu: {_assertions - before} assertions; real ConversationView + policy, inert menu shim.");
    }
}
