using System;
using System.Collections.Immutable;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;

internal static partial class NativeTests
{
    private const string FileHistory = "{\"data\":[{\"id\":\"msg_step\",\"type\":\"assistant\",\"time\":{\"created\":2,\"completed\":3},"
        + "\"snapshot\":{\"start\":\"snapshot-start\",\"files\":[\"a.txt\"]}},{\"id\":\"msg_newer\",\"type\":\"user\",\"text\":\"newer text\"},"
        + "{\"id\":\"msg_older\",\"type\":\"user\",\"text\":\"older text\"}],\"cursor\":{\"next\":null}}";

    private static void RollbackConfirmationModel()
    {
        var possible = SessionRevertFilePolicy.Evaluate(new(true, false, ImmutableArray.Create("a.txt"), true, ImmutableArray<string>.Empty));
        foreach (var choice in possible.Choices)
        {
            var state = new OpenCodeRollbackConfirmationState(possible);
            Check(state.Title == "撤回这条及之后？" && state.Summary == "这条消息和它之后的内容会一起撤回，可能会改回 1 个文件。"
                && state.ConfirmIsDefault && state.Files.SequenceEqual(new[] { "a.txt" }) && state.FilesNotListed == 0,
                "real candidate list and possible wording permit the primary default, not default Cancel");
            Check(state.CanKeepFiles && state.KeepFilesNote == "选“只撤回消息”，文件保持现在的样子。", "supported preserve-files choice says exactly what stays");
            Check(state.TryChoose(choice) && !state.MarkStale() && !state.TryChoose(SessionRevertFileChoice.Cancelled) && state.Finish() == choice,
                "the first explicit choice wins over close/cancellation/late buttons");
        }
        var unknown = SessionRevertFilePolicy.Evaluate(new(false, false, ImmutableArray.Create("unconfirmed.txt"), false, ImmutableArray<string>.Empty));
        var unknownState = new OpenCodeRollbackConfirmationState(unknown);
        Check(unknownState.Summary == "这条消息和它之后的内容会一起撤回。现在不知道会不会改回文件。"
            && !unknownState.ConfirmIsDefault && unknownState.Files.IsEmpty && !unknownState.CanKeepFiles && unknownState.KeepFilesNote is null,
            "unknown evidence invents no count/list or preserve promise and has no default button");
        Check(!unknownState.TryChoose(SessionRevertFileChoice.KeepFiles) && unknownState.Finish() == SessionRevertFileChoice.Cancelled
            && !unknownState.TryChoose(SessionRevertFileChoice.RestoreFiles), "unsupported secondary and late primary cannot bypass closing");
        var cancelled = new OpenCodeRollbackConfirmationState(possible);
        Check(cancelled.MarkStale() && !cancelled.TryChoose(SessionRevertFileChoice.RestoreFiles) && cancelled.Finish() == SessionRevertFileChoice.Cancelled,
            "caller cancellation completes before any late confirm");
        var many = new OpenCodeRollbackConfirmationState(SessionRevertFilePolicy.Evaluate(new(true, false,
            Enumerable.Range(0, 130).Select(i => "f" + i).ToImmutableArray(), true, ImmutableArray<string>.Empty)));
        Check(many.Files.Length == 100 && many.FilesNotListed == 30
            && many.Summary == "这条消息和它之后的内容会一起撤回，可能会改回 130 个文件。"
            && OpenCodeRevertBarPresentation.NotListed(many.FilesNotListed) == "还有 30 个文件没有列出", "confirmation list uses the revert bar's 100-row cap without losing the real total");
        Check(OpenCodeRollbackCopy.ConfirmationRestoreFiles == "撤回并改回文件" && OpenCodeRollbackCopy.ConfirmationKeepFiles == "只撤回消息"
            && OpenCodeRollbackCopy.ConfirmationCancel == "取消" && OpenCodeRollbackCopy.ConfirmationFilesHeading == "可能改回的文件：",
            "all button and file-heading app copy is explicit and spoken Chinese");
    }

    private static async Task RollbackFileChoices()
    {
        foreach (var entry in new[] { "undo", "menu", "running-undo", "running-menu" })
        foreach (var choice in new[] { SessionRevertFileChoice.RestoreFiles, SessionRevertFileChoice.KeepFiles, SessionRevertFileChoice.Cancelled })
        {
            using var f = new Fixture { History = FileHistory, Busy = entry.StartsWith("running", StringComparison.Ordinal) };
            f.Page.ApplyHistory(Usual.ToList()); f.Page.Text("keep draft"); await f.Page.File();
            if (f.Busy) f.Page.SetWorking();
            int epoch = (int)f.Page.Epoch, attachments = f.Page.Snapshot.Attachments.Count, choices = 0;
            OpenCodeRollbackConfirmationDialog.Next = (decision, ct) =>
            {
                choices++;
                Check(f.Http.Posts == 0 && f.Page.RollbackDialogPending && !f.Page.SendEnabled && !ct.IsCancellationRequested,
                    "every entry asks before interrupt/stage and keeps native/composer ownership: " + entry);
                Check(decision.CanKeepFiles && decision.Knowledge == (f.Busy ? SessionRevertFileKnowledge.Unknown : SessionRevertFileKnowledge.PossibleFiles),
                    "running evidence is unknown before stop; idle metadata names candidates: " + entry);
                return Task.FromResult(choice);
            };
            if (entry.EndsWith("menu", StringComparison.Ordinal)) await f.MenuUndo("msg_older");
            else await f.Undo("keep draft");
            bool cancel = choice == SessionRevertFileChoice.Cancelled;
            Check(choices == 1 && await Unprotected(f) && !f.Page.RollbackDialogPending, "file choice is single and releases its lease/UI lifetime: " + entry + "/" + choice);
            if (cancel)
            {
                Check(f.Http.Posts == 0 && f.Stage is null && f.Page.Boundary is null && f.Page.Epoch == epoch && f.Page.Messages.Count == 0
                    && f.Page.Snapshot.Text == "keep draft" && f.Page.Snapshot.Attachments.Count == attachments
                    && f.Busy == entry.StartsWith("running", StringComparison.Ordinal), "cancel changes no messages, draft, attachment, file request or run: " + entry);
            }
            else
            {
                string target = entry.EndsWith("menu", StringComparison.Ordinal) ? "older" : "newer";
                string body = choice == SessionRevertFileChoice.KeepFiles ? "{\"messageID\":\"msg_" + target + "\",\"files\":false}" : "{\"messageID\":\"msg_" + target + "\"}";
                Check(f.Http.Posts == (entry.StartsWith("running", StringComparison.Ordinal) ? 3 : 1) && f.LastMutationBody == body
                    && f.Page.Boundary == "msg_" + target && f.Page.Snapshot.Text == "keep draft\n\n" + target + " text"
                    && f.Page.Snapshot.Attachments.Count == attachments && f.Page.Messages.Count == 0,
                    "confirmed file choice reaches the same withdrawal/text-restoration flow: " + entry + "/" + choice + " " + Notices(f));
            }
        }

        foreach (var failure in new[] { "state", "page" })
        foreach (var choice in new[] { SessionRevertFileChoice.RestoreFiles, SessionRevertFileChoice.Cancelled })
        {
            using var f = new Fixture(); f.Page.ApplyHistory(Usual.ToList());
            f.OnGet = path => { if (path == (failure == "state" ? "/api/session/ses_test" : "/api/session/ses_test/message")) throw new HttpRequestException("test-only preview failure"); };
            int choices = 0;
            OpenCodeRollbackConfirmationDialog.Next = (decision, _) =>
            {
                choices++;
                Check(decision.Knowledge == SessionRevertFileKnowledge.Unknown && decision.Files.IsEmpty
                    && decision.CanKeepFiles == (failure == "page"), "failed pre-read is a question, not no-files: " + failure);
                return Task.FromResult(choice);
            };
            await f.Undo("keep");
            Check(choices == 1 && f.Http.Posts == (choice == SessionRevertFileChoice.Cancelled ? 0 : 1) && await Unprotected(f)
                && f.Page.Messages.Count == 0 && f.Page.Snapshot.Text == (choice == SessionRevertFileChoice.Cancelled ? "keep" : "keep\n\nnewer text"),
                "failed pre-read cancel is silent/inert; explicit restore still goes through: " + failure);
        }

        using (var f = new Fixture { Stage = FileStage })
        {
            f.Page.ApplyHistory(Usual.ToList());
            OpenCodeRollbackConfirmationDialog.Next = (decision, _) =>
            {
                Check(!decision.CanKeepFiles && decision.Files.SequenceEqual(new[] { "a.txt" }), "moving a previous file-restoring stage offers no false preserve choice");
                return Task.FromResult(SessionRevertFileChoice.Cancelled);
            };
            await f.MenuUndo("msg_older");
            Check(f.Stage == FileStage && f.Http.Posts == 0 && await Unprotected(f), "cancel preserves the previous stage too");
        }
        foreach (var loss in new[] { "session", "source", "queued-session" })
        {
            using var f = new Fixture { History = FileHistory }; f.Page.ApplyHistory(Usual.ToList());
            await f.Page.StageNative(OpenCodeComposerClientActionKind.Undo, "undo", "keep");
            int opens = 0;
            OpenCodeRollbackConfirmationDialog.Next = (_, _) =>
            {
                opens++;
                if (loss == "source") f.Source.Revoke();
                else f.Page.Switch("ses_other");
                return Task.FromResult(SessionRevertFileChoice.RestoreFiles);
            };
            if (loss == "queued-session") f.Page.DispatcherQueue.HasThreadAccess = false;
            var action = f.Page.RunNative();
            if (loss == "queued-session")
            {
                Check(!action.IsCompleted && opens == 0 && f.Http.Posts == 0, "background choice is queued, not shown off-thread");
                f.Page.Switch("ses_other"); f.Page.DispatcherQueue.HasThreadAccess = true; f.Page.DrainDispatcher();
            }
            await action;
            Check(f.Http.Posts == 0 && f.Page.Messages.Count == 0 && opens == (loss == "queued-session" ? 0 : 1) && await Unprotected(f),
                "late/queued confirmation cannot stage after owner/source loss: " + loss);
        }
        using (var f = new Fixture { History = FileHistory })
        {
            f.Page.ApplyHistory(Usual.ToList()); await f.Page.StageNative(OpenCodeComposerClientActionKind.Undo, "undo");
            f.Page.DispatcherQueue.HasThreadAccess = false; int opens = 0;
            OpenCodeRollbackConfirmationDialog.Next = (_, _) =>
            {
                opens++;
                Check(f.Page.DispatcherQueue.HasThreadAccess && f.Page.RollbackDialogPending, "choice dialog opens only after UI dispatch");
                return Task.FromResult(SessionRevertFileChoice.Cancelled);
            };
            var action = f.Page.RunNative();
            Check(!action.IsCompleted && opens == 0, "coordinator callback waits for owning UI dispatcher");
            f.Page.DispatcherQueue.HasThreadAccess = true; f.Page.DrainDispatcher(); await action;
            Check(opens == 1 && f.Http.Posts == 0 && await Unprotected(f), "UI-dispatched cancel still sends nothing");
        }
        using (var f = new Fixture { Stage = FileStage })
        {
            f.Page.AcceptHistory("msg_newer");
            OpenCodeRollbackConfirmationDialog.Next = (_, _) => throw new Exception("Redo must never open withdrawal confirmation.");
            await f.Redo("keep");
            Check(f.Since.SequenceEqual(new[] { "DELETE /api/session/ses_test/revert" }) && f.Page.Snapshot.Text == "keep", "恢复 keeps its unasked DELETE and never edits the draft");
        }
    }
}
