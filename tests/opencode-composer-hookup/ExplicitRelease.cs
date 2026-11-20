using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;

internal static class ExplicitPageReleaseTests
{
    private static HttpResponseMessage State(bool stage) => Program.Json("{\"data\":{\"id\":\"ses_test\",\"projectID\":\"p\",\"cost\":0,\"tokens\":{},\"time\":{\"created\":1,\"updated\":3},\"location\":{\"directory\":\"/synthetic\"}"
        + (stage ? ",\"revert\":{\"messageID\":\"msg_stage\"}" : "") + "}}");

    internal static async Task Run()
    {
        foreach (var operationKind in new[] { "command", "background" })
        foreach (var reply in new[] { "lost", "malformed", "500" })
        foreach (var failRead in new[] { false, true })
        {
            using var f = new Program.Fixture(); f.Page.Text("keep draft");
            if (operationKind == "command") await f.Page.Command("args");
            var unreadable = failRead;
            f.Http.NoStagePreflight = false;
            f.Http.Respond = (r, _) =>
            {
                if (r.Method == HttpMethod.Post)
                    return reply == "lost" ? throw new HttpRequestException("lost") : Task.FromResult(new HttpResponseMessage(reply == "500" ? HttpStatusCode.InternalServerError : HttpStatusCode.OK));
                if (r.RequestUri!.AbsolutePath == "/api/command") return Task.FromResult(Program.Json("{\"data\":[{\"name\":\"review\",\"description\":\"Review\"}]}"));
                return Task.FromResult(f.Http.Posts != 0 && unreadable ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : State(false));
            };
            if (operationKind == "command") await f.Page.Send(); else await f.Page.BackgroundDirect();
            using (var lease = await f.Lease()) Program.Check(lease.GetRetainedOperation() is not null, "telling session read never automatically proves command/background callback");
            Program.Check(f.Http.Posts == 1 && f.Page.Snapshot.HasDraft && (f.Page.OperationRelease is not null) == !failRead, "lost/malformed/500 command/background retains draft and offers release only after successful read");
            if (failRead)
            {
                f.Page.TouchHistory(); await f.Page.OperationSettlement!;
                Program.Check(f.Page.OperationRelease is null && f.Http.Posts == 1, "failed automatic read never releases or sends");
                unreadable = false; f.Page.TouchHistory(); await f.Page.OperationSettlement!;
                Program.Check(f.Page.OperationRelease is not null && f.Http.Posts == 1, "later automatic successful read enables release without confirming effect or repeating mutation");
            }
            var before = f.Http.Calls.Count;
            await f.Page.OperationRelease!();
            using (var lease = await f.Lease()) Program.Check(lease.GetRetainedOperation() is not null, "cancelled explicit release remains protected");
            Program.Check(f.Page.ReleaseConfirmations == 1 && f.Http.Calls.Skip(before).SequenceEqual(new[] { "GET /api/session/ses_test" }) && f.Page.Snapshot.HasDraft,
                "release rereads current session under its lease, cancel keeps draft and protection");
            f.Page.ReleaseConfirmed = true; before = f.Http.Calls.Count;
            await f.Page.OperationRelease!();
            using (var lease = await f.Lease()) Program.Check(lease.GetRetainedOperation() is null, "explicit risk confirmation releases exact command/background");
            Program.Check(f.Http.Posts == 1 && f.Http.Calls.Skip(before).SequenceEqual(new[] { "GET /api/session/ses_test" }) && f.Page.Snapshot.HasDraft
                && f.Page.Messages.Last().StartsWith("已解除保护", StringComparison.Ordinal), "explicit unknown release never claims success or clears draft or resends");
        }
        foreach (var kind in new[] { SessionControlKind.RevertContinuation, SessionControlKind.ApplySessionPreset, SessionControlKind.ClearEncryptedContents })
        foreach (var stage in new[] { false, true })
        {
            using var f = new Program.Fixture(); f.Page.Text("preserve");
            f.Http.NoStagePreflight = false; f.Http.Respond = (_, _) => Task.FromResult(State(stage));
            using (var lease = await f.Lease())
            {
                var id = Guid.NewGuid();
                if (kind == SessionControlKind.RevertContinuation)
                { lease.BeginComposerContinuation(id, ComposerSubmissionKind.Command, new string('A', 64)); lease.CompleteComposerContinuation(id, NotificationInteractionStatus.OutcomeUnknown, NotificationInteractionStatus.OutcomeUnknown); }
                else { lease.BeginSessionControl(id, kind, new string('A', 64)); lease.CompleteSessionControl(id, NotificationInteractionStatus.OutcomeUnknown); }
            }
            f.Page.TouchHistory(); await f.Page.OperationSettlement!;
            Program.Check(f.Page.OperationRelease is not null && f.Http.Posts == 0 && f.Page.Snapshot.HasDraft, "later page reads command stage/plugin unknown without success inference");
            f.Page.ReleaseConfirmed = true; await f.Page.OperationRelease!();
            Program.Check(f.Page.Snapshot.HasDraft && f.Http.Posts == 0 && f.Page.Messages.Last().Contains("仍不知道", StringComparison.Ordinal), "plugin/continuation release states unknown, no counters/effect or draft loss invented");
        }
        foreach (var end in new[] { "release", "failed-fresh-read", "found", "navigate", "revoke" })
        {
            using var f = new Program.Fixture(); f.Page.Text("uncertain message"); await f.Page.File();
            var mode = "absent"; string? id = null, text = null;
            f.Http.NoStagePreflight = false;
            f.Http.Respond = (r, _) =>
            {
                if (r.Method == HttpMethod.Post)
                { using var body = JsonDocument.Parse(f.Http.Body!); id = body.RootElement.GetProperty("id").GetString(); text = body.RootElement.GetProperty("text").GetString(); throw new HttpRequestException("lost"); }
                if (r.RequestUri!.AbsolutePath.EndsWith("/inbox", StringComparison.Ordinal)) return Task.FromResult(mode == "failed-fresh-read" ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                    : mode == "found" ? Program.Json(JsonSerializer.Serialize(new { data = new[] { new { id, sessionID = "ses_test", type = "user", delivery = "steer", time = new { created = 1 }, payload = new { text } } } })) : Program.Json("{\"data\":[]}"));
                if (r.RequestUri.AbsolutePath.Contains("/message/", StringComparison.Ordinal)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent(JsonSerializer.Serialize(new {
                    _tag = "MessageNotFoundError", message = "missing", sessionID = "ses_test", messageID = id })) });
                return Task.FromResult(State(false));
            };
            await f.Page.Send(); Program.Check(f.Page.OperationRelease is not null, "prompt absent plus fresh session exposes third explicit choice");
            mode = end; f.Page.ReleaseConfirmed = true;
            if (end == "navigate") f.Page.OnReleaseConfirmation = () => f.Page.Switch("ses_other");
            if (end == "revoke") f.Page.OnReleaseConfirmation = f.Source.Revoke;
            await f.Page.OperationRelease!();
            using (var lease = await f.Lease()) Program.Check((lease.GetRetainedOperation() is null) == (end is "release" or "found"), "failed read/stale owner/revocation cannot release uncertain prompt");
            Program.Check(f.Http.Posts == 1 && (end != "found" || !f.Page.Snapshot.HasDraft), "fresh release review sends nothing; found admission clears exact token instead");
            if (end == "release") Program.Check(f.Page.Snapshot.HasDraft && f.Page.ReleaseRiskText!.Contains("撤回变成最终结果", StringComparison.Ordinal), "explicit unconfirmed release keeps draft and names late-message/new-revert loss");
        }
        Console.WriteLine("PASS actual-page unknown release: command/background lost reply, failed/later read, cancel/confirm, current continuation/plugin read, prompt absent/found/read-fail/owner/revocation, no replay or draft loss.");
    }
}

namespace FluentCode.Pages
{
    public sealed partial class OpenCodePage
    {
        private string? _backgroundAttempt;
        private bool IsCurrentBackgroundTarget(MessageHistoryRead read, string id, OpenCodeContentPart part) => IsCurrentMessageHistoryRead(read);
        internal Task BackgroundDirect() => BackgroundForegroundToolsAsync(CaptureMessageHistoryRead(_client!, _selectedSessionId!), "msg_tool", new OpenCodeContentPart { Id = "part_tool" });
    }
}
