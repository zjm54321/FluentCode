using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using FluentCode.Services.Notifications;

internal static class PromptRecoveryTests
{
    internal static async Task Run()
    {
        foreach (var enhanced in new[] { false, true })
        foreach (var observation in new[] { "inbox", "history", "absent", "failed" })
        {
            using var f = new Program.Fixture(); f.Page.Text("original text"); if (enhanced) await f.Page.File();
            var mode = observation; string? id = null, text = null;
            f.Http.Respond = (r, _) =>
            {
                if (r.Method == HttpMethod.Post)
                {
                    using var body = JsonDocument.Parse(f.Http.Body!); id = body.RootElement.GetProperty("id").GetString(); text = body.RootElement.GetProperty("text").GetString();
                    throw new HttpRequestException("lost reply");
                }
                if (r.RequestUri!.AbsolutePath.EndsWith("/inbox", StringComparison.Ordinal))
                    return Task.FromResult(mode == "failed" ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                        : mode == "inbox" ? Program.Json(JsonSerializer.Serialize(new { data = new[] { new { id, sessionID = "ses_test", type = "user",
                            delivery = "steer", time = new { created = 1 }, payload = new { text } } } })) : Program.Json("{\"data\":[]}"));
                return Task.FromResult(mode == "history" ? Program.Json(JsonSerializer.Serialize(new { data = new { id, type = "user", text, time = new { created = 1 } } }))
                    : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent(JsonSerializer.Serialize(new {
                        _tag = "MessageNotFoundError", message = "missing", sessionID = "ses_test", messageID = id })) });
            };
            await f.Page.Send();
            var found = observation is "inbox" or "history";
            using (var lease = await f.Lease())
                Program.Check((lease.GetRetainedOperation() is not null) == (enhanced && !found), "only enhanced unconfirmed sends retain a shared lock; plaintext never installs one");
            Program.Check(f.Http.Posts == 1 && f.Page.Snapshot.HasDraft == !found && id is { Length: 30 }, "actual page sends client id once and found read clears exact draft");
            Program.Check(f.Page.Messages.Any(m => m.StartsWith(found ? "已发出" : observation == "absent" ? "未确认发出" : "不知道有没有发出", StringComparison.Ordinal)),
                "plain/enhanced send notice says found/unconfirmed/read-failed truth");
            if (found) continue;
            Program.Check(f.Page.OperationReread is not null, "both protected and no-lock plaintext offer a read");
            var start = f.Http.Calls.Count; mode = "inbox";
            f.Page.TouchHistory(); await f.Page.OperationSettlement!;
            Program.Check(f.Http.Posts == 1 && !f.Page.Snapshot.HasDraft && f.Http.Calls.Skip(start).SequenceEqual(new[] { "GET /api/session/ses_test/inbox" }),
                "next message-history read settles pending send with one read, not a resend");
            using (var lease = await f.Lease()) Program.Check(lease.GetRetainedOperation() is null, "matching later send read releases exact operation");
        }
        foreach (var changed in new[] { false, true })
        {
            using var f = new Program.Fixture(); f.Page.Text("retry exactly"); await f.Page.File();
            string? id = null, firstBody = null; var known = false;
            f.Http.Respond = (r, _) =>
            {
                if (r.Method == HttpMethod.Post)
                {
                    using var body = JsonDocument.Parse(f.Http.Body!);
                    id ??= body.RootElement.GetProperty("id").GetString(); firstBody ??= f.Http.Body;
                    return known ? Task.FromResult(Program.Json(JsonSerializer.Serialize(new { data = new { id, sessionID = "ses_test", type = "user",
                        payload = new { text = body.RootElement.GetProperty("text").GetString() } } }))) : throw new HttpRequestException("lost");
                }
                return Task.FromResult(r.RequestUri!.AbsolutePath.EndsWith("/inbox", StringComparison.Ordinal) ? Program.Json("{\"data\":[]}")
                    : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent(JsonSerializer.Serialize(new {
                        _tag = "MessageNotFoundError", message = "missing", sessionID = "ses_test", messageID = id })) });
            };
            await f.Page.Send();
            Program.Check(f.Page.CanPromptResend is not null && f.Page.PromptResend is not null, "protected unconfirmed send exposes explicit same-id resend choice");
            if (changed) f.Page.Text("changed draft");
            Program.Check(await f.Page.CanPromptResend!() == !changed, "changed draft removes resend choice before dialog");
            known = true; await f.Page.PromptResend!();
            Program.Check(changed ? f.Http.Posts == 1 && f.Page.Snapshot.HasDraft
                : f.Http.Posts == 2 && f.Http.Body == firstBody && !f.Page.Snapshot.HasDraft, "actual explicit page resend preserves exact content/id and never sends changed content with old id");
        }
        Console.WriteLine("PASS page prompt recovery: plaintext id/no-lock/read, protected absent, later automatic read, exact draft and explicit same-id resend.");
    }
}
