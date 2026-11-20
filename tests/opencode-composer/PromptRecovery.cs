using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;

internal static partial class Program
{
    private static async Task PromptRecovery()
    {
        var entropy = Enumerable.Range(0, 14).Select(i => (byte)i).ToArray();
        Check(OpenCodeMessageId.Format(0x123, 1, entropy) == "msg_0000001230010123456789ABCD", "exact server timestamp/counter and modulo62 vector");
        Check(OpenCodeMessageId.Format(1L << 40, 1, entropy) == "msg_0000000000010123456789ABCD", "server timestamp fragment wraps to low48 bits");
        var generated = Enumerable.Range(0, 100).Select(_ => OpenCodeMessageId.Create()).ToArray();
        Check(generated.Distinct().Count() == 100 && generated.All(id => Regex.IsMatch(id, "^msg_[0-9a-f]{12}[0-9A-Za-z]{14}$")), "client IDs reproduce server shape and unique crypto suffix; no client ID ordering");

        using (var f = new Fixture())
        {
            var a = OpenCodeAttachment.Encode(new[] { new OpenCodeAttachmentDraft("a.txt", null, new byte[] { 1 }) });
            var b = OpenCodeAttachment.Encode(new[] { new OpenCodeAttachmentDraft("b.txt", null, new byte[] { 2 }) });
            var files = a.Concat(b).ToArray();
            const string text = "@explorer @review body";
            var contexts = new[] { new OpenCodePromptContext("explorer", false, 0), new OpenCodePromptContext("review", true, 10) };
            var original = await f.Client.PreparePromptAsync("ses_test", text, files, default, "queue", contexts);
            var same = await f.Client.PreparePromptAsync("ses_test", text, files, default, "queue", contexts);
            Check(original.Id != same.Id && original.PayloadFingerprint == same.PayloadFingerprint
                && original.WithId(original.Id).Body.SequenceEqual(original.Body), "id is excluded from exact byte-content identity, explicit same ID reproduces exact body");
            var differences = new[]
            {
                await f.Client.PreparePromptAsync("ses_test", text + "x", files, default, "queue", contexts),
                await f.Client.PreparePromptAsync("ses_test", text, files.Reverse().ToArray(), default, "queue", contexts),
                await f.Client.PreparePromptAsync("ses_test", text, a, default, "queue", contexts),
                await f.Client.PreparePromptAsync("ses_test", text, files, default, "steer", contexts),
                await f.Client.PreparePromptAsync("ses_test", text, files, default, "queue", contexts.Take(1).ToArray()),
                await f.Client.PreparePromptAsync("ses_other", text, files, default, "queue", contexts),
            };
            using var other = new OpenCodeClient(f.Http, new() { BaseUrl = "https://other.invalid" }, true);
            Check(differences.All(p => p.PayloadFingerprint != original.PayloadFingerprint)
                && (await other.PreparePromptAsync("ses_test", text, files, default, "queue", contexts)).PayloadFingerprint != original.PayloadFingerprint,
                "text/files/order/agents/skills/delivery/session/endpoint changes cannot reuse a protected prompt ID");
            foreach (var fault in new[] { "id", "text" })
            {
                f.Handler.Send = (_, _) => Task.FromResult(Json(JsonSerializer.Serialize(new { data = new {
                    id = fault == "id" ? "msg_wrong" : original.Id, sessionID = "ses_test", type = "user",
                    payload = new { text = fault == "text" ? "wrong text" : text } } })));
                try { await f.Client.SendPreparedPromptGuardedAsync(original, send => { send(); return true; }, default); throw new InvalidOperationException("Expected mismatched receipt fault."); }
                catch (OpenCodeProtocolException) { Check(true, "mismatched receipt " + fault + " never counts as acceptance"); }
            }
        }

        foreach (var staged in new[] { false, true })
        foreach (var loss in new[] { "lost", "malformed", "server-error" })
        foreach (var observed in new[] { "inbox", "history", "absent", "failed" })
        {
            using var f = new Fixture(); f.Text("same content"); await f.File();
            var mode = observed; string? id = null, text = null;
            f.Handler.ReadState = (_, _) => Task.FromResult(ControlState(stage: staged && f.Handler.Posts == 0 ? "msg_stage" : null));
            f.Handler.Send = (request, _) =>
            {
                if (request.Method == HttpMethod.Post)
                {
                    using var body = JsonDocument.Parse(f.Handler.LastBody!);
                    id = body.RootElement.GetProperty("id").GetString(); text = body.RootElement.GetProperty("text").GetString();
                    return loss == "lost" ? throw new HttpRequestException("synthetic lost reply")
                        : Task.FromResult(loss == "malformed" ? Json("{\"data\":{}}") : new HttpResponseMessage(HttpStatusCode.InternalServerError));
                }
                if (request.RequestUri!.AbsolutePath.EndsWith("/inbox", StringComparison.Ordinal))
                    return Task.FromResult(mode == "failed" ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                        : mode == "inbox" ? Json(JsonSerializer.Serialize(new { data = new[] { new {
                            id, sessionID = "ses_test", type = "user", time = new { created = 1 }, delivery = "steer", payload = new { text } } } })) : Json("{\"data\":[]}"));
                return Task.FromResult(mode == "history" ? Json(JsonSerializer.Serialize(new { data = new { id, type = "user", text, time = new { created = 1 } } }))
                    : MissingPrompt("ses_test", id!));
            };
            var context = f.Context();
            if (staged)
            {
                var question = await Question(f, context);
                context = context with { Consent = question.ConsentToUse };
            }
            var result = await f.Core.SubmitAsync(context);
            var found = observed is "inbox" or "history";
            Check((result is OpenCodeComposerSubmitOutcome.PromptAccepted) == found
                && result.Recovery?.Status == (found ? OpenCodeOperationRecoveryStatus.Matched
                    : observed == "absent" ? OpenCodeOperationRecoveryStatus.Unconfirmed : OpenCodeOperationRecoveryStatus.ReadFailed),
                "protected prompt reply " + loss + " lookup " + observed + " staged=" + staged);
            Check(f.Handler.Posts == 1 && f.Core.Snapshot.HasDraft == !found && (await f.Protection() is null) == found,
                "found clears exact unchanged draft/protection, absent/failure never unlock or resend");
            var reads = f.Handler.Paths.Where(p => p.Contains("/inbox", StringComparison.Ordinal) || p.Contains("/message/", StringComparison.Ordinal)).ToArray();
            Check(reads.Length == (observed is "inbox" or "failed" ? 1 : 2) && reads[0].EndsWith("/inbox", StringComparison.Ordinal), "one lookup, inbox FIRST then exact history only when absent");
            if (found) continue;
            RetainedSessionOperation retained;
            using (var lease = await f.Gate.EnterAsync(f.Source.Identity, "ses_test"))
            {
                retained = lease.GetRetainedOperation()!;
                Check(!lease.CanControlSession() && !lease.CanSubmitComposer(), "unconfirmed send protects revert/model/other send and command");
                lease.BeginMutation("frm_beside_prompt", NotificationNavigationKind.Form); lease.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown);
            }
            mode = "inbox";
            OpenCodeOperationRecoveryResult later;
            using (var lease = await f.Gate.EnterAsync(f.Source.Identity, "ses_test"))
            {
                later = await OpenCodeOperationRecovery.ReadAndResolveAsync(lease, f.Client, f.Source.Identity, "ses_test", retained);
                Check(!later.ProtectionRetained && lease.GetRetainedOperation() is null
                    && lease.GetProtectionStatus("frm_beside_prompt", NotificationNavigationKind.Form) == NotificationInteractionStatus.OutcomeUnknown,
                    "later read releases exact prompt/paired slots and leaves another kind unknown untouched");
            }
            await f.Core.FinalizeReadPromptAsync(f.Binding, later, (_, finalize, _) => { finalize(); return Task.CompletedTask; }, default);
            Check(!f.Core.Snapshot.HasDraft && f.Handler.Posts == 1, "later authoritative read clears exact submitted token, never posts");
        }

        foreach (var changed in new[] { "none", "text", "file", "delivery" })
        {
            using var f = new Fixture(); f.Text("retry content"); await f.File();
            string? firstBody = null;
            f.Handler.Send = (r, _) =>
            {
                if (r.Method == HttpMethod.Post) { firstBody = f.Handler.LastBody; throw new HttpRequestException("lost"); }
                return Task.FromResult(r.RequestUri!.AbsolutePath.EndsWith("/inbox", StringComparison.Ordinal) ? Json("{\"data\":[]}")
                    : MissingPrompt("ses_test", JsonDocument.Parse(firstBody!).RootElement.GetProperty("id").GetString()!));
            };
            _ = await f.SubmitAsync(f.Core.Snapshot.Token, () => true);
            RetainedSessionOperation retained;
            using (var lease = await f.Gate.EnterAsync(f.Source.Identity, "ses_test")) retained = lease.GetRetainedOperation()!;
            if (changed == "text") f.Text("changed");
            if (changed == "file") await f.File("second.txt");
            var context = f.Context() with { ResendOperation = retained };
            if (changed == "delivery") context = context with { Basis = f.Core.CaptureDraft(f.Core.Snapshot.Token, "queue")! };
            f.Handler.Send = (_, _) => Task.FromResult(Json(Receipt));
            var resent = await f.Core.SubmitAsync(context);
            Check(changed == "none" ? resent is OpenCodeComposerSubmitOutcome.PromptAccepted && f.Handler.Posts == 2 && f.Handler.LastBody == firstBody
                : resent is OpenCodeComposerSubmitOutcome.NotStarted && f.Handler.Posts == 1 && f.Core.Snapshot.HasDraft,
                "ONLY explicit unchanged byte-for-byte content resends same id: " + changed);
        }

        using (var f = new Fixture())
        {
            f.Text("edited during read"); await f.File();
            string? id = null, text = null;
            f.Handler.Send = (r, _) =>
            {
                if (r.Method == HttpMethod.Post)
                {
                    using var body = JsonDocument.Parse(f.Handler.LastBody!); id = body.RootElement.GetProperty("id").GetString(); text = body.RootElement.GetProperty("text").GetString();
                    f.Text("new draft"); throw new HttpRequestException("lost");
                }
                return Task.FromResult(Json(JsonSerializer.Serialize(new { data = new[] { new { id, sessionID = "ses_test", type = "user",
                    delivery = "steer", time = new { created = 1 }, payload = new { text } } } })));
            };
            var result = await f.SubmitAsync(f.Core.Snapshot.Token, () => true);
            Check(result is OpenCodeComposerSubmitOutcome.PromptAccepted && f.Core.Snapshot.Text == "new draft" && await f.Protection() is null,
                "found admission releases exact operation but never clears an edited draft token");
        }
        foreach (var currentStage in new[] { "none", "present", "unreadable" })
        {
            using var f = new Fixture(); f.Text("stage evidence"); await f.File();
            string? id = null, text = null;
            f.Handler.ReadState = (_, _) => Task.FromResult(f.Handler.Posts == 0 ? ControlState(stage: "msg_stage")
                : currentStage == "unreadable" ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                    : ControlState(stage: currentStage == "present" ? "msg_stage" : null));
            f.Handler.Send = (r, _) =>
            {
                if (r.Method == HttpMethod.Post)
                {
                    using var body = JsonDocument.Parse(f.Handler.LastBody!); id = body.RootElement.GetProperty("id").GetString(); text = body.RootElement.GetProperty("text").GetString();
                    throw new HttpRequestException("lost");
                }
                return Task.FromResult(Json(JsonSerializer.Serialize(new { data = new[] { new { id, sessionID = "ses_test", type = "user",
                    delivery = "steer", time = new { created = 1 }, payload = new { text } } } })));
            };
            var context = f.Context(); var question = await Question(f, context);
            var result = await f.Core.SubmitAsync(context with { Consent = question.ConsentToUse });
            Check(result is OpenCodeComposerSubmitOutcome.PromptAccepted && result.Recovery!.RevertReadSucceeded == (currentStage != "unreadable")
                && result.Effects!.Revert == (currentStage == "none" ? OpenCodeComposerRevertEvidence.StagedPromptAccepted
                    : currentStage == "present" ? OpenCodeComposerRevertEvidence.StageStillPresent : OpenCodeComposerRevertEvidence.Unresolved),
                "read current revert separately from found prompt; never blindly call an unread/remaining stage committed: " + currentStage);
            using var lease = await f.Gate.EnterAsync(f.Source.Identity, "ses_test");
            Check(lease.GetRetainedOperation() is null && f.Handler.Posts == 1, "found ID releases exact paired operation even when separate current-revert read is unavailable");
        }
        foreach (var error in new[] { "gateway", "foreign-session", "foreign-message" })
        {
            using var f = new Fixture();
            var request = await f.Client.PreparePromptAsync("ses_test", "exact", null, default);
            var identity = new PromptSubmissionIdentity(request.Id, request.PayloadFingerprint) { TextFingerprint = request.TextFingerprint };
            using var lease = await f.Gate.EnterAsync(f.Source.Identity, "ses_test");
            var id = Guid.NewGuid(); lease.BeginComposerSubmission(id, ComposerSubmissionKind.Prompt, identity);
            lease.CompleteComposerSubmission(id, NotificationInteractionStatus.OutcomeUnknown);
            var retained = lease.GetRetainedOperation()!;
            f.Handler.Send = (r, _) => Task.FromResult(r.RequestUri!.AbsolutePath.EndsWith("/inbox", StringComparison.Ordinal) ? Json("{\"data\":[]}")
                : error == "gateway" ? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("gateway") }
                    : MissingPrompt(error == "foreign-session" ? "ses_other" : "ses_test", error == "foreign-message" ? "msg_other" : request.Id));
            var result = await OpenCodeOperationRecovery.ReadAndResolveAsync(lease, f.Client, f.Source.Identity, "ses_test", retained);
            Check(result.Status == OpenCodeOperationRecoveryStatus.ReadFailed && lease.GetRetainedOperation() == retained, "only exact tagged session+message 404 is absence: " + error);
            var calls = f.Handler.Paths.Count;
            var foreign = new RetainedSessionOperation(null, new(id, SessionControlKind.Interrupt, new string('B', 64)));
            Check((await OpenCodeOperationRecovery.ReadAndResolveAsync(lease, f.Client, f.Source.Identity, "ses_test", foreign)).Status == OpenCodeOperationRecoveryStatus.NotApplicable
                && calls == f.Handler.Paths.Count && lease.GetRetainedOperation() == retained, "wrong-kind snapshot causes zero read and zero release");
        }
        Console.WriteLine("PASS prompt recovery: exact IDs/content/echo, inbox-first exact history, absent retention, later read, explicit same-id resend, current revert, exact 404, edited draft and foreign-kind preservation.");
    }

    private static HttpResponseMessage MissingPrompt(string session, string id)
        => new(HttpStatusCode.NotFound) { Content = new System.Net.Http.StringContent(JsonSerializer.Serialize(new {
            _tag = "MessageNotFoundError", message = "missing", sessionID = session, messageID = id })) };
}
