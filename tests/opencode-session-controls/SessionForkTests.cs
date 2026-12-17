using System;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Pages;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;

internal static partial class Program
{
    private const string ForkResponse = "{\"data\":{\"id\":\"ses_forked\",\"parentID\":null,\"title\":\"fork\",\"location\":{\"directory\":\"/work space\"},"
        + "\"fork\":{\"sessionID\":\"ses_control\",\"boundary\":{\"type\":\"before\",\"messageID\":\"msg_a\"}}}}";

    private static async Task SessionForkTests()
    {
        foreach (var boundary in new[] { "before", "through" })
        {
            // Parse the wrapper separately: no DTO completeness rules are introduced for optional metadata.
            using var document = JsonDocument.Parse(ForkResponse.Replace("\"before\"", "\"" + boundary + "\""));
            var session = document.RootElement.GetProperty("data").Deserialize<OpenCodeSessionInfo>(OpenCodeJson.Options);
            Check(session is { ParentId: null, Fork.SessionId: "ses_control", Fork.Boundary.MessageId: "msg_a" }
                && session.Fork.Boundary.Type == boundary, "fork is a new root with nullable source/boundary metadata " + boundary);
        }
        foreach (var json in new[] { "{}", "{\"fork\":null}", "{\"fork\":{}}", "{\"fork\":{\"sessionID\":\"ses_control\"}}" })
            Check(JsonSerializer.Deserialize<OpenCodeSessionInfo>(json, OpenCodeJson.Options) is not null, "old/partial Session.Info DTO stays compatible");

        foreach (string? before in new string?[] { null, "msg_a" })
        {
            using var server = new Server { OnMutation = _ => Task.FromResult(Server.Json(200, ForkResponse)) };
            using var client = server.Client();
            await Throws<OperationCanceledException>(() => client.ForkSessionGuardedAsync("ses_control", before, _ => false), "fork start guard denied");
            Check(server.Requests.Count == 0, "denied fork sends zero HTTP");
            var forked = await client.ForkSessionGuardedAsync("ses_control", before, Start);
            Check(forked.Id == "ses_forked" && server.Requests.Single() is { Method: "POST", Path: "/api/session/ses_control/fork", Query: "" }
                && server.LastBody == (before is null ? "{}" : "{\"before\":\"msg_a\"}"), "exact whole/before fork payload and 200 data wrapper");
        }
        foreach (var invalid in new[] { "", " ", "msg_", "local-only", "msg_bad/path", "msg_bad?query" })
        {
            using var server = new Server(); using var client = server.Client();
            await Throws<ArgumentException>(() => client.ForkSessionGuardedAsync("ses_control", invalid, Start), "invalid fork boundary");
            Check(server.Mutations == 0, "invalid boundary fails before start");
        }
        foreach (var json in new[] { "{}", "{\"data\":null}", "{\"data\":{\"id\":\"ses_control\"}}",
            "{\"data\":{\"id\":\"ses_forked\",\"parentID\":\"ses_control\"}}", "{\"data\":{\"id\":\"local\"}}" })
        {
            using var server = new Server { OnMutation = _ => Task.FromResult(Server.Json(200, json)) };
            using var client = server.Client();
            await Throws<OpenCodeProtocolException>(() => client.ForkSessionGuardedAsync("ses_control", null, Start), "malformed accepted fork is uncertain");
        }
        foreach (var error in new[]
        {
            (400, "{\"_tag\":\"InvalidRequestError\",\"message\":\"PRIVATE\",\"kind\":\"empty_session\"}", SessionControlErrorKind.InvalidRequest),
            (404, Error("SessionNotFoundError"), SessionControlErrorKind.SessionNotFound),
            (404, Error("MessageNotFoundError"), SessionControlErrorKind.MessageNotFound),
            (401, Error("UnauthorizedError"), SessionControlErrorKind.Unauthorized),
        })
        {
            using var server = new Server { OnMutation = _ => Task.FromResult(Server.Json(error.Item1, error.Item2)) };
            using var client = server.Client();
            var rejection = await Throws<OpenCodeSessionControlException>(
                () => client.ForkSessionGuardedAsync("ses_control", "msg_a", Start), "typed fork rejection");
            Check(rejection.Kind == error.Item3 && rejection.VerifiedPreEffect && !rejection.Message.Contains("PRIVATE"),
                "fork definite rejection retains no backend text");
            Check(rejection.IsEmptySession == (error.Item1 == 400), "only fork empty_session projects a safe fixed flag");
        }
        {
            using var server = new Server { OnMutation = _ =>
            {
                var response = Server.Json(401, "PRIVATE plain-text authentication challenge");
                response.Headers.WwwAuthenticate.Add(new("Basic"));
                return Task.FromResult(response);
            } };
            using var client = server.Client();
            var rejection = await Throws<OpenCodeSessionControlException>(
                () => client.ForkSessionGuardedAsync("ses_control", null, Start), "fork Basic authentication middleware");
            Check(rejection.Kind == SessionControlErrorKind.Unauthorized && rejection.VerifiedPreEffect && !rejection.IsEmptySession,
                "Basic challenge rejects before fork without parsing or retaining plaintext response");
        }
        foreach (var json in new[]
        {
            "{\"_tag\":\"InvalidRequestError\",\"message\":\"PRIVATE\",\"kind\":123}",
            "{\"_tag\":\"InvalidRequestError\",\"message\":\"PRIVATE\",\"kind\":\"empty_session\",\"extra\":\"PRIVATE\"}",
        })
        {
            using var server = new Server { OnMutation = _ => Task.FromResult(Server.Json(400, json)) };
            using var client = server.Client();
            var rejection = await Throws<OpenCodeSessionControlException>(
                () => client.ForkSessionGuardedAsync("ses_control", null, Start), "unverified fork error shape");
            Check(!rejection.VerifiedPreEffect && !rejection.IsEmptySession, "malformed/extra error metadata cannot release fork protection");
        }
        foreach (var json in new[] { Error("MessageNotFoundError").Replace("msg_a", "msg_foreign"),
            Error("SessionNotFoundError").Replace("ses_control", "ses_foreign") })
        {
            using var server = new Server { OnMutation = _ => Task.FromResult(Server.Json(404, json)) };
            using var client = server.Client();
            Check(!(await Throws<OpenCodeSessionControlException>(() => client.ForkSessionGuardedAsync("ses_control", "msg_a", Start),
                "foreign error identity")).VerifiedPreEffect, "foreign rejection keeps fork protection");
        }

        foreach (var guard in new[] { "pending", "child", "parent", "revoked", "invalid-message" })
        {
            using var server = new Server(); using var client = server.Client(); var source = ForkSource(server);
            var page = new OpenCodePage(source, client) { PendingAction = guard == "pending", IsChildComposerSession = guard == "child" };
            if (guard == "parent") page.Sessions["ses_control"] = page.Sessions["ses_control"] with { ParentId = "ses_parent" };
            if (guard == "revoked") source.Revoke();
            await page.ForkCurrentSessionAsync(guard == "invalid-message" ? "local" : "msg_a", "selected");
            Check(server.Mutations == 0 && page.NavigationCount == 0 && page.OriginalDraft == "original unsent draft",
                "page readiness guard denies fork before HTTP " + guard);
        }
        {
            using var server = new Server(); using var client = server.Client(); var source = ForkSource(server);
            using (var lease = await OpenCodeInteractionGate.Shared.EnterAsync(source.Identity, "ses_control"))
            {
                var id = Guid.NewGuid();
                lease.BeginComposerSubmission(id, ComposerSubmissionKind.Command);
                lease.CompleteComposerSubmission(id, NotificationInteractionStatus.OutcomeUnknown);
            }
            await new OpenCodePage(source, client).ForkCurrentSessionAsync();
            Check(server.Mutations == 0, "existing retained composer operation denies fork under exact source lease");
        }

        // Exercise the actual Page method; only native navigation/composer/notice surfaces are inert.
        foreach (string? draft in new string?[] { null, "", "chosen user message" })
        {
            using var server = new Server { OnMutation = _ => Task.FromResult(Server.Json(200, ForkResponse)) };
            using var client = server.Client();
            var source = ForkSource(server);
            var page = new OpenCodePage(source, client);
            await page.ForkCurrentSessionAsync(draft is null ? null : "msg_a", draft);
            Check(server.Mutations == 1 && page.NavigationCount == 1 && page.Sessions.ContainsKey("ses_forked")
                && page.OriginalDraft == "original unsent draft" && page.ForkDraft == (draft ?? ""),
                "page forks once, registers/navigates and seeds only new draft");
            using var lease = await OpenCodeInteractionGate.Shared.EnterAsync(source.Identity, "ses_control");
            Check(lease.CanControlSession(), "known fork acceptance releases source lease protection");
        }
        {
            using var server = new Server { OnMutation = _ => Task.FromResult(Server.Json(200, ForkResponse)) };
            using var client = server.Client(); var page = new OpenCodePage(ForkSource(server), client) { ForkDraft = "existing fork draft" };
            await page.ForkCurrentSessionAsync("msg_a", "selected text");
            Check(page.ForkDraft == "existing fork draft" && page.OriginalDraft == "original unsent draft", "seed never overwrites either draft");
        }
        {
            using var server = new Server { OnMutation = _ => Task.FromResult(Server.Json(200, ForkResponse)) };
            using var client = server.Client(); var page = new OpenCodePage(ForkSource(server), client) { AllowNavigation = false };
            await page.ForkCurrentSessionAsync("msg_a", "selected");
            Check(page.NavigationCount == 0 && page.Sessions.ContainsKey("ses_forked") && page.ForkDraft.Length == 0
                && page.OriginalDraft == "original unsent draft" && page.Notice?.Contains("新会话已创建") == true,
                "unsafe draft transition preserves original input and surfaces accepted fork without replay");
        }
        foreach (var missing in new[] { "empty", "session", "message" })
        {
            using var server = new Server { OnMutation = _ => Task.FromResult(Server.Json(missing == "empty" ? 400 : 404,
                missing == "empty" ? "{\"_tag\":\"InvalidRequestError\",\"message\":\"PRIVATE\",\"kind\":\"empty_session\"}"
                    : Error(missing == "session" ? "SessionNotFoundError" : "MessageNotFoundError"))) };
            using var client = server.Client(); var source = ForkSource(server); var page = new OpenCodePage(source, client);
            await page.ForkCurrentSessionAsync("msg_a", "selected");
            Check(page.NavigationCount == 0 && page.OriginalDraft == "original unsent draft"
                && page.Notice?.Contains(missing == "empty" ? "当前会话还没有可分叉的消息" : missing == "session" ? "原会话已不存在" : "所选消息已不存在") == true,
                "specific safe Chinese fork rejection " + missing);
            using var lease = await OpenCodeInteractionGate.Shared.EnterAsync(source.Identity, "ses_control");
            Check(lease.CanControlSession(), "definite fork rejection releases only its protection");
        }
        foreach (var ambiguity in new[] { "transport", "timeout", "malformed", "500" })
        {
            using var server = new Server { Timeout = TimeSpan.FromMilliseconds(40) };
            server.OnMutation = _ => ambiguity switch
            {
                "transport" => Task.FromException<HttpResponseMessage>(new HttpRequestException("PRIVATE")),
                "timeout" => ForkTimeout(server.MutationToken),
                "malformed" => Task.FromResult(Server.Json(200, "{}")),
                _ => Task.FromResult(Server.Json(500, "{}")),
            };
            using var client = server.Client(); var source = ForkSource(server); var page = new OpenCodePage(source, client);
            await page.ForkCurrentSessionAsync("msg_a", "selected");
            await page.ForkCurrentSessionAsync();
            Check(server.Mutations == 1 && page.NavigationCount == 0 && page.Notice?.Contains("结果未知") == true,
                "ambiguous fork fails closed and never retries " + ambiguity);
            using (var lease = await OpenCodeInteractionGate.Shared.EnterAsync(source.Identity, "ses_control"))
            {
                var operation = lease.GetRetainedOperation()!;
                Check(operation.Control?.Kind == SessionControlKind.ForkSession && !lease.CanControlSession()
                    && !lease.CanSubmitComposer(), "fork unknown blocks further controls and composer");
                var read = await OpenCodeOperationRecovery.ReadAndResolveAsync(lease, client, source.Identity, "ses_control", operation);
                Check(read.Status == OpenCodeOperationRecoveryStatus.ReleaseAvailable && read.ProtectionRetained
                    && lease.GetRetainedOperation() == operation && server.Mutations == 1,
                    "reading original state never proves fork success or releases/replays it");
                var notice = OpenCodeOperationRecoveryCopy.Notice(read);
                Check(notice.Title == "分叉结果未知" && notice.Body.Contains("重复会话")
                    && OpenCodeOperationRecoveryCopy.ReleaseRisk(operation).Contains("分叉")
                    && !notice.Body.Contains("模型"), "fork recovery uses its own duplicate-creation warning");
            }
            // Explicit options perform a bounded read, then require the user's duplicate-risk confirmation.
            await page.Reread!();
            Check(server.Mutations == 1, "fork recovery read performs no POST");
            page.ConfirmRelease = true;
            await page.Release!();
            using var released = await OpenCodeInteractionGate.Shared.EnterAsync(source.Identity, "ses_control");
            Check(released.CanControlSession() && server.Mutations == 1, "explicit release is not a retry");
        }
        foreach (var change in new[] { "navigate", "unload", "revoke" })
        {
            using var server = new Server(); using var client = server.Client(); var source = ForkSource(server);
            var page = new OpenCodePage(source, client);
            var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            server.OnMutation = _ => response.Task;
            var pending = page.ForkCurrentSessionAsync("msg_a", "selected");
            Check(server.Mutations == 1, "fork POST started before ownership change");
            if (change == "navigate") page.NavigateAway(); else if (change == "unload") page.Unload(); else source.Revoke();
            response.SetResult(Server.Json(200, ForkResponse));
            await pending;
            Check(page.NavigationCount == 0 && page.OriginalDraft == "original unsent draft", "late fork never steals new owner " + change);
            using var lease = await OpenCodeInteractionGate.Shared.EnterAsync(source.Identity, "ses_control");
            Check(change == "navigate" ? page.Sessions.ContainsKey("ses_forked") && lease.CanControlSession()
                : lease.GetSessionControlProtection()?.Kind == SessionControlKind.ForkSession,
                "live navigation can register accepted fork; revoked/unloaded success retains unknown " + change);
        }
        ForkMenuTests();
    }

    private static OpenCodePageSource ForkSource(Server server) => new("fork-" + Guid.NewGuid().ToString("N"), 7, server.Client);
    private static async Task<HttpResponseMessage> ForkTimeout(CancellationToken ct)
    { await Task.Delay(Timeout.Infinite, ct); return Server.Json(200, ForkResponse); }

    private static void ForkMenuTests()
    {
        var invoked = 0;
        var commands = OpenCodeMessageContextMenu.Commands(null, () => "message", null, null, () => invoked++);
        var fork = commands.Single(command => command?.Label == "从此处分叉")!;
        Check(fork.Enabled && fork.Glyph == "\uE8AD" && !fork.Row, "fork uses standard shared-menu list command");
        fork.Invoke(); Check(invoked == 1, "actual fork menu invokes supplied action exactly once");
        Check(!OpenCodeMessageContextMenu.Commands(null, () => "message", null, null).Any(command => command?.Label == "从此处分叉"),
            "no fork host means no fork command on assistant/read-only/local menus");
        var flyout = OpenCodeMessageContextMenu.Create(() => "message", forkAction: () => invoked++);
        flyout.Build!(flyout).Single(command => command?.Label == "从此处分叉")!.Invoke();
        Check(invoked == 2, "actual Create forwards fork callback to rebuilt commands");
        Check(OpenCodeConversationView.IsForkMessageId("msg_a"), "real server message id is eligible");
        foreach (var id in new string?[] { null, "", "msg_", "local", "synthetic", "msg_bad/path", "msg_bad?query", "msg_bad whitespace" })
            Check(!OpenCodeConversationView.IsForkMessageId(id), "local/synthetic/invalid fork message rejected");
    }
}
