using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using FluentCode.Pages;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;
using FluentCode.Services.OpenCode.Browser;

internal static class ComposerActivityTests
{
    internal static async Task Run()
    {
        await StopRecovery();
        using (var f = new Program.Fixture())
        {
            f.Page.Foreground("ses_test", true);
            f.Page.RefreshChildStop();
            Program.Check(f.Page.ChildStopHost.Visibility == Microsoft.UI.Xaml.Visibility.Collapsed,
                "root sessions never show the child stop surface");
            f.Page.IsChildComposerSession = true;
            f.Page.Foreground("ses_other", true);
            f.Page.RefreshChildStop();
            Program.Check(f.Page.ChildStopHost.Visibility == Microsoft.UI.Xaml.Visibility.Visible && f.Page.ChildStopButton.IsEnabled,
                "selected running child exposes enabled native stop");
            var entered = Program.Signal<bool>(); var response = Program.Signal<HttpResponseMessage>();
            f.Http.Respond = (_, _) => { entered.TrySetResult(true); return response.Task; };
            var pending = f.Page.StopChild(); await entered.Task;
            Program.Check(!f.Page.ChildStopButton.IsEnabled && f.Page.ChildStopHost.Visibility == Microsoft.UI.Xaml.Visibility.Visible,
                "child stop remains visible and disabled while request is in flight");
            await f.Page.StopChild();
            Program.Check(f.Http.Interrupts == 1 && f.Http.Path == "/api/session/ses_test/interrupt",
                "child stop uses official main-stop client for only the selected child, never other running sessions");
            response.SetResult(Program.Json("{\"interrupted\":true}")); await pending;
            f.Page.Foreground("ses_test", false); f.Page.RefreshChildStop();
            Program.Check(f.Page.ChildStopHost.Visibility == Microsoft.UI.Xaml.Visibility.Collapsed,
                "idle child removes stop even while another session is running");
            await f.Page.StopChild();
            Program.Check(f.Http.Interrupts == 1, "idle child cannot dispatch another stop");
        }
        using (var f = new Program.Fixture())
        {
            f.Page.IsChildComposerSession = true; f.Page.Foreground("ses_test", true);
            f.Http.Respond = (_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("synthetic disconnect"));
            await f.Page.StopChild(); f.Page.RefreshChildStop();
            Program.Check(f.Page.Messages.Count > 0 && !f.Page.ChildStopButton.IsEnabled,
                "failed child stop reports inline error and unknown outcome blocks duplicate mutation");
        }
        Program.Check(!OpenCodeComposerHeightPolicy.UseBottomToolbar(20, 20)
            && OpenCodeComposerHeightPolicy.UseBottomToolbar(40, 20)
            && !OpenCodeComposerHeightPolicy.CanExpand(100, 20)
            && OpenCodeComposerHeightPolicy.CanExpand(120, 20)
            && OpenCodeComposerHeightPolicy.ViewportHeight(20, 18) == 118,
            "native measured visual-line policy: inline one / toolbar two / scroll five / expand six; no newline heuristic");
        foreach (var filesOnly in new[] { false, true })
        foreach (var queued in new[] { false, true })
        {
            using var f = new Program.Fixture();
            f.Page.Foreground("ses_test", true);
            if (filesOnly) await f.Page.File(); else f.Page.Text("real button delivery");
            Program.Check(f.Page.SendEnabled && f.Page.SendMode == OpenCodeComposerSendMode.Send
                && f.Page.ComposerQueueButton.Visibility == Microsoft.UI.Xaml.Visibility.Visible
                && f.Page.ComposerQueueButton.IsEnabled,
                "working sendable text/attachment-only draft exposes primary direct + separate left clock");
            if (queued) f.Page.ClickQueue(); else f.Page.Click();
            await f.Page.Refreshed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Program.Check(f.Http.Posts == 1 && f.Http.Interrupts == 0
                && f.Http.Body!.Contains("\"delivery\":\"" + (queued ? "queue" : "steer") + "\"", StringComparison.Ordinal)
                && (!filesOnly || f.Http.Body.Contains("\"files\"", StringComparison.Ordinal)),
                "actual button -> immutable basis -> guarded real prompt transport exact delivery, no interrupt: " + filesOnly + "/" + queued);
            f.Page.Text("next direct gesture");
            await f.Page.Send();
            Program.Check(f.Http.Posts == 2 && f.Http.Body!.Contains("\"delivery\":\"steer\"", StringComparison.Ordinal)
                && f.Page.RequestedComposerDelivery == "steer", "queue gesture never leaks into the following default/direct send");
        }
        using (var f = new Program.Fixture())
        {
            f.Page.Text("dispatcher-bound queue"); f.Page.Foreground("ses_test", true);
            f.Page.DispatcherQueue.HasThreadAccess = false;
            f.Page.ClickQueue();
            Program.Check(f.Http.Posts == 0, "queue gesture captured before dispatcher route, no premature mutation");
            f.Page.DispatcherQueue.HasThreadAccess = true;
            f.Page.DrainDispatcher();
            await f.Page.Refreshed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Program.Check(f.Http.Body!.Contains("\"delivery\":\"queue\"", StringComparison.Ordinal)
                && f.Page.RequestedComposerDelivery == "steer", "queued dispatcher callback carries immutable explicit queue, default remains steer");
        }
        using (var f = new Program.Fixture())
        {
            f.Page.Text("held source"); f.Page.Foreground("ses_test", true);
            f.Page.DispatcherQueue.HasThreadAccess = false; f.Page.ClickQueue();
            f.Page.Switch("ses_other"); f.Page.Switch("ses_test");
            f.Page.DispatcherQueue.HasThreadAccess = true; f.Page.DrainDispatcher();
            Program.Check(f.Http.Posts == 0, "queued real button cannot cross source/session ABA before dispatch");
        }
        using (var f = new Program.Fixture())
        {
            f.Page.Foreground("ses_test", true); await f.Page.Command("args");
            Program.Check(f.Page.ComposerQueueButton.Visibility == Microsoft.UI.Xaml.Visibility.Collapsed,
                "server command has no invented queue capability");
            f.Page.ClickQueue(); f.Page.PublicSubmit("queue");
            Program.Check(f.Http.Posts == 0, "unsupported queue command cannot start even with forged button gesture");
        }
        using (var f = new Program.Fixture())
        {
            f.Page.Text("long editor draft"); await f.Page.File();
            var before = f.Page.Snapshot;
            var ticket = f.Page.Controller.TryTakeDraftEditorAction(before.Token);
            Program.Check(ticket is not null && ticket.Kind == OpenCodeComposerClientActionKind.EditDraft
                && f.Page.Controller.TryTakeDraftEditorAction(before.Token) is null,
                "expand uses exact local editor capability once, not slash insertion or remote endpoint");
            Program.Check(f.Page.Snapshot.Text == before.Text && f.Page.Snapshot.Attachments.Count == 1 && f.Http.Posts == 0,
                "taking expand capability leaves actual full draft, attachment and source untouched");
            f.Page.Switch("ses_other");
            Program.Check(!f.Page.Controller.OwnsClientAction(ticket!)
                && f.Page.Controller.TryApplyClientText(ticket!, "stale large buffer") is null,
                "existing editor capability stale-source apply guard remains effective");
        }
        using (var f = new Program.Fixture())
        {
            f.Page.Text("sidebar capability draft"); await f.Page.File();
            var before = f.Page.Snapshot;
            var ticket = f.Page.Controller.TryTakeModelPickerAction(before.Token);
            Program.Check(ticket is { Kind: OpenCodeComposerClientActionKind.ChooseModel }
                && f.Page.Controller.TryTakeModelPickerAction(before.Token) is null,
                "sidebar model capability is single-flight and preserves exact current session token");
            Program.Check(f.Page.Snapshot.Text == before.Text && f.Page.Snapshot.Attachments.Count == before.Attachments.Count
                && f.Http.Posts == 0, "sidebar capability cannot submit or mutate draft contents");
            f.Page.Switch("ses_other"); f.Page.Switch("ses_test");
            Program.Check(!f.Page.Controller.OwnsClientAction(ticket!)
                && f.Page.Controller.TryTakeModelPickerAction(before.Token) is null, "sidebar ticket cannot cross session ABA");
            f.Page.EnterBlank();
            Program.Check(f.Page.Controller.TryTakeModelPickerAction(f.Page.Snapshot.Token) is null,
                "blank preferences never masquerade as a persisted session model action");
        }
        using (var f = new Program.Fixture())
        {
            f.Page.Foreground("ses_other", true);
            Program.Check(!f.Page.SendEnabled && !f.Page.ShouldStop(), "other terminal's other session cannot expose selected STOP");
            f.Page.Foreground("ses_test", true);
            Program.Check(f.Page.SendEnabled && f.Page.ShouldStop() && f.Page.StopMode && f.Page.Tracked == 0,
                "external running exposes usable STOP without fabricated local request");
            f.Page.Click();
            await f.Page.Refreshed.Task;
            Program.Check(f.Http.Interrupts == 1 && f.Http.Path == "/api/session/ses_test/interrupt",
                "actual production button STOP path calls real client for exact selected external session");
            using (var lease = await f.Lease()) Program.Check(lease.GetSessionControlProtection() is null,
                "verified interrupt boolean settles exact protection");
            f.Page.SetWorking(); f.Page.Foreground("ses_test", false);
            Program.Check(!f.Page.SendEnabled && !f.Page.ShouldStop(), "authoritative external idle overrides stale local working");
            f.Page.Text("keep this draft"); f.Page.Foreground("ses_test", true);
            Program.Check(f.Page.SendEnabled && f.Page.SendMode == OpenCodeComposerSendMode.Send && !f.Page.ShouldStop()
                && f.Page.Snapshot.Text == "keep this draft", "external running preserves typed draft and primary direct route");
            f.Page.Foreground("ses_test", false);
            Program.Check(f.Page.SendMode == OpenCodeComposerSendMode.Send && f.Page.Snapshot.Text == "keep this draft",
                "external idle preserves draft and restores send presentation");
            f.Page.Discard(); f.Page.Foreground("ses_test", true); f.Page.Switch("ses_other");
            Program.Check(f.Page.ShouldStop(), "new selected session uses its own known running observation");
            await f.Page.StopDirect();
            Program.Check(f.Http.Path == "/api/session/ses_other/interrupt", "session switch interrupts only new selection");
        }
        foreach (var failure in new[] { "transport", "protocol" })
        {
            using var f = new Program.Fixture(); f.Page.Foreground("ses_test", true);
            f.Http.Respond = (_, _) => failure == "transport"
                ? Task.FromException<HttpResponseMessage>(new HttpRequestException("synthetic disconnect"))
                : Task.FromResult(Program.Json("{}"));
            await f.Page.StopDirect(); await f.Page.StopDirect();
            Program.Check(f.Http.Interrupts == 1 && !f.Page.SendEnabled, "unknown interrupt prevents automatic/explicit duplicate: " + failure);
            using var lease = await f.Lease();
            Program.Check(lease.GetSessionControlProtection() is { Kind: SessionControlKind.Interrupt }
                && lease.GetComposerSubmissionProtection() is null && !lease.CanSubmitComposer() && !lease.CanSwitchAgent(),
                "unknown interrupt retains shared whole-session mutation protection: " + failure);
        }
        foreach (var status in new[] { 400, 401, 404 })
        {
            using var f = new Program.Fixture(); f.Page.Foreground("ses_test", true);
            var tag = status == 400 ? "InvalidRequestError" : status == 401 ? "UnauthorizedError" : "SessionNotFoundError";
            var body = "{\"_tag\":\"" + tag + "\",\"message\":\"not echoed\""
                + (status == 404 ? ",\"sessionID\":\"ses_test\"" : "") + "}";
            f.Http.Respond = (_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
                { Content = new StringContent(body, Encoding.UTF8, "application/json") });
            await f.Page.StopDirect();
            using (var lease = await f.Lease()) Program.Check(lease.GetSessionControlProtection() is null && lease.CanSubmitComposer(),
                "verified pre-effect interrupt rejection settles exact real gate: " + status);
            Program.Check(f.Http.Interrupts == 1, "definitive rejection never automatically retries: " + status);
            if (status == 404)
            {
                Program.Check(!f.Page.SendEnabled, "deleted current session stays unavailable despite settled interrupt gate");
                f.Page.Switch("ses_other");
            }
            f.Page.Text("retained unrelated draft");
            Program.Check(f.Page.SendEnabled && f.Page.Snapshot.Text == "retained unrelated draft",
                "definitive rejection does not permanently block unrelated draft/send eligibility: " + status);
        }
        foreach (var body in new[]
        {
            "{\"_tag\":\"FutureError\",\"message\":\"unknown 400\"}",
            "{\"_tag\":\"InvalidRequestError\",\"message\":\"unverified shape\",\"extra\":true}",
        })
        {
            using var f = new Program.Fixture(); f.Page.Foreground("ses_test", true);
            f.Http.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
                { Content = new StringContent(body, Encoding.UTF8, "application/json") });
            await f.Page.StopDirect();
            using var lease = await f.Lease();
            Program.Check(lease.GetSessionControlProtection() is { Kind: SessionControlKind.Interrupt } && !lease.CanSubmitComposer(),
                "HTTP status alone/unverified error identity never clears interrupt protection");
        }
        using (var f = new Program.Fixture())
        {
            f.Page.Foreground("ses_test", true);
            f.Http.Respond = (_, _) =>
            {
                var rejected = new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("Unauthorized") };
                rejected.Headers.WwwAuthenticate.Add(new("Basic", "realm=\"Secure Area\""));
                return Task.FromResult(rejected);
            };
            await f.Page.StopDirect();
            using var lease = await f.Lease();
            Program.Check(lease.GetSessionControlProtection() is null && lease.CanSubmitComposer(),
                "documented plain-text Basic-auth 401 challenge is pre-route rejection, not ambiguous JSON");
        }
        using (var f = new Program.Fixture())
        {
            f.Page.Foreground("ses_test", true);
            using var held = await f.Lease();
            var task = f.Page.StopDirect();
            f.Page.InvalidateHistoryForComposerTest();
            held.Dispose(); await task;
            Program.Check(f.Http.Interrupts == 0, "occupied shared lease blocks interrupt before history changes");
        }
        using (var f = new Program.Fixture())
        {
            f.Page.Foreground("ses_test", true);
            using var held = await f.Lease(); var task = f.Page.StopDirect();
            f.Page.Switch("ses_other"); held.Dispose(); await task;
            Program.Check(f.Http.Interrupts == 0, "occupied shared lease and session switch cannot start stale interrupt");
        }
        using (var f = new Program.Fixture())
        {
            f.Page.Foreground("ses_test", true);
            using var held = await f.Lease(); var task = f.Page.StopDirect();
            f.Source.Revoke(); held.Dispose(); await task;
            Program.Check(f.Http.Interrupts == 0, "occupied shared lease and source revocation cannot start stale interrupt");
        }
        foreach (var foreground in new bool?[] { null, false, true })
        foreach (var local in new[] { false, true })
        {
            Program.Check(OpenCodeComposerActivityPolicy.IsWorking(true, foreground, local) == (foreground ?? local), "authoritative/local precedence");
            Program.Check(!OpenCodeComposerActivityPolicy.IsWorking(false, foreground, local), "stale origin never working");
        }
        Program.Check(OpenCodeComposerActivityPolicy.QueueHeight(100) == 68 && OpenCodeComposerActivityPolicy.QueueHeight(1000) == 320
            && OpenCodeComposerActivityPolicy.QueueHeight(10) == 1, "queue height clamps to real space above without minimum overflow");
        foreach (var change in new[] { "session", "source" })
        {
            using var f = new Program.Fixture(); f.Page.Foreground("ses_test", true);
            var response = Program.Signal<HttpResponseMessage>();
            f.Http.Respond = (request, _) => request.Method == HttpMethod.Get
                ? Task.FromResult(Program.Json("{\"data\":{}}")) : response.Task;
            var task = f.Page.StopDirect();
            Program.Check(f.Http.Interrupts == 1, "captured interrupt really started before " + change + " changed");
            if (change == "session") f.Page.Switch("ses_other"); else f.Source.Revoke();
            response.SetResult(Program.Json("{\"interrupted\":true}")); await task;
            using var lease = await f.Lease();
            Program.Check((lease.GetSessionControlProtection() is not null) == (change == "source") && f.Page.Messages.Count == 0,
                "late Stop reply settles only by known receipt or a live-source active read after navigation, never by revocation or into changed " + change);
        }
        foreach (var change in new[] { "session", "source" })
        {
            using var f = new Program.Fixture(); f.Page.Foreground("ses_test", true);
            var response = Program.Signal<HttpResponseMessage>();
            f.Http.Respond = (request, _) => request.Method == HttpMethod.Get
                ? Task.FromResult(Program.Json("{\"data\":{}}")) : response.Task;
            var task = f.Page.StopDirect();
            if (change == "session") f.Page.Switch("ses_other"); else f.Source.Revoke();
            response.SetResult(new HttpResponseMessage(HttpStatusCode.NotFound)
                { Content = new StringContent("{\"_tag\":\"SessionNotFoundError\",\"message\":\"gone\",\"sessionID\":\"ses_test\"}", Encoding.UTF8, "application/json") });
            await task;
            using var lease = await f.Lease();
            Program.Check((lease.GetSessionControlProtection() is { Kind: SessionControlKind.Interrupt }) == (change == "source"),
                "late typed Stop-error body settles by verified rejection or a live-source active read after navigation, never after revocation: " + change);
        }
        using (var f = new Program.Fixture())
        {
            var controls = new OpenCodeSessionControlCoordinator(OpenCodeInteractionGate.Shared);
            var rejected = false;
            try { await controls.PreviewAsync(new(f.Source, f.Source.Revision, "ses_test", 1), new(SessionControlKind.Interrupt), new("draft", true), _ => true); }
            catch (ArgumentException) { rejected = true; }
            Program.Check(rejected && f.Http.Interrupts == 0, "Interrupt is not accidentally offered through model/history preview dispatch");
        }
        Console.WriteLine("PASS composer/browser Stop one-read recovery, external activity, actual interrupt transport/gates and upward height policy");
    }

    private static async Task StopRecovery()
    {
        foreach (bool browser in new[] { false, true })
        foreach (var reply in new[] { "lost", "malformed" })
        foreach (var state in new[] { "idle", "running", "failed" })
        {
            using var f = new Program.Fixture(); f.Page.Foreground("ses_test", true);
            if (browser) f.Page.Text("keep browser Stop draft");
            f.Http.Respond = (request, _) => request.Method == HttpMethod.Get
                ? Task.FromResult(state == "failed" ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                    : Program.Json(state == "idle" ? "{\"data\":{\"ses_other\":{\"type\":\"running\"}}}"
                        : "{\"data\":{\"ses_test\":{\"type\":\"running\"}}}"))
                : reply == "lost" ? Task.FromException<HttpResponseMessage>(new HttpRequestException("synthetic lost Stop reply"))
                    : Task.FromResult(Program.Json("{}"));
            await (browser ? f.Page.StopBrowserDirect() : f.Page.StopDirect());
            Program.Check(f.Http.Calls.SequenceEqual(new[] { "POST /api/session/ses_test/interrupt", "GET /api/session/active" })
                && f.Page.Messages.Single().StartsWith(state == "idle" ? "已停止" : state == "running" ? "没有停止" : "不知道有没有停止", StringComparison.Ordinal),
                "actual session/browser Stop reply loss makes one foreground read and local result notice: " + browser + "/" + reply + "/" + state);
            using (var lease = await f.Lease())
                Program.Check((lease.GetSessionControlProtection() is not null) == (state == "failed")
                    && lease.CanSubmitComposer() == (state != "failed"), "both answered Stop states release; unreadable state retains exact protection");
            Program.Check(!browser || f.Page.Snapshot.Text == "keep browser Stop draft", "browser Stop leaves the unsent draft untouched");
            if (state == "failed")
            {
                await (browser ? f.Page.StopBrowserDirect() : f.Page.StopDirect());
                Program.Check(f.Http.Interrupts == 1 && f.Page.OperationReread is not null, "unreadable Stop blocks duplicate and exposes read-again");
                f.Page.Messages.Clear(); await f.Page.OperationReread!();
                Program.Check(f.Http.Interrupts == 1 && f.Http.Gets == 2 && f.Page.Messages.Single().StartsWith("不知道有没有停止", StringComparison.Ordinal),
                    "manual Stop reread failure reads once and keeps protection, never replays");
                f.Http.Respond = (_, _) => Task.FromResult(Program.Json("{\"data\":{}}"));
                f.Page.Messages.Clear(); f.Page.TouchHistory(); await f.Page.OperationSettlement!;
                using var later = await f.Lease();
                Program.Check(later.GetRetainedOperation() is null && f.Http.Interrupts == 1
                    && f.Page.Messages.Single().StartsWith("已停止", StringComparison.Ordinal), "next message read settles retained session/browser Stop without resending");
            }
            else
                Program.Check(f.Page.ShouldStop() == (state == "running" && !browser), "current foreground read updates Stop presentation without changing a browser draft");
        }
        foreach (bool browser in new[] { false, true })
        {
            using var f = new Program.Fixture(); f.Page.Foreground("ses_test", true);
            using (var lease = await f.Lease())
            {
                lease.BeginMutation("frm_beside_stop", NotificationNavigationKind.Form);
                lease.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown);
            }
            await (browser ? f.Page.StopBrowserDirect() : f.Page.StopDirect());
            using var retained = await f.Lease();
            Program.Check(f.Http.Calls.Count == 0 && retained.GetProtectionStatus("frm_beside_stop", NotificationNavigationKind.Form) == NotificationInteractionStatus.OutcomeUnknown,
                "neither Stop route can read or release a neighboring Form unknown");
        }
        foreach (bool browser in new[] { false, true })
        {
            using var f = new Program.Fixture(); f.Page.Foreground("ses_test", true);
            var entered = Program.Signal<bool>(); var active = Program.Signal<HttpResponseMessage>();
            f.Http.Respond = (request, _) =>
            {
                if (request.Method != HttpMethod.Get) return Task.FromException<HttpResponseMessage>(new HttpRequestException("synthetic loss"));
                entered.TrySetResult(true); return active.Task;
            };
            var task = browser ? f.Page.StopBrowserDirect() : f.Page.StopDirect(); await entered.Task;
            f.Page.Foreground("ses_test", true); // A newer event beats the captured HTTP foreground snapshot.
            active.SetResult(Program.Json("{\"data\":{}}")); await task;
            Program.Check(f.Page.ShouldStop(), "newer running event is not overwritten by an older Stop settlement snapshot");
        }
    }
}

namespace FluentCode.Pages
{
    public sealed partial class OpenCodePage
    {
        private readonly Dictionary<string, (bool Working, long Version)> _liveSessionStatuses = new(StringComparer.Ordinal);
        private long _liveStatusVersion;
        private readonly Dictionary<string, OpenCodeBrowserWorkspace> _browserWorkspaces = new(StringComparer.Ordinal);
        internal void Foreground(string session, bool running) { _liveSessionStatuses[session] = (running, ++_liveStatusVersion); RefreshComposerSessionActivity(); }
        internal Task StopBrowserDirect()
        {
            var page = new OpenCodeBrowserPage();
            _browserWorkspaces[_selectedSessionId!] = new(page);
            return InterruptBrowserTurnAsync(page);
        }
        internal void InvalidateHistoryForComposerTest() => _messageHistoryEpoch++;
        // Definition only; implementation is the compiled real production integration partial.
        partial void BeginComposerInterruptProtection(OpenCodeInteractionGate.Lease lease, Guid operationId,
            string fingerprint, ref bool started);
    }
}

namespace FluentCode.Services.OpenCode.Browser
{
    // Membership doubles only; the actual production browser Stop method is extracted verbatim.
    public sealed class OpenCodeBrowserPage { public string Id { get; } = "browser_offline"; }
    public sealed class OpenCodeBrowserWorkspace(OpenCodeBrowserPage page) { public List<OpenCodeBrowserPage> Pages { get; } = new() { page }; }
}
