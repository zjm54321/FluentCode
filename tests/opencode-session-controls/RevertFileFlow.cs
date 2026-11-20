using System;
using System.Collections.Immutable;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;

internal static partial class Program
{
    private static string FileAssistant(string id, bool completed, params string[] files)
        => JsonSerializer.Serialize(new
        {
            id,
            type = "assistant",
            time = completed ? new { created = 2, completed = (int?)3 } : new { created = 2, completed = (int?)null },
            snapshot = new { start = "snapshot-start", files },
        }).Replace(",\"completed\":null", "", StringComparison.Ordinal);

    private static async Task RevertFileFlow()
    {
        using (var server = new Server())
        {
            using var client = server.Client();
            var page = await client.GetRevertFilePageAsync("ses_control", null);
            Check(page.Messages.Select(message => message.MessageId).SequenceEqual(new[] { "msg_i", "msg_a", "msg_z" })
                && page.NextCursor is null && Uri.UnescapeDataString(server.Requests.Last().Query) == "?limit=100&order=desc",
                "file metadata starts at the fresh newest page, explicitly descending and limited to 100");
            await client.GetRevertFilePageAsync("ses_control", "opaque cursor");
            Check(Uri.UnescapeDataString(server.Requests.Last().Query) == "?limit=100&cursor=opaque cursor",
                "a metadata cursor carries order; the continuation request does not also specify order");
            foreach (var malformed in new[]
            {
                "{\"data\":[],\"cursor\":null}",
                Server.Page("{\"id\":\"wrong\",\"type\":\"user\"}"),
                Server.Page("{\"id\":\"msg_bad\",\"type\":\"unknown\"}"),
                Server.Page("{\"id\":\"msg_bad\",\"type\":\"assistant\",\"time\":{\"created\":1,\"completed\":null}}"),
                Server.Page(FileAssistant("msg_bad", true, "a.txt").Replace("[\"a.txt\"]", "null", StringComparison.Ordinal)),
                Server.Page(string.Join(",", Enumerable.Range(0, 101).Select(i => Server.User("msg_" + i, i, "x")))),
            })
            {
                server.OnRoute = request => request.RequestUri!.AbsolutePath.EndsWith("/message", StringComparison.Ordinal)
                    ? Task.FromResult(Server.Json(200, malformed)) : null;
                await Throws<OpenCodeProtocolException>(() => client.GetRevertFilePageAsync("ses_control", null), "malformed metadata cannot prove no files");
            }
            server.OnRoute = null;
            int before = server.Requests.Count;
            await Throws<OperationCanceledException>(() => client.StageRevertGuardedAsync("ses_control", "msg_a", false, _ => false), "preserve-files start guard");
            Check(server.Requests.Count == before, "preserve-files guard rejection sends nothing");
            await client.StageRevertGuardedAsync("ses_control", "msg_a", false, Start);
            Check(server.LastBody == "{\"messageID\":\"msg_a\",\"files\":false}", "only the explicit preserve-files choice sends files:false");
            server.OnMutation = _ => Task.FromResult(Server.Json(200, "{\"data\":" + FileStage + "}"));
            await Throws<OpenCodeProtocolException>(() => client.StageRevertGuardedAsync("ses_control", "msg_a", false, Start), "files:false reply cannot claim restored files");
        }

        using (var server = new Server())
        {
            var (gate, coordinator, origin) = Rig(server);
            var result = await coordinator.RevertAsync(origin, Undo(), Guid.NewGuid(), Current,
                chooseFiles: (_, _) => throw new Exception("No-file withdrawal must not open a dialog."));
            Check(result.Status == SessionRevertStatus.Done && Calls(server) == "GET/inbox GET GET/message POST/revert/stage"
                && server.LastBody == "{\"messageID\":\"msg_a\"}" && await Free(gate, origin),
                "complete tail with no snapshot files goes directly, with the same one stage and no confirmation");
        }

        using (var server = new Server())
        {
            var (gate, coordinator, origin) = Rig(server); int choices = 0;
            server.OnRoute = request => !request.RequestUri!.AbsolutePath.EndsWith("/message", StringComparison.Ordinal) ? null
                : Task.FromResult(Server.Json(200, request.RequestUri.Query.Contains("cursor", StringComparison.Ordinal)
                    ? Server.Page(FileAssistant("msg_earlier_step", true, "shared.txt", "before.txt") + "," + Server.User("msg_a", 1, "target"))
                    : Server.Page(FileAssistant("msg_later_step", true, "later.txt", "shared.txt") + "," + Server.User("msg_later_turn", 2, "later"), "older-page")));
            var result = await coordinator.RevertAsync(origin, Undo(), Guid.NewGuid(), Current, chooseFiles: (decision, _) =>
            {
                choices++;
                Check(decision.Knowledge == SessionRevertFileKnowledge.PossibleFiles
                    && decision.Files.SequenceEqual(new[] { "before.txt", "later.txt", "shared.txt" }) && decision.CanKeepFiles,
                    "the candidate union covers every turn/page after the exact target, not only its own turn or a net diff");
                return Task.FromResult(SessionRevertFileChoice.RestoreFiles);
            });
            Check(result.Status == SessionRevertStatus.Done && choices == 1 && Count(server, "/revert/stage") == 1 && await Free(gate, origin)
                && Calls(server) == "GET/inbox GET GET/message GET/message POST/revert/stage", "all-tail confirmation precedes the single stage");
        }

        foreach (var choice in new[] { SessionRevertFileChoice.RestoreFiles, SessionRevertFileChoice.KeepFiles, SessionRevertFileChoice.Cancelled })
        {
            using var server = new Server { History = Server.Page(FileAssistant("msg_step", true, "a.txt") + "," + Server.User("msg_a", 1, "target")) };
            var (gate, coordinator, origin) = Rig(server); int choices = 0;
            var result = await coordinator.RevertAsync(origin, Undo(), Guid.NewGuid(), Current, chooseFiles: (decision, _) =>
            {
                choices++;
                Check(decision.RequiresConfirmation && decision.Choices.Contains(choice), "a real candidate asks with every supported choice");
                Check(server.Mutations == 0, "the file dialog precedes all mutations");
                return Task.FromResult(choice);
            });
            Check(choices == 1 && result.Status == (choice == SessionRevertFileChoice.Cancelled ? SessionRevertStatus.Cancelled : SessionRevertStatus.Done)
                && Count(server, "/revert/stage") == (choice == SessionRevertFileChoice.Cancelled ? 0 : 1) && await Free(gate, origin), "exact file-choice outcome and no retained lock");
            if (choice != SessionRevertFileChoice.Cancelled)
                Check(server.LastBody == (choice == SessionRevertFileChoice.KeepFiles ? "{\"messageID\":\"msg_a\",\"files\":false}" : "{\"messageID\":\"msg_a\"}"),
                    "restore keeps today's wire, preserve sends files:false");
        }

        foreach (var choice in new[] { SessionRevertFileChoice.RestoreFiles, SessionRevertFileChoice.KeepFiles, SessionRevertFileChoice.Cancelled })
        {
            using var server = new Server { Stage = FileStage };
            var (gate, coordinator, origin) = Rig(server);
            var result = await coordinator.RevertAsync(origin, Undo("msg_z"), Guid.NewGuid(), Current, chooseFiles: (decision, _) =>
            {
                Check(decision.Knowledge == SessionRevertFileKnowledge.PossibleFiles && decision.Files.SequenceEqual(new[] { "a.txt" })
                    && !decision.CanKeepFiles && !decision.Choices.Contains(SessionRevertFileChoice.KeepFiles),
                    "previous-stage restored files are candidates; the server cannot preserve them with files:false");
                return Task.FromResult(choice);
            });
            Check(result.Status == (choice == SessionRevertFileChoice.RestoreFiles ? SessionRevertStatus.Done : SessionRevertStatus.Cancelled)
                && server.Mutations == (choice == SessionRevertFileChoice.RestoreFiles ? 1 : 0) && await Free(gate, origin),
                "an unavailable preserve choice is refused locally, never silently changed into restore");
        }

        foreach (var failure in new[] { "state", "page", "malformed", "unknown-type", "missing-target", "cursor-loop", "budget", "unfinished", "timeout" })
        foreach (bool cancel in new[] { false, true })
        {
            using var server = new Server(); var (gate, coordinator, origin) = Rig(server);
            if (failure == "budget") server.CursorBudget = true;
            if (failure == "missing-target") server.History = Server.Page(Server.User("msg_elsewhere", 1, "x"));
            if (failure == "cursor-loop") server.History = Server.Page(Server.User("msg_elsewhere", 1, "x"), "same-cursor");
            if (failure == "unfinished") server.History = Server.Page(FileAssistant("msg_unfinished", false, "a.txt") + "," + Server.User("msg_a", 1, "target"));
            if (failure == "malformed") server.History = "{\"data\":null,\"cursor\":{}}";
            if (failure == "unknown-type") server.History = Server.Page("{\"id\":\"msg_unknown\",\"type\":\"unknown\"}," + Server.User("msg_a", 1, "target"));
            if (failure == "timeout")
            {
                server.Timeout = TimeSpan.FromMilliseconds(100);
                server.OnRoute = request => request.RequestUri!.AbsolutePath.EndsWith("/message", StringComparison.Ordinal) ? DelayMetadata(server) : null;
            }
            if (failure is "state" or "page") server.OnRoute = request => request.RequestUri!.AbsolutePath == (failure == "state" ? "/api/session/ses_control" : "/api/session/ses_control/message")
                ? Task.FromException<HttpResponseMessage>(new HttpRequestException("PRIVATE preview failure")) : null;
            int choices = 0;
            var result = await coordinator.RevertAsync(origin, Undo(), Guid.NewGuid(), Current, chooseFiles: (decision, _) =>
            {
                choices++;
                Check(decision.Knowledge == SessionRevertFileKnowledge.Unknown && decision.Files.IsEmpty
                    && decision.CanKeepFiles == (failure != "state"), "inconclusive pre-read asks without an invented count/list, with fresh previous-stage capability only: " + failure);
                return Task.FromResult(cancel ? SessionRevertFileChoice.Cancelled : SessionRevertFileChoice.RestoreFiles);
            });
            Check(choices == 1 && result.Status == (cancel ? SessionRevertStatus.Cancelled : SessionRevertStatus.Done)
                && server.Mutations == (cancel ? 0 : 1) && await Free(gate, origin), "pre-read failure asks, cancel is inert, confirm still stages: " + failure);
            Check(server.Requests.Count(request => request.Path.EndsWith("/message", StringComparison.Ordinal)) <= OpenCodeSessionControlCoordinator.RevertFilePageBudget,
                "failed metadata never loops or exceeds the four-page budget: " + failure);
        }

        using (var server = new Server { Running = true })
        {
            var (gate, coordinator, origin) = Rig(server);
            var result = await coordinator.RevertAsync(origin, Undo(stopFirst: true), Guid.NewGuid(), Current, chooseFiles: (decision, _) =>
            {
                Check(decision.Knowledge == SessionRevertFileKnowledge.Unknown && server.Mutations == 0, "running preview asks before interrupting");
                return Task.FromResult(SessionRevertFileChoice.Cancelled);
            });
            Check(result.Status == SessionRevertStatus.Cancelled && server.Running && server.Stage is null && server.Mutations == 0 && await Free(gate, origin),
                "cancel running withdrawal does not stop it or change messages/files");
        }
        using (var server = new Server { Running = true })
        {
            var (gate, coordinator, origin) = Rig(server); int choices = 0;
            var result = await coordinator.RevertAsync(origin, Undo(stopIfBusy: true), Guid.NewGuid(), Current, chooseFiles: (decision, _) =>
            {
                choices++;
                Check(decision.Knowledge == SessionRevertFileKnowledge.Unknown && Count(server, "/interrupt") == 0,
                    "409 after an idle no-file preview asks on the newly known run before stopping it");
                return Task.FromResult(SessionRevertFileChoice.Cancelled);
            });
            Check(result.Status == SessionRevertStatus.Cancelled && choices == 1 && server.Running && Count(server, "/revert/stage") == 1
                && Count(server, "/interrupt") == 0 && await Free(gate, origin), "a verified refused stage is not a file effect; cancellation sends no stop or second stage");
        }

        foreach (var changed in new[] { "stage-files", "state-read-fails" })
        {
            using var server = new Server { History = Server.Page(FileAssistant("msg_step", true, "a.txt") + "," + Server.User("msg_a", 1, "target")) };
            var (gate, coordinator, origin) = Rig(server);
            var result = await coordinator.RevertAsync(origin, Undo(), Guid.NewGuid(), Current, chooseFiles: (_, _) =>
            {
                if (changed == "stage-files") server.Stage = FileStage;
                else server.OnRoute = request => request.RequestUri!.AbsolutePath == "/api/session/ses_control"
                    ? Task.FromException<HttpResponseMessage>(new HttpRequestException("PRIVATE preserve check")) : null;
                return Task.FromResult(SessionRevertFileChoice.KeepFiles);
            });
            Check(result.Status == SessionRevertStatus.NotDone && result.Cause == SessionRevertCause.CannotKeepFiles && server.Mutations == 0 && await Free(gate, origin),
                "preserve choice is rechecked under the same lease and cannot fall back to restoring files: " + changed);
        }

        foreach (var loss in new[] { "cancel", "owner", "source" })
        {
            using var server = new Server { History = Server.Page(FileAssistant("msg_step", true, "a.txt") + "," + Server.User("msg_a", 1, "target")) };
            var (gate, coordinator, origin) = Rig(server); using var cancellation = new CancellationTokenSource(); bool owner = true;
            var result = await coordinator.RevertAsync(origin, Undo(), Guid.NewGuid(), _ => owner, cancellation.Token, (_, _) =>
            {
                if (loss == "cancel") cancellation.Cancel();
                else if (loss == "owner") owner = false;
                else origin.Source.Revoke();
                return Task.FromResult(SessionRevertFileChoice.RestoreFiles);
            });
            Check(result.Status == SessionRevertStatus.OriginLost && server.Mutations == 0 && await Free(gate, origin), "late confirm cannot stage after cancellation/owner/source loss: " + loss);
        }

        using (var server = new Server { History = Server.Page(FileAssistant("msg_step", true, "a.txt") + "," + Server.User("msg_a", 1, "target")) })
        {
            var (gate, coordinator, origin) = Rig(server);
            Check((await coordinator.RevertAsync(origin, Undo(), Guid.NewGuid(), Current)).Status == SessionRevertStatus.Cancelled
                && server.Mutations == 0 && await Free(gate, origin), "a missing choice host does not imply consent");
        }
        using (var server = new Server { Stage = FileStage })
        {
            var (_, coordinator, origin) = Rig(server);
            var result = await coordinator.RevertAsync(origin, Redo, Guid.NewGuid(), Current,
                chooseFiles: (_, _) => throw new Exception("Redo must not ask."));
            Check(result.Status == SessionRevertStatus.Done && Calls(server) == "DELETE/revert", "恢复 bypasses metadata and dialog even for files");
        }

        foreach (bool readFails in new[] { false, true })
        {
            using var server = new Server { History = Server.Page(FileAssistant("msg_step", true, "a.txt") + "," + Server.User("msg_a", 1, "target")) };
            var (gate, coordinator, origin) = Rig(server); bool offline = false;
            server.OnRoute = request => offline && request.RequestUri!.AbsolutePath == "/api/session/ses_control"
                ? Task.FromException<HttpResponseMessage>(new HttpRequestException("PRIVATE settlement")) : null;
            server.OnMutation = _ => { server.Stage = PlainStage; offline = readFails; return Task.FromException<HttpResponseMessage>(new HttpRequestException("PRIVATE reply")); };
            var result = await coordinator.RevertAsync(origin, Undo(), Guid.NewGuid(), Current, chooseFiles: (_, _) => Task.FromResult(SessionRevertFileChoice.KeepFiles));
            Check(result.Status == (readFails ? SessionRevertStatus.Unknown : SessionRevertStatus.Done) && Count(server, "/revert/stage") == 1,
                "lost preserve reply is settled or retained, never resent");
            if (readFails)
            {
                offline = false; server.OnMutation = null;
                var settled = await coordinator.SettleRetainedRevertAsync(server.Origin(), Current);
                Check(settled?.Result.Status == SessionRevertStatus.Done && await Free(gate, origin) && Count(server, "/revert/stage") == 1,
                    "retained files:false fingerprint is settled by one current-state read without replay");
            }
        }
    }

    private static async Task<HttpResponseMessage> DelayMetadata(Server server)
    {
        await Task.Delay(Timeout.Infinite, server.RequestToken);
        return Server.Json(200, Server.Page(""));
    }
}
