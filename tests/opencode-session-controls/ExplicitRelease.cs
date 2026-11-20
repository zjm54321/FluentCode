using System;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;

internal static class ExplicitReleaseTests
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

    internal static async Task Run()
    {
        foreach (var kind in new[] { "command", "paired-command", "acknowledged-command", "background", "preset", "clear" })
        foreach (var observation in new[] { "no-stage", "stage", "failed" })
        {
            using var server = new Server(); using var client = server.Client(); var origin = server.Origin();
            server.Stage = observation == "stage" ? "{\"messageID\":\"msg_stage\"}" : null;
            var failed = observation == "failed";
            server.OnRoute = r => failed && r.RequestUri!.AbsolutePath == "/api/session/ses_control" ? Task.FromResult(Server.Json(500, "{}")) : null;
            var gate = new OpenCodeInteractionGate(); using var lease = await gate.EnterAsync(origin.Source.Identity, origin.SessionId);
            var id = Guid.NewGuid(); var fingerprint = new string('A', 64);
            if (kind == "command")
            { lease.BeginComposerSubmission(id, ComposerSubmissionKind.Command); lease.CompleteComposerSubmission(id, NotificationInteractionStatus.OutcomeUnknown); }
            else if (kind.EndsWith("command", StringComparison.Ordinal))
            {
                lease.BeginComposerContinuation(id, ComposerSubmissionKind.Command, fingerprint);
                lease.CompleteComposerContinuation(id, kind == "acknowledged-command" ? NotificationInteractionStatus.Succeeded : NotificationInteractionStatus.OutcomeUnknown,
                    NotificationInteractionStatus.OutcomeUnknown);
            }
            else
            {
                lease.BeginSessionControl(id, kind == "background" ? SessionControlKind.Background : kind == "preset" ? SessionControlKind.ApplySessionPreset : SessionControlKind.ClearEncryptedContents, fingerprint);
                lease.CompleteSessionControl(id, NotificationInteractionStatus.OutcomeUnknown);
            }
            if (kind is not ("preset" or "clear"))
            { lease.BeginMutation("frm_beside", NotificationNavigationKind.Form); lease.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown); }
            var operation = lease.GetRetainedOperation()!;
            var read = await OpenCodeOperationRecovery.ReadAndResolveAsync(lease, client, origin.Source.Identity, origin.SessionId, operation);
            Check(read.Status == (failed ? OpenCodeOperationRecoveryStatus.ReadFailed : OpenCodeOperationRecoveryStatus.ReleaseAvailable)
                && lease.GetRetainedOperation() == operation && server.Requests.Count == 1 && server.Mutations == 0,
                "current stage yes/no is never proof of this command/background/plugin effect; failed read retains too: " + kind + "/" + observation);
            failed = false; var before = server.Requests.Count;
            var wrong = new RetainedSessionOperation(null, new(id, SessionControlKind.Interrupt, fingerprint));
            Check((await OpenCodeOperationRecovery.ReadForExplicitReleaseAsync(lease, client, origin.Source.Identity, origin.SessionId, wrong)).Read is null
                && server.Requests.Count == before && lease.GetRetainedOperation() == operation, "wrong-kind release request causes no read or release");
            using var revocation = new CancellationTokenSource();
            var review = await OpenCodeOperationRecovery.ReadForExplicitReleaseAsync(lease, client, origin.Source.Identity, origin.SessionId, operation, revocation.Token);
            Check(review.Read is not null && lease.GetRetainedOperation() == operation, "fresh read only enables explicit choice");
            using (var foreign = await gate.EnterAsync("foreign-endpoint", origin.SessionId))
                Check(!OpenCodeOperationRecovery.TryReleaseUnknown(foreign, review.Read!), "proof cannot move to another lease/scope");
            revocation.Cancel();
            Check(!OpenCodeOperationRecovery.TryReleaseUnknown(lease, review.Read!) && lease.GetRetainedOperation() == operation, "source revocation cancels release proof, never unlocks");
            review = await OpenCodeOperationRecovery.ReadForExplicitReleaseAsync(lease, client, origin.Source.Identity, origin.SessionId, operation);
            Check(OpenCodeOperationRecovery.TryReleaseUnknown(lease, review.Read!) && !OpenCodeOperationRecovery.TryReleaseUnknown(lease, review.Read!)
                && lease.GetRetainedOperation() is null && server.Mutations == 0, "explicit fresh-read release is exact/single-use, never success or replay");
            if (kind is not ("preset" or "clear"))
                Check(lease.GetProtectionStatus("frm_beside", NotificationNavigationKind.Form) == NotificationInteractionStatus.OutcomeUnknown, "foreign Form unknown remains protected");
            origin.Source.Revoke();
        }
        foreach (var observation in new[] { "absent", "session-failed", "found" })
        {
            using var server = new Server(); using var client = server.Client(); var origin = server.Origin();
            var gate = new OpenCodeInteractionGate(); using var lease = await gate.EnterAsync(origin.Source.Identity, origin.SessionId);
            var prompt = await client.PreparePromptAsync(origin.SessionId, "exact", null, default);
            var identity = new PromptSubmissionIdentity(prompt.Id, prompt.PayloadFingerprint) { TextFingerprint = prompt.TextFingerprint };
            var id = Guid.NewGuid(); lease.BeginComposerContinuation(id, ComposerSubmissionKind.Prompt, new string('B', 64), identity);
            lease.CompleteComposerContinuation(id, NotificationInteractionStatus.OutcomeUnknown, NotificationInteractionStatus.OutcomeUnknown);
            server.OnRoute = r => r.RequestUri!.AbsolutePath.EndsWith("/inbox", StringComparison.Ordinal) ? Task.FromResult(Server.Json(200,
                observation == "found" ? "{\"data\":[{\"id\":\"" + prompt.Id + "\",\"sessionID\":\"ses_control\",\"type\":\"user\",\"delivery\":\"steer\",\"time\":{\"created\":1},\"payload\":{\"text\":\"exact\"}}]}" : "{\"data\":[]}"))
                : r.RequestUri.AbsolutePath.Contains("/message/", StringComparison.Ordinal) ? Task.FromResult(Server.Json(404,
                    "{\"_tag\":\"MessageNotFoundError\",\"message\":\"missing\",\"sessionID\":\"ses_control\",\"messageID\":\"" + prompt.Id + "\"}"))
                : observation == "session-failed" ? Task.FromResult(Server.Json(500, "{}")) : null;
            var operation = lease.GetRetainedOperation()!;
            var review = await OpenCodeOperationRecovery.ReadForExplicitReleaseAsync(lease, client, origin.Source.Identity, origin.SessionId, operation);
            Check((review.Read is not null) == (observation == "absent") && server.Mutations == 0, "prompt explicit release needs absent inbox/history plus fresh readable session");
            if (observation == "found") Check(review.Observation.Status == OpenCodeOperationRecoveryStatus.Matched && lease.GetRetainedOperation() is null, "newly found ID settles instead of offering unknown release");
            else Check(lease.GetRetainedOperation() == operation, "fresh absent read or failed session read never auto-releases prompt");
            if (review.Read is not null)
            {
                Check(FluentCode.Pages.OpenCode.OpenCodeOperationRecoveryCopy.ReleaseRisk(operation).Contains("撤回变成最终结果", StringComparison.Ordinal), "release names late-message/new-revert loss risk");
                Check(OpenCodeOperationRecovery.TryReleaseUnknown(lease, review.Read), "only explicit absent-prompt confirmation clears exact pair");
            }
            origin.Source.Revoke();
        }
        Console.WriteLine("PASS explicit release: telling vs untelling reads, command/continuation/background/plugins, current revert, failed/later reads, exact single-use/source-bound proof, absent-prompt risk and foreign-kind isolation.");
    }
}
