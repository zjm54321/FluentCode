// Page native-action integration. Real Page partials/core/coordinator/client/gate and immutable UI models;
// dialog gestures, XAML controls and HttpMessageHandler are explicit doubles. ContinuationActions.cs covers Phase B.
#pragma warning disable CS0067, CS0169, CS0414, CS0649
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Pages;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

internal static partial class NativeTests
{
    private static int checks;
    private static void Check(bool value, string note) { checks++; if (!value) throw new Exception(note); }
    internal static async Task Run()
    {
        // This process exercises the real asynchronous load queue, never the user's persisted history.
        typeof(OpenCodeRecentModels).GetField("_path", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(OpenCodeRecentModels.Shared, System.IO.Path.Combine(System.IO.Path.GetTempPath(), "isolated-normal-picker-recents.json"));
        typeof(OpenCodeRecentModels).GetField("_loaded", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(OpenCodeRecentModels.Shared, true);
        await TypedAndModels(); var a = checks;
        await SidebarModelChoices();
        await NativeComboBoxChoices();
        await RestorationAndOwnership(); var b = checks - a;
        await GuardsAndEpoch();
        DraftSourceReconnect();
        Console.WriteLine($"PASS: 3 Page-native groups, {checks} assertions ({a}/{b}/{checks-a-b}); real production Page/core/backend; HTTP/WinUI/dialog doubles; separate continuation groups follow.");
    }
    internal sealed class Fixture : IDisposable
    {
        internal readonly Program.Handler Http = new();
        internal readonly OpenCodePageSource Source;
        internal readonly OpenCodeClient Client;
        internal readonly OpenCodePage Page;
        internal readonly Guid DraftScope = Guid.NewGuid();
        internal string? Model, Stage;
        internal string Agent = "old_agent";
        internal bool Running;
        // r29-u: Busy = the server runs the session (stage/clear answer 409 until a wait has answered);
        // WakeAfterWait = something starts it again right after the wait; Queued = user prompts waiting in the inbox.
        internal bool Busy, WakeAfterWait;
        internal int Queued;
        internal int Mark;
        internal int RollbackQuestions;
        internal SessionRevertFileDecision? RollbackDecision;
        internal IEnumerable<string> Since => Http.Calls.Skip(Mark);
        internal int Reads(string suffix) => Since.Count(call => call.StartsWith("GET ", StringComparison.Ordinal) && call.EndsWith(suffix, StringComparison.Ordinal));
        // DrainView first: text an earlier 撤回 wrote into the input box is rendered before the next gesture, as on screen.
        internal async Task Undo(string draft = "") { Page.DrainView(); await Page.StageNative(OpenCodeComposerClientActionKind.Undo, "undo", draft); Mark = Http.Calls.Count; await Page.RunNative(); }
        internal async Task Redo(string draft = "") { Page.DrainView(); await Page.StageNative(OpenCodeComposerClientActionKind.Redo, "redo", draft); Mark = Http.Calls.Count; await Page.RunNative(); }
        internal Task MenuUndo(string messageId) { Mark = Http.Calls.Count; return Page.RunMenuUndo(messageId); }
        internal string? LastMutationBody;
        internal string? LastMutationPath;
        internal readonly List<string> MutationPaths = new();
        internal string Catalog = ModelInfo;
        internal string Default = ModelInfo;
        internal string History = "{\"data\":[{\"id\":\"msg_idle\",\"type\":\"idle\",\"time\":{\"created\":3},\"outcome\":\"succeeded\"}," + User("newer", 2) + "," + User("older", 1) + "],\"cursor\":{\"next\":null}}";
        internal Func<HttpRequestMessage, Task<HttpResponseMessage>>? Mutation;
        internal Action<string>? OnGet;
        internal Fixture()
        {
            OpenCodeClient Create() => new(new HttpClient(Http, false), new() { BaseUrl = "https://offline.invalid", AuthenticationMode = OpenCodeAuthenticationMode.None }, true);
            Http.Respond = Respond;
            Client = Create(); Source = new("native-" + Guid.NewGuid(), 7, Create, DraftScope); Page = new(Source, Client);
            OpenCodeModelPickerDialog.Next = p => Task.FromResult(new OpenCodeModelPickerResult(OpenCodeModelPickerOutcome.Cancelled, null, p));
            OpenCodeVariantPickerDialog.Next = p => Task.FromResult(new OpenCodeModelPickerResult(OpenCodeModelPickerOutcome.Cancelled, null, p));
            OpenCodeDraftEditorDialog.Next = (_, _) => Task.FromResult(new OpenCodeDraftEditorResult(OpenCodeDraftEditorOutcome.Cancelled, null));
            OpenCodeComposerContinuationDialog.Next = p => Task.FromResult(new OpenCodeContinuationResult(OpenCodeContinuationOutcome.Cancelled, p));
            OpenCodeRollbackConfirmationDialog.Next = (decision, _) =>
            {
                RollbackQuestions++; RollbackDecision = decision;
                return Task.FromResult(SessionRevertFileChoice.RestoreFiles);
            };
        }
        internal const string ModelInfo = "{\"id\":\"catalog-id\",\"modelID\":\"provider-alias\",\"providerID\":\"provider\",\"name\":\"Choice\",\"capabilities\":{\"tools\":true,\"input\":[\"text\"],\"output\":[\"text\"]},\"variants\":[{\"id\":\"fast\"}],\"time\":{\"released\":1},\"cost\":[],\"status\":\"active\",\"enabled\":true,\"limit\":{\"context\":1000,\"output\":100}}";
        private static string User(string id, int time) => $"{{\"id\":\"msg_{id}\",\"type\":\"user\",\"time\":{{\"created\":{time}}},\"text\":\"{id} text\"}}";
        private Task<HttpResponseMessage> Respond(HttpRequestMessage r, CancellationToken ct)
        {
            var path = r.RequestUri!.AbsolutePath;
            if (r.Method != HttpMethod.Get)
            {
                LastMutationBody = Http.Body;
                LastMutationPath = path; MutationPaths.Add(path);
                if (Mutation is not null) return Mutation(r);
                if (path.EndsWith("/wait")) { Busy = WakeAfterWait; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)); }
                if (Busy && (path.EndsWith("/revert/stage") || path.EndsWith("/revert")))
                    return Task.FromResult(new HttpResponseMessage((HttpStatusCode)409) { Content = new StringContent(
                        "{\"_tag\":\"SessionBusyError\",\"message\":\"Session is busy\",\"sessionID\":\"ses_test\"}", System.Text.Encoding.UTF8, "application/json") });
                if (path.EndsWith("/revert/stage")) { using var body = JsonDocument.Parse(Http.Body!); Stage = "{\"messageID\":" + body.RootElement.GetProperty("messageID").GetRawText() + "}"; return Task.FromResult(Program.Json("{\"data\":" + Stage + "}")); }
                if (path.EndsWith("/revert")) Stage = null;
                if (path.EndsWith("/model")) { using var body = JsonDocument.Parse(Http.Body!); Model = body.RootElement.GetProperty("model").GetRawText(); }
                if (path.EndsWith("/agent")) { using var body = JsonDocument.Parse(Http.Body!); Agent = body.RootElement.GetProperty("agent").GetString()!; }
                if (path.EndsWith("/prompt")) return Task.FromResult(Program.Receipt());
                if (path == "/api/session") return Task.FromResult(Program.Json("{\"data\":{\"id\":\"ses_created\"}}"));
                if (path.EndsWith("/interrupt")) return Task.FromResult(Program.Json("{\"interrupted\":true}"));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }
            OnGet?.Invoke(path);
            var json = path switch {
                "/api/command" => "{\"data\":[{\"name\":\"models\",\"description\":\"collision\"}]}",
                "/api/model" => "{\"location\":{\"directory\":\"/synthetic\"},\"data\":[" + Catalog + "]}",
                "/api/model/default" => "{\"location\":{\"directory\":\"/synthetic\"},\"data\":" + Default + "}",
                "/api/session/active" => Running ? "{\"data\":{\"ses_test\":{\"type\":\"running\"}}}" : "{\"data\":{}}",
                "/api/agent" => "{\"location\":{\"directory\":\"/synthetic\"},\"data\":[{\"id\":\"next_agent\",\"name\":\"Next\",\"mode\":\"primary\",\"hidden\":false,\"request\":{},\"permissions\":{}}]}",
                "/api/session/ses_test" => "{\"data\":{\"id\":\"ses_test\",\"agent\":\"" + Agent + "\",\"projectID\":\"p\",\"cost\":0,\"tokens\":{},\"time\":{\"created\":1,\"updated\":3},\"location\":{\"directory\":\"/synthetic\"}" + (Model is null ? "" : ",\"model\":" + Model) + (Stage is null ? "" : ",\"revert\":" + Stage) + "}}",
                _ when path.EndsWith("/message") => History,
                _ when path.EndsWith("/inbox") && Queued > 0 => "{\"data\":[" + string.Join(",", Enumerable.Range(0, Queued).Select(i =>
                    "{\"id\":\"inb_q" + i + "\",\"sessionID\":\"ses_test\",\"type\":\"user\",\"payload\":{\"text\":\"queued\"}}")) + "]}",
                _ when path.EndsWith("/inbox") || path.EndsWith("/permission") || path.EndsWith("/form") => "{\"data\":[]}",
                _ => throw new Exception("Unexpected offline route " + path),
            };
            return Task.FromResult(Program.Json(json));
        }
        public void Dispose() { Page.UnloadFixture(); Client.Dispose(); Source.Revoke(); }
    }

    private static void DraftSourceReconnect()
    {
        using var f = new Fixture();
        f.Page.AddActiveReconnectTab();
        f.Page.Text("unsent text");
        var draft = f.Page.Snapshot.Token;
        f.Source.Revoke();
        f.Page.GapForReconnect();
        Check(!f.Page.Snapshot.IsActive && !f.Page.RecoveryPending && f.Page.OpenReconnectTabs == 1,
            "clean text and open actor survive source gap without an editable binding");
        using var newClient = new OpenCodeClient(new HttpClient(f.Http, false),
            new() { BaseUrl = "https://offline.invalid", AuthenticationMode = OpenCodeAuthenticationMode.None }, true);
        var recovered = new OpenCodePageSource(f.Source.Identity, 8, () => newClient, f.DraftScope);
        f.Page.BindReconnectSource(recovered, newClient);
        Check(f.Page.Snapshot.IsActive && f.Page.Snapshot.Text == "unsent text" && f.Page.Snapshot.Token.Draft == draft.Draft
            && f.Page.Snapshot.Token.Scope != draft.Scope && f.Http.Posts == 0,
            "verified reconnect re-adopts the same draft with a fresh binding and no send");
        recovered.Revoke();
        f.Page.BindReconnectSource(new OpenCodePageSource(f.Source.Identity, 9, () => newClient), newClient);
        Check(f.Page.RecoveryPending && !f.Page.Snapshot.IsActive && f.Page.OpenReconnectTabs == 0 && f.Http.Posts == 0,
            "same endpoint but different account retires the tab and leaves its draft read-only");
    }
    private static async Task TypedAndModels()
    {
        using (var f = new Fixture())
        {
            await f.Page.StageNative(OpenCodeComposerClientActionKind.ChooseSession, "sessions");
            Check(f.Page.InvokeNative(OpenCodeComposerClientActionKind.NewSession), "synchronous Accepted from typed event");
            Check(f.Page.HomeNavigations == 0 && f.Page.NewTabRequests == 0 && f.Http.Posts == 0,
                "ticket dispatch ignores forged display Kind and defers home navigation, never a blank tab");
            f.Page.DrainDispatcher();
            Check(f.Page.HomeNavigations == 1 && !f.Page.NavigationWhileNativeAction, "sessions returns home after native ownership settles");
            await f.Page.StageNative(OpenCodeComposerClientActionKind.ChooseAgent, "agents"); await f.Page.RunNative();
            Check(f.Page.AgentOpens == 1 && f.Http.Posts == 0, "agents opens the selector's picker dialog without switch/HTTP");
            await f.Page.StageNative(OpenCodeComposerClientActionKind.NewSession, "new"); await f.Page.RunNative();
            Check(f.Page.NewTabRequests == 1 && f.Page.NewTabNavigations == 0 && f.Http.Posts == 0 && f.Page.Created is null,
                "new requests a deferred blank tab without creating an unnamed backend session");
            f.Page.DrainDispatcher();
            Check(f.Page.NewTabNavigations == 1 && !f.Page.NavigationWhileNativeAction && f.Http.Posts == 0,
                "new navigates only after native ownership settles, still without a backend POST");
        }
        foreach (var name in new[] { "session", "sessions" })
        {
            using var f = new Fixture();
            await f.Page.StageNative(OpenCodeComposerClientActionKind.ChooseSession, name);
            await f.Page.RunNative();
            Check(f.Page.HomeNavigations == 0 && f.Page.NewTabRequests == 0 && f.Http.Posts == 0,
                name + " stages the native home action and defers navigation without HTTP");
            f.Page.DrainDispatcher();
            Check(f.Page.HomeNavigations == 1 && f.Page.NewTabNavigations == 0 && !f.Page.NavigationWhileNativeAction,
                name + " activates only home, not the blank conversation page");
        }
        foreach (var scenario in new[] { "explicit", "inherited", "missing", "changed", "later-edit" })
        {
            using var f = new Fixture();
            if (scenario == "explicit") f.Model = "{\"id\":\"unavailable\",\"providerID\":\"provider\",\"variant\":\"old\"}";
            if (scenario == "missing") f.Default = "null";
            OpenCodeModelPickerDialog.Next = p => {
                Check(!f.Page.Snapshot.IsBusy && !f.Page.Snapshot.CanSubmit && !f.Page.SendEnabled,
                    "MP1 native model flyout keeps composer non-busy while preserving Send protection");
                Check(OpenCodeModelPickerDialog.LastSourceKey == f.Source.Identity, "normal picker receives captured stable source identity");
                Check(p.Rows.Single().ModelId == "catalog-id" && p.Rows.Single().Variants.Single() == "fast", "canonical catalog key and exact variant presented");
                Check(scenario == "explicit" ? p.Current is OpenCodeModelCurrent.Explicit { Available: false, Key.Variant: "old" }
                    : p.Current is OpenCodeModelCurrent.Inherited i && (i.Default is null) == (scenario == "missing"), "explicit unavailable/inherited/missing not substituted");
                if (scenario == "changed") f.Catalog = f.Catalog.Replace("\"fast\"", "\"slow\"");
                if (scenario == "later-edit") { f.Page.DrainView(); f.Page.Text("newer draft"); }
                return Task.FromResult(new OpenCodeModelPickerResult(OpenCodeModelPickerOutcome.Confirmed, new("provider", "catalog-id", "fast"), p));
            };
            await f.Page.StageNative(OpenCodeComposerClientActionKind.ChooseModel, "models"); await f.Page.RunNative();
            Check(f.Http.Posts == (scenario is "changed" or "later-edit" ? 0 : 1), $"changed displayed basis/draft cannot POST ({scenario}, posts={f.Http.Posts}, path={f.Http.Path}, notices={string.Join(";", f.Page.Messages)})");
            if (f.Http.Posts == 1) Check(f.LastMutationBody == "{\"model\":{\"id\":\"catalog-id\",\"providerID\":\"provider\",\"variant\":\"fast\"}}" && f.Page.Working == 0, "exact selection wire, acceptance not Working");
        }
        await ModelLoadOwnership();
        await NormalVariantChoices();
        await ModelLostReplyRecovery();
    }

    private static async Task ModelLostReplyRecovery()
    {
        foreach (var state in new[] { "matched", "different", "read-fails" })
        {
            using var f = new Fixture(); bool offline = state == "read-fails";
            f.Mutation = _ => { if (state == "matched") f.Model = "{\"id\":\"catalog-id\",\"providerID\":\"provider\",\"variant\":\"fast\"}"; throw new OpenCodeTransportException("test-only missing reply"); };
            f.OnGet = path => { if (offline && f.Http.Posts != 0 && path == "/api/session/ses_test") throw new OpenCodeTransportException("test-only read unavailable"); };
            OpenCodeModelPickerDialog.Next = p => Task.FromResult(new OpenCodeModelPickerResult(OpenCodeModelPickerOutcome.Confirmed, new("provider", "catalog-id", "fast"), p));
            await f.Page.StageNative(OpenCodeComposerClientActionKind.ChooseModel, "models");
            await f.Page.RunNative();
            Check(f.Http.Posts == 1 && await Unprotected(f) == !offline, "model lost reply is sent once; answered current match/difference releases, failed read retains");
            Check(f.Page.Messages.Single().StartsWith(state == "matched" ? "已切换模型" : state == "different" ? "模型没有切换" : "不知道模型有没有切换", StringComparison.Ordinal), "model result uses current-state copy: " + state);
            if (!offline) continue;
            Check(f.Page.OperationReread is not null, "failed model read offers the existing-style reread button");
            f.Page.Messages.Clear(); f.Page.TouchHistory(); await f.Page.OperationSettlement!;
            Check(f.Page.Messages.Count == 0 && !await Unprotected(f) && f.Http.Posts == 1, "later failed automatic read is silent within the visit and never replays model switch");
            offline = false; f.Model = "{\"id\":\"catalog-id\",\"providerID\":\"provider\",\"variant\":\"fast\"}";
            f.Page.TouchHistory(); await f.Page.OperationSettlement!;
            Check(await Unprotected(f) && f.Http.Posts == 1 && f.Page.Messages.Single().StartsWith("已切换模型", StringComparison.Ordinal), "next message-read automatically settles the exact retained model choice");
        }
        using (var f = new Fixture())
        {
            using (var lease = await OpenCodeInteractionGate.Shared.EnterAsync(f.Source.Identity, "ses_test"))
            { lease.BeginMutation("frm_not_model", NotificationNavigationKind.Form); lease.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown); }
            int reads = f.Http.Gets; f.Page.TouchHistory();
            Check(f.Http.Gets == reads && f.Page.OperationSettlement is null && !await Unprotected(f), "general control/composer auto-recovery never reads or releases a Form unknown");
        }
    }

    private static async Task RootReadRecovery()
    {
        foreach (var kind in new[] { SessionControlKind.RenameRoot, SessionControlKind.DeleteRoot, SessionControlKind.ArchiveRoot })
        foreach (var observation in new[] { "matched", "different", "failed" })
        {
            using var f = new Fixture(); f.Page.Text("keep this draft through root recovery");
            bool failed = observation == "failed", matched = observation == "matched";
            f.Http.Respond = (_, _) => Task.FromResult(failed ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : kind == SessionControlKind.DeleteRoot && matched
                    ? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{\"_tag\":\"SessionNotFoundError\",\"message\":\"not displayed\",\"sessionID\":\"ses_test\"}", Encoding.UTF8, "application/json") }
                    : Program.Json("{\"data\":{\"id\":\"ses_test\",\"projectID\":\"p\",\"cost\":0,\"tokens\":{},\"title\":\"" + (matched ? "new title" : "actual title")
                        + "\",\"time\":{\"created\":1,\"updated\":3" + (kind == SessionControlKind.ArchiveRoot && matched ? ",\"archived\":4" : "")
                        + "},\"location\":{\"directory\":\"/synthetic\"}}}"));
            using (var lease = await OpenCodeInteractionGate.Shared.EnterAsync(f.Source.Identity, "ses_test"))
            {
                var id = Guid.NewGuid(); lease.BeginSessionControl(id, kind, OpenCodeOperationRecovery.RootFingerprint("ses_test", kind, "new title"));
                lease.CompleteSessionControl(id, NotificationInteractionStatus.OutcomeUnknown);
            }
            int from = f.Http.Calls.Count; f.Page.TouchHistory(); await f.Page.OperationSettlement!;
            Check(f.Http.Calls.Skip(from).SequenceEqual(new[] { "GET /api/session/ses_test" }) && f.Http.Posts == 0
                && await Unprotected(f) == !failed && f.Page.Messages.Single().StartsWith(matched ? "已" : failed ? "不知道" : "没有", StringComparison.Ordinal),
                "next message read settles only the retained root operation with one exact read and notice: " + kind + "/" + observation);
            Check(f.Page.Snapshot.Text == "keep this draft through root recovery", "root recovery never clears or rebinds an unrelated composer draft");
            if (!failed) continue;
            Check(f.Page.OperationReread is not null, "failed automatic root read retains read-again action");
            failed = false; matched = true; f.Page.Messages.Clear(); f.Page.TouchHistory(); await f.Page.OperationSettlement!;
            Check(await Unprotected(f) && f.Http.Posts == 0 && f.Page.Messages.Single().StartsWith("已", StringComparison.Ordinal),
                "later automatic root read releases exact ID/kind without replay");
        }
    }

    private static async Task NormalVariantChoices()
    {
        await RootReadRecovery();
        // Independent strength dialog returns the existing model-choice contract. Exercise that
        // contract through the REAL normal Page preview/fingerprint/confirm/transport path;
        // native dialog gestures/rendering remain explicit doubles, not claimed as UI evidence.
        foreach (var scenario in new[] { "opaque", "default", "withdrawn", "owner-token", "owner-source", "cancel" })
        {
            using var f = new Fixture();
            f.Model = "{\"id\":\"catalog-id\",\"providerID\":\"provider\",\"variant\":\"high\"}";
            f.Catalog = Fixture.ModelInfo.Replace("[{\"id\":\"fast\"}]", "[{\"id\":\"high\"},{\"id\":\"extra_high\"}]");
            var wantedVariant = scenario == "default" ? null : "extra_high";
            OpenCodeModelPickerDialog.Next = p =>
            {
                Check(OpenCodeModelPickerDialog.LastSourceKey == f.Source.Identity, "normal strength preserves captured MRU source key: " + scenario);
                Check(p.Current is OpenCodeModelCurrent.Explicit { Key.ProviderId: "provider", Key.ModelId: "catalog-id", Key.Variant: "high" }, "normal strength starts from actual current model/provider/variant");
                var row = OpenCodeModelPresentation.CurrentRow(p)!;
                var strength = new OpenCodeModelPickerState(p);
                Check(strength.SelectModel(row.ProviderId, row.ModelId) && strength.SelectVariant(wantedVariant), "strength choice uses catalog-only original opaque ID or null");
                if (scenario == "withdrawn") f.Catalog = f.Catalog.Replace("extra_high", "xhigh");
                if (scenario == "owner-token") f.Page.LoseNormalPickerOwnership("token");
                if (scenario == "owner-source") f.Page.LoseNormalPickerOwnership("source");
                return Task.FromResult(scenario == "cancel"
                    ? new OpenCodeModelPickerResult(OpenCodeModelPickerOutcome.Cancelled, null, null)
                    : strength.TryFreezeConfirmation()!);
            };
            await f.Page.StageNative(OpenCodeComposerClientActionKind.ChooseModel, "models");
            await f.Page.RunNative();
            var accepted = scenario is "opaque" or "default";
            Check(f.Http.Posts == (accepted ? 1 : 0), "normal strength fresh-catalog/owner/cancel fence prevents mutation: " + scenario);
            if (accepted)
            {
                var expected = scenario == "default"
                    ? "{\"model\":{\"id\":\"catalog-id\",\"providerID\":\"provider\"}}"
                    : "{\"model\":{\"id\":\"catalog-id\",\"providerID\":\"provider\",\"variant\":\"extra_high\"}}";
                Check(f.LastMutationPath == "/api/session/ses_test/model" && f.LastMutationBody == expected,
                    "normal strength wire omits default/null and otherwise preserves exact variant spelling");
                Check(f.Page.Working == 0, "strength selection is not a send/Working transition");
            }
        }
    }

    private static async Task SidebarModelChoices()
    {
        foreach (var scenario in new[] { "model", "variant", "default", "withdrawn", "session-aba", "later-edit", "cancel" })
        {
            using var f = new Fixture();
            f.Model = "{\"id\":\"catalog-id\",\"providerID\":\"provider\",\"variant\":\"fast\"}";
            f.Page.Text("保留当前草稿");
            await f.Page.File();
            var before = f.Page.Snapshot;
            var modelOpens = 0;
            var variantOpens = 0;
            Task<OpenCodeModelPickerResult> Choose(OpenCodeModelPickerPresentation p)
            {
                Check(p.Current is OpenCodeModelCurrent.Explicit { Key.ModelId: "catalog-id", Key.Variant: "fast" }
                    && p.Rows.Single().Variants.SequenceEqual(new[] { "fast" }), "sidebar uses real session/catalog, not cached card selection");
                if (scenario == "withdrawn") f.Catalog = f.Catalog.Replace("fast", "slow");
                if (scenario == "session-aba") { f.Page.Switch("ses_other"); f.Page.Switch("ses_test"); }
                if (scenario == "later-edit") { f.Page.DrainView(); f.Page.Text("更新的草稿"); }
                return Task.FromResult(scenario == "cancel"
                    ? new OpenCodeModelPickerResult(OpenCodeModelPickerOutcome.Cancelled, null, null)
                    : new OpenCodeModelPickerResult(OpenCodeModelPickerOutcome.Confirmed, new("provider", "catalog-id", null), p));
            }
            OpenCodeModelPickerDialog.Next = p => { modelOpens++; return Choose(p); };
            OpenCodeVariantPickerDialog.Next = p => { variantOpens++; return Choose(p); };
            await f.Page.RunSidebarModel(scenario != "model");
            var accepted = scenario is "model" or "variant" or "default";
            Check(modelOpens == (scenario == "model" ? 1 : 0) && variantOpens == (scenario == "model" ? 0 : 1),
                "sidebar model/variant routes to its existing independent native picker: " + scenario);
            Check(f.Http.Posts == (accepted ? 1 : 0), "sidebar shares fresh catalog, draft and exact binding fences: " + scenario);
            if (accepted)
                Check(f.LastMutationPath == "/api/session/ses_test/model" && f.LastMutationBody == "{\"model\":{\"id\":\"catalog-id\",\"providerID\":\"provider\"}}",
                    "sidebar confirmation modifies only current session with null/default omitted");
            if (scenario != "session-aba")
                Check(f.Page.Snapshot.Text == (scenario == "later-edit" ? "更新的草稿" : before.Text)
                    && f.Page.Snapshot.Attachments.Count == before.Attachments.Count, "sidebar never injects slash text or discards files");
            Check(f.Page.Working == 0, "sidebar selection is not a send");
        }
    }

    private static async Task ModelLoadOwnership()
    {
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var history = OpenCodeRecentModels.Shared;
        var queue = typeof(OpenCodeRecentModels).GetField("_queue", flags)!.GetValue(history)!;
        var pending = typeof(OpenCodeRecentModels).GetField("_pending", flags)!;
        foreach (var loss in new[] { "source", "client", "session", "token", "revoked" })
        {
            using var f = new Fixture();
            await f.Page.StageNative(OpenCodeComposerClientActionKind.ChooseModel, "models");
            var release = Program.Signal<bool>();
            lock (queue) pending.SetValue(history, release.Task);
            var opens = 0;
            OpenCodeModelPickerDialog.Next = p => {
                opens++;
                return Task.FromResult(new OpenCodeModelPickerResult(OpenCodeModelPickerOutcome.Confirmed, new("provider", "catalog-id", "fast"), p));
            };
            var action = f.Page.RunNative();
            try
            {
                lock (queue) Check(!ReferenceEquals(pending.GetValue(history), release.Task), "production LoadAsync entered real queue before opening: " + loss);
                Check(!action.IsCompleted && opens == 0 && f.Http.Posts == 0, "picker waits for history load: " + loss);
                if (loss == "revoked") f.Source.Revoke();
                else f.Page.LoseNormalPickerOwnership(loss);
            }
            finally { release.TrySetResult(true); }
            await action;
            Check(opens == 0 && f.Http.Posts == 0, "load-await ownership loss cannot open or submit normal picker: " + loss);
        }
    }

    private static async Task NativeComboBoxChoices()
    {
        foreach (var variant in new string?[] { "fast", null, "opaque/not-offered" })
        {
            using var f = new Fixture();
            f.Model = "{\"id\":\"catalog-id\",\"providerID\":\"provider\",\"variant\":\"fast\"}";
            f.Page.Text("keep native combo draft");
            var opens = 0;
            OpenCodeModelPickerDialog.Next = p => { opens++; throw new Exception("ComboBox must not open a model flyout"); };
            OpenCodeVariantPickerDialog.Next = p => { opens++; throw new Exception("ComboBox must not open an effort flyout"); };
            await f.Page.RunComboBoxModel(new("provider", "catalog-id", variant));
            Check(opens == 0, "native ComboBox selection never opens a replacement flyout");
            Check(f.Http.Posts == (variant is null ? 1 : 0), "native ComboBox uses guarded coordinator; same/unoffered choice is no-op");
            if (variant is null)
                Check(f.LastMutationBody == "{\"model\":{\"id\":\"catalog-id\",\"providerID\":\"provider\"}}", "native ComboBox default commits true null/omitted variant");
            Check(f.Page.Snapshot.Text == "keep native combo draft" && f.Page.Working == 0, "native ComboBox preserves draft and never starts a send");
        }
    }
    // 撤回 / 恢复 on the page: no-file withdrawal is direct; file/unknown choices precede mutations and draft restoration.
    private const string FileStage = "{\"messageID\":\"msg_newer\",\"snapshot\":\"snap\",\"files\":["
        + "{\"file\":\"a.txt\",\"patch\":\"\",\"additions\":1,\"deletions\":0,\"status\":\"modified\"}]}";
    private static OpenCodeMessage Row(string id, string type, string? text = null) => new() { Id = "msg_" + id, Type = type, Text = text };
    private static OpenCodeMessage UserRow(string id) => Row(id, "user", id + " text");
    // A row the app sent in the user's name: every text part is marked synthetic, so it is drawn as a notice.
    private static OpenCodeMessage MachineRow(string id) => new()
    {
        Id = "msg_" + id, Type = "user", Text = BackgroundNotice,
        Content = new() { new() { Type = "text", Text = BackgroundNotice, Synthetic = true } },
    };
    private const string BackgroundNotice = "User requested that active blocking work be moved to the background.\n\nBackgrounded work:\n- subagent: Background work"
        + "\n\nThe backgrounded work is still unfinished. Move on to other work if you can. If there is nothing else useful to do, finish your response. Do not wait, sleep, poll, or report the backgrounded work as complete until a later completion notification is added to the conversation.";
    private static OpenCodeMessage[] Usual => new[] { UserRow("older"), Row("a1", "assistant"), UserRow("newer"), Row("a2", "assistant"), Row("idle", "idle") };
    private static async Task<bool> Unprotected(Fixture f)
    {
        using var lease = await OpenCodeInteractionGate.Shared.EnterAsync(f.Source.Identity, "ses_test");
        return lease.GetSessionControlProtection() is null && lease.CanControlSession() && lease.CanSubmitComposer();
    }
    private static string Notices(Fixture f) => string.Join(";", f.Page.Messages);
    private static HttpResponseMessage Refusal(int status, string tag, string extra = "")
        => new((HttpStatusCode)status) { Content = new StringContent("{\"_tag\":\"" + tag + "\",\"message\":\"not echoed\",\"sessionID\":\"ses_test\"" + extra + "}", System.Text.Encoding.UTF8, "application/json") };

    private static async Task UndoTargets()
    {
        // Which rows are his bubbles is the conversation view's decision (proven against the real view in
        // opencode-session-return); the policy only walks back to the newest one that has an id.
        Check(OpenCodeMessageRollbackPolicy.LatestRegularUserMessage(new[] { UserRow("a"), Row("b", "assistant", "x"), new OpenCodeMessage { Type = "user", Text = "no id" } },
                message => message.Type == "user")?.Id == "msg_a"
            && OpenCodeMessageRollbackPolicy.LatestRegularUserMessage(new[] { UserRow("a") }, _ => false) is null,
            "/undo takes the newest row the view calls his bubble; a row without an id cannot be named to the server");
        using (var f = new Fixture())
        {
            // /undo with a draft: the newest message the user sent goes; its text is added after one blank line.
            f.Page.ApplyHistory(Usual.ToList());
            int epoch = (int)f.Page.Epoch, refreshes = f.Page.Refreshes;
            await f.Undo("my draft");
            Check(f.Http.Posts == 1 && f.LastMutationPath == "/api/session/ses_test/revert/stage" && f.LastMutationBody == "{\"messageID\":\"msg_newer\"}",
                "one request, the message only, files left to the server: " + f.LastMutationBody + " posts=" + f.Http.Posts);
            Check(f.Since.SequenceEqual(new[] { "GET /api/session/ses_test/inbox", "GET /api/session/ses_test", "GET /api/session/ses_test/message", "POST /api/session/ses_test/revert/stage" })
                && f.RollbackQuestions == 0, "one queue/state/file-tail read, no dialog and one stage when the tail restores no file: " + string.Join(" ", f.Since));
            Check(f.Page.Snapshot.Text == "my draft\n\nnewer text" && f.Page.Messages.Count == 0,
                "text in the input box does not refuse 撤回; the withdrawn text follows it: [" + f.Page.Snapshot.Text + "] " + Notices(f));
            Check(f.Page.Epoch == epoch + 1 && f.Page.Boundary == "msg_newer" && f.Page.AckInvalidations == 1 && !f.Page.HistoryNeedsState && f.Page.Refreshes == refreshes + 1,
                "the accepted boundary is shown at once and the messages are read again");
            Check(await Unprotected(f), "nothing stays protected");
            // The refresh brings the same rows; they are cut at the boundary. A second /undo steps one message back.
            f.Page.ApplyHistory(Usual.ToList());
            Check(f.Page.VisibleIds.SequenceEqual(new[] { "msg_older", "msg_a1" }), "staged tail is not shown");
            await f.Undo("second draft");
            Check(f.Http.Posts == 2 && f.LastMutationBody == "{\"messageID\":\"msg_older\"}" && f.Page.Boundary == "msg_older"
                && f.Page.Snapshot.Text == "second draft\n\nolder text" && f.Page.Messages.Count == 0,
                "a second /undo steps back without a 恢复 between: " + f.LastMutationBody + " [" + f.Page.Snapshot.Text.Replace("\n", "|") + "] posts=" + f.Http.Posts + " " + Notices(f) + " " + string.Join(" ", f.Since));
        }
        using (var f = new Fixture())
        {
            // /undo skips rows the app sent in the user's name, however new they are.
            f.Page.ApplyHistory(new() { UserRow("older"), Row("a1", "assistant"), UserRow("newer"), MachineRow("notice"),
                new() { Id = "msg_init", Type = "user", Text = "SLIM_INTERNAL_INITIATOR continue" }, Row("idle", "idle") });
            await f.Undo();
            Check(f.LastMutationBody == "{\"messageID\":\"msg_newer\"}" && f.Page.Snapshot.Text == "newer text",
                "/undo takes the newest message the user sent himself, not a machine row: " + f.LastMutationBody);
        }
        using (var f = new Fixture())
        {
            // The menu of any of his bubbles: that message, not the newest one.
            f.Page.ApplyHistory(Usual.ToList());
            await f.MenuUndo("msg_older");
            Check(f.Http.Posts == 1 && f.LastMutationBody == "{\"messageID\":\"msg_older\"}" && f.Page.Boundary == "msg_older"
                && f.Page.Snapshot.Text == "older text" && f.Page.Messages.Count == 0, "an older message is a target: " + f.LastMutationBody + " " + Notices(f));
        }
        using (var f = new Fixture())
        {
            // His last message is on an older page: /undo reads back for it, one page at a time, and stops when found.
            f.Page.ApplyHistory(new() { MachineRow("n1"), Row("a9", "assistant"), Row("idle", "idle") }, "cursor-1");
            f.History = "{\"data\":[{\"id\":\"msg_a5\",\"type\":\"assistant\",\"time\":{\"created\":2}},{\"id\":\"msg_far\",\"type\":\"user\",\"time\":{\"created\":1},\"text\":\"far text\"}],\"cursor\":{\"next\":\"cursor-2\"}}";
            await f.Undo();
            Check(f.Reads("/message") == 2 && f.LastMutationBody == "{\"messageID\":\"msg_far\"}" && f.Page.Snapshot.Text == "far text",
                "one older page found the target; one fresh metadata page checked its files: reads=" + f.Reads("/message") + " " + f.LastMutationBody + " " + Notices(f));
        }
        using (var f = new Fixture())
        {
            f.Page.ApplyHistory(new() { MachineRow("n1"), Row("idle", "idle") }, "cursor-1");
            f.OnGet = path => { if (path.EndsWith("/message")) throw new HttpRequestException("synthetic older page failure"); };
            await f.Undo();
            Check(f.Http.Posts == 0 && f.Reads("/message") == 1 && f.Page.Messages.Last().StartsWith("没有撤回没能读到更早的消息", StringComparison.Ordinal),
                "one older page that cannot be read ends the search: no loop, nothing sent: " + Notices(f));
        }
        using (var f = new Fixture())
        {
            f.Page.ApplyHistory(new() { MachineRow("n1"), Row("a1", "assistant"), Row("idle", "idle") });
            await f.Undo();
            Check(f.Http.Posts == 0 && !f.Since.Any() && f.Page.Messages.Single() == "没有撤回这个会话里没有可以撤回的消息。",
                "a whole history without a message of his: said so, nothing sent: " + Notices(f));
        }
        using (var f = new Fixture())
        {
            await f.Undo();
            Check(f.Http.Posts == 0 && f.Page.Messages.Single() == "没有撤回消息还没有读完，请稍后再试。", "history not read yet is not called empty: " + Notices(f));
        }
    }

    private static async Task UndoWhileRunning()
    {
        using (var f = new Fixture { Busy = true })
        {
            f.Page.ApplyHistory(Usual.ToList()); f.Page.SetWorking();
            await f.Undo();
            Check(f.MutationPaths.SequenceEqual(new[] { "/api/session/ses_test/interrupt", "/api/experimental/session/ses_test/wait", "/api/session/ses_test/revert/stage" })
                && f.Page.Boundary == "msg_newer" && f.Page.Snapshot.Text == "newer text" && f.Page.Messages.Count == 0 && await Unprotected(f),
                "running: interrupt, wait, stage: " + string.Join(" ", f.MutationPaths) + " " + Notices(f));
        }
        using (var f = new Fixture { Busy = true })
        {
            // The page shows no run, the server has one. /undo stops it (its description says so) and goes on.
            f.Page.ApplyHistory(Usual.ToList());
            await f.Undo();
            Check(f.MutationPaths.Select(path => path[(path.LastIndexOf('/') + 1)..]).SequenceEqual(new[] { "stage", "interrupt", "wait", "stage" })
                && f.Page.Boundary == "msg_newer" && f.Page.Messages.Count == 0, "/undo on a run the page had not seen: " + string.Join(" ", f.MutationPaths));
        }
        using (var f = new Fixture { Busy = true })
        {
            // The menu said 撤回, not 停止运行并撤回: it does not stop a run its label did not announce.
            f.Page.ApplyHistory(Usual.ToList());
            await f.MenuUndo("msg_newer");
            Check(f.Http.Posts == 1 && f.Busy && f.Page.Boundary is null && f.Page.Snapshot.Text.Length == 0
                && f.Page.Messages.Single() == "没有撤回会话正在运行。再点一次会先停止运行。" && await Unprotected(f),
                "menu on a run the page had not seen: refused plainly, nothing stopped: " + Notices(f));
            // The sentence is kept: the next menu 撤回 in this session stops the run and goes through,
            // although the page still shows no run (its picture lags, or never shows it).
            f.Page.Messages.Clear();
            await f.MenuUndo("msg_older");
            Check(f.Since.Select(call => call[(call.LastIndexOf('/') + 1)..]).SequenceEqual(new[] { "inbox", "ses_test", "message", "stage", "ses_test", "interrupt", "wait", "stage" })
                && f.Page.Boundary == "msg_older" && f.Page.Snapshot.Text == "older text" && f.Page.Messages.Count == 0 && await Unprotected(f),
                "after that notice the next menu 撤回 stops the run first, as it said: " + string.Join(" ", f.Since) + " " + Notices(f));
            // A 撤回 that went through ends the leave: the next busy answer is the plain refusal again.
            f.Busy = true; f.Page.ApplyHistory(Usual.ToList());
            await f.MenuUndo("msg_older");
            Check(f.Since.Count() == 4 && f.Busy && f.Page.Messages.Single() == "没有撤回会话正在运行。再点一次会先停止运行。",
                "the leave to stop is used once: " + string.Join(" ", f.Since) + " " + Notices(f));
        }
        foreach (var forget in new[] { "another session", "the page saw the run end" })
        {
            using var f = new Fixture { Busy = true };
            f.Page.ApplyHistory(Usual.ToList());
            await f.MenuUndo("msg_newer");
            Check(f.Page.Messages.Single() == "没有撤回会话正在运行。再点一次会先停止运行。", "set up the notice: " + Notices(f));
            if (forget == "another session") { f.Page.Switch("ses_other"); f.Page.Switch("ses_test"); f.Page.ApplyHistory(Usual.ToList()); }
            else { f.Page.SetWorking(); f.Page.SetIdle(); }
            f.Page.Messages.Clear();
            await f.MenuUndo("msg_newer");
            Check(f.Since.Count() == 4 && f.Busy && f.Page.Boundary is null && f.Page.Messages.Single() == "没有撤回会话正在运行。再点一次会先停止运行。",
                "the leave to stop is forgotten when " + forget + ": nothing is stopped unannounced: " + string.Join(" ", f.Since) + " " + Notices(f));
        }
        using (var f = new Fixture { Busy = true, WakeAfterWait = true })
        {
            f.Page.ApplyHistory(Usual.ToList()); f.Page.SetWorking();
            await f.Undo();
            Check(f.MutationPaths.Count == 3 && f.Page.Boundary is null && f.Page.Snapshot.Text.Length == 0
                && f.Page.Messages.Single() == "没有撤回运行已经停止，但会话又开始运行了。请再试一次。" && await Unprotected(f),
                "409 after the wait: reported as busy, says the run was stopped, no loop: " + string.Join(" ", f.MutationPaths) + " " + Notices(f));
        }
        using (var f = new Fixture { Busy = true })
        {
            f.Page.ApplyHistory(Usual.ToList()); f.Page.SetWorking();
            f.Mutation = request => Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("/wait")
                ? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("Not Found") }
                : Program.Json("{\"interrupted\":true}"));
            await f.Undo();
            Check(f.MutationPaths.Count == 2 && f.Page.Messages.Single() == "没有撤回运行已经停止，但这个服务器不支持等待它结束。请再点一次撤回。" && await Unprotected(f),
                "a server without the wait route: ends after the stop, one wait, no stage: " + string.Join(" ", f.MutationPaths) + " " + Notices(f));
        }
        using (var f = new Fixture { Queued = 2, Busy = true })
        {
            f.Page.ApplyHistory(Usual.ToList()); f.Page.SetWorking();
            await f.Undo();
            Check(f.Http.Posts == 0 && f.Busy && f.Page.Messages.Single() == "没有撤回还有 2 条消息在排队。先在队列里撤回或发出它们，再来撤回。" && await Unprotected(f),
                "queued prompts refuse 撤回 before anything is stopped: " + Notices(f));
        }
        using (var f = new Fixture { Stage = "{\"messageID\":\"msg_newer\"}" })
        {
            // 恢复 never stops a run: refused on the page, no request.
            f.Page.AcceptHistory("msg_newer"); f.Page.SetWorking();
            await f.Redo();
            Check(f.Http.Posts == 0 && f.Stage is not null && f.Page.Messages.Single() == "没有恢复会话正在运行。先停止运行，再恢复。",
                "恢复 while running: " + Notices(f));
        }
    }

    private static async Task RollbackOutcomes()
    {
        foreach (var (status, tag, extra, notice) in new[] {
            (404, "MessageNotFoundError", ",\"messageID\":\"msg_newer\"", "没有撤回这条消息已不存在。"),
            (404, "SessionNotFoundError", "", "没有撤回找不到这个会话。"),
            (409, "SessionBusyError", "", "没有撤回会话正在运行。再点一次会先停止运行。") })
        {
            using var f = new Fixture(); f.Page.ApplyHistory(Usual.ToList()); var refreshes = f.Page.Refreshes;
            f.Mutation = _ => Task.FromResult(Refusal(status, tag, extra));
            await f.MenuUndo("msg_newer");
            Check(f.Http.Posts == 1 && f.Page.Messages.Single() == notice && !Notices(f).Contains("not echoed") && f.Page.Snapshot.Text.Length == 0
                && f.Page.Boundary is null && await Unprotected(f), tag + ": one plain notice, no state read needed, nothing locked: " + Notices(f));
            Check(f.Page.Refreshes - refreshes == (tag == "MessageNotFoundError" ? 1 : 0), "a message that is gone makes the page read the messages again");
        }
        foreach (bool staged in new[] { true, false })
        {
            // The reply is lost. The request is not sent again: the session state says whether it happened.
            using var f = new Fixture(); f.Page.ApplyHistory(Usual.ToList());
            f.Mutation = _ => { if (staged) f.Stage = FileStage; return Task.FromException<HttpResponseMessage>(new HttpRequestException("synthetic lost reply")); };
            await f.Undo("draft");
            Check(f.Http.Posts == 1 && f.Reads("/api/session/ses_test") == 2, "file pre-read, one stage, one settlement state read: " + string.Join(" ", f.Since));
            if (staged)
                Check(f.Page.Boundary == "msg_newer" && f.Page.Snapshot.Text == "draft\n\nnewer text" && f.Page.Messages.Count == 0
                    && f.Page.ObservedStage is { FileCount: 1 }, "it had happened: shown as done, text put back, no notice: " + Notices(f));
            else
                Check(f.Page.Boundary is null && f.Page.Snapshot.Text == "draft"
                    && f.Page.Messages.Single() == "没有撤回连接中断，会话里还没有这次撤回。如果服务器仍在处理，会话稍后会自己更新。",
                    "it had not happened: said so, without promising that it never will; the draft is as it was: " + Notices(f));
            Check(await Unprotected(f), "no lock either way");
        }
        using (var f = new Fixture())
        {
            f.Page.ApplyHistory(Usual.ToList());
            f.Mutation = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("{\"_tag\":\"UnknownError\",\"message\":\"not echoed\"}") });
            await f.MenuUndo("msg_newer");
            Check(f.Page.Messages.Single() == "没有撤回服务器改回文件时出错。消息没有撤回，但部分文件可能已经改动，请检查工作区。" && await Unprotected(f),
                "500 from the snapshot never says nothing changed: " + Notices(f));
        }
        foreach (bool staged in new[] { true, false })
        {
            // Reply lost and the state unreadable: unknown, with one button that reads again.
            using var f = new Fixture(); f.Page.ApplyHistory(Usual.ToList()); bool offline = false;
            f.OnGet = _ => { if (offline) throw new HttpRequestException("synthetic offline"); };
            f.Mutation = _ => { offline = true; if (staged) f.Stage = "{\"messageID\":\"msg_newer\"}"; return Task.FromException<HttpResponseMessage>(new HttpRequestException("synthetic lost reply")); };
            await f.Undo();
            Check(f.Page.Messages.Single() == "撤回结果未知没有收到回复，也没能读到会话状态。" && f.Page.Reread is not null && f.Page.HistoryNeedsState
                && f.Page.Snapshot.Text.Length == 0 && !await Unprotected(f), "unknown: said as unknown, with the button; protected meanwhile: " + Notices(f));
            var reread = f.Page.Reread!; f.Page.Reread = null; f.Page.Messages.Clear();
            await reread();
            Check(f.Http.Posts == 1 && f.Page.Messages.Single().StartsWith("撤回结果未知", StringComparison.Ordinal) && f.Page.Reread is not null && !await Unprotected(f),
                "reading again while offline: still unknown, the button is offered again, nothing was sent: " + Notices(f));
            offline = false; reread = f.Page.Reread!; f.Page.Messages.Clear(); f.Mutation = null;
            await reread();
            Check(f.Http.Posts == 1 && f.Page.UnknownDismissals == 1 && await Unprotected(f), "one read that answers settles it and frees the session; the stage was sent once in all");
            if (staged)
                Check(f.Page.Boundary == "msg_newer" && f.Page.Messages.Single() == "已撤回，文字没有放回输入框newer text",
                    "it had happened: the boundary is shown and the text is given in a notice (the act is long over): " + Notices(f));
            else
                Check(f.Page.Boundary is null && f.Page.Messages.Single() == "没有撤回连接中断，会话里还没有这次撤回。如果服务器仍在处理，会话稍后会自己更新。", "it had not happened: " + Notices(f));
        }
        using (var f = new Fixture())
        {
            // Typing while the request is under way does not cancel 撤回; the text is then shown, not written.
            f.Page.ApplyHistory(Usual.ToList());
            f.Mutation = _ => { f.Stage = "{\"messageID\":\"msg_newer\"}"; f.Page.DrainView(); f.Page.Text("typed meanwhile"); return Task.FromResult(Program.Json("{\"data\":" + f.Stage + "}")); };
            await f.Undo();
            Check(f.Http.Posts == 1 && f.Page.Boundary == "msg_newer" && f.Page.Snapshot.Text == "typed meanwhile"
                && f.Page.Messages.Single() == "已撤回，文字没有放回输入框newer text" && await Unprotected(f),
                "a draft that changed under the act is kept; the withdrawn text stays in view: " + Notices(f));
        }
        using (var f = new Fixture())
        {
            var withFile = new OpenCodeMessage { Id = "msg_file", Type = "user", Text = "see file",
                Files = JsonDocument.Parse("[{\"mime\":\"text/plain\",\"filename\":\"a.txt\",\"url\":\"file:///a.txt\"}]").RootElement };
            f.Page.ApplyHistory(new() { withFile, Row("idle", "idle") });
            await f.Undo();
            Check(f.Page.Snapshot.Text == "see file" && f.Page.Snapshot.Attachments.Count == 0
                && f.Page.Messages.Single() == "已撤回附件没有放回输入框，需要重新添加。", "text only comes back; attachments are named once: " + Notices(f));
        }
        using (var f = new Fixture { Stage = FileStage })
        {
            // 恢复: one DELETE, everything back, the input box untouched, no question even when files change back.
            f.Page.AcceptHistory("msg_newer");
            await f.Redo("keep");
            Check(f.Http.Posts == 1 && f.LastMutationPath == "/api/session/ses_test/revert" && f.Stage is null && f.Page.Boundary is null
                && f.Page.Snapshot.Text == "keep" && f.Page.Messages.Count == 0 && f.Page.ObservedStage is null && await Unprotected(f),
                "恢复 clears the whole stage without a prompt and without a draft write: " + Notices(f));
        }
        using (var f = new Fixture())
        {
            await f.Redo();
            Check(f.Http.Posts == 0 && f.Page.Messages.Single() == "没有恢复当前没有已撤回的消息。", "恢复 with nothing staged: " + Notices(f));
        }
        using (var f = new Fixture())
        {
            // 撤回 never settles a model operation. The general message-read recovery does, not the narrow revert path.
            f.Page.ApplyHistory(Usual.ToList());
            var modelOperation = Guid.NewGuid();
            using (var lease = await OpenCodeInteractionGate.Shared.EnterAsync(f.Source.Identity, "ses_test"))
            {
                lease.BeginSessionControl(modelOperation, SessionControlKind.SwitchModel, new string('A', 64));
                lease.CompleteSessionControl(modelOperation, NotificationInteractionStatus.OutcomeUnknown);
                lease.BeginMutation("frm_beside_model", NotificationNavigationKind.Form);
                lease.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown);
            }
            await f.MenuUndo("msg_newer");
            Check(f.Http.Posts == 0 && !f.Since.Any() && f.Page.Messages.Single() == "无法撤回这个会话还有一个操作没有收到结果，请先重新读取会话，核对那次操作后再试。",
                "an unresolved operation of another kind still blocks 撤回, and the text does not promise that it passes: " + Notices(f));
            f.Page.Messages.Clear(); int from = f.Http.Calls.Count;
            f.Page.TouchHistory(); await f.Page.OperationSettlement!;
            Check(f.Page.RetainedSettlement is null && f.Http.Calls.Skip(from).SequenceEqual(new[] { "GET /api/session/ses_test" })
                && f.Page.Messages.Single() == "模型没有切换现在用的还是原来的模型。如果刚才的请求稍后才到，会盖掉你之后的选择。",
                "history settles a retained model by one general current-model read and notice, never by the narrow revert path");
            using var settled = await OpenCodeInteractionGate.Shared.EnterAsync(f.Source.Identity, "ses_test");
            Check(settled.GetSessionControlProtection() is null && !settled.CanControlSession()
                && settled.GetProtectionStatus("frm_beside_model", NotificationNavigationKind.Form) == NotificationInteractionStatus.OutcomeUnknown,
                "general history recovery releases the exact model operation and leaves the neighboring Form unknown and its control refusal untouched");
        }
        await UnknownWhileAway();
        RevertBarModel();
    }

    // R8 and addition A: what the staged-revert bar says. Pure model; the control only draws it.
    private static void RevertBarModel()
    {
        static SessionControlRevert Stage(bool snapshot, params SessionControlRevertFile[] files)
            => new("msg_newer", null, snapshot, files.Length, new string('A', 64)) { Files = System.Collections.Immutable.ImmutableArray.Create(files) };
        var plain = OpenCodeRevertBarPresentation.Describe(2, Stage(true), running: false);
        Check(plain is { Summary: "已撤回 2 条消息", FilesLabel: null, Note: "发送下一条消息后，就不能再恢复了。", CanRestore: true, RestoreHint: null }
            && plain.Files.Count == 0 && plain.AccessibleName == "已撤回 2 条消息。发送下一条消息后，就不能再恢复了。",
            "a snapshot that changed no file: the count and the note, nothing about files: " + plain.Summary);
        var files = OpenCodeRevertBarPresentation.Describe(1, Stage(true, new("src/a.cs", "modified", 3, 1), new("docs/new.md", "deleted", 0, 12), new("old.txt", "added", 7, 0)), running: false);
        Check(files.Summary == "已撤回 1 条消息" && files.FilesLabel == "改回了 3 个文件" && files.FilesNotListed == 0
            && files.Files.SequenceEqual(new OpenCodeRevertBarFile[] { new("已改回", "src/a.cs", "+3 \u22121"), new("已删除", "docs/new.md", "+0 \u221212"), new("已放回", "old.txt", "+7 \u22120") })
            && files.AccessibleName == "已撤回 1 条消息，改回了 3 个文件。发送下一条消息后，就不能再恢复了。",
            "files changed back: how many, and for each what was done, its path and its +/-");
        // Addition A: a directory without a snapshot (not a git work tree). The server restored nothing; the bar must say so.
        var none = OpenCodeRevertBarPresentation.Describe(3, Stage(false), running: false);
        Check(none.Summary == "已撤回 3 条消息 · 这个目录没有文件快照，文件没有改回" && none.FilesLabel is null && none.Files.Count == 0
            && !none.AccessibleName.Contains("改回了", StringComparison.Ordinal), "no snapshot: never says files were changed back: " + none.Summary);
        // The stage is not known yet for this boundary (only the boundary was read): no claim about files either way.
        var unknown = OpenCodeRevertBarPresentation.Describe(1, null, running: false);
        Check(unknown is { Summary: "已撤回 1 条消息", FilesLabel: null } && !unknown.Summary.Contains("快照", StringComparison.Ordinal), "stage not read yet: the count only");
        Check(OpenCodeRevertBarPresentation.Describe(0, Stage(true), false).Summary == "已撤回这之后的内容", "no message of his among the withdrawn rows: no invented count");
        var running = OpenCodeRevertBarPresentation.Describe(1, Stage(true), running: true);
        Check(running is { CanRestore: false, RestoreHint: "先停止运行" }, "恢复 is refused while the session runs, and the button says what to do first");
        var many = OpenCodeRevertBarPresentation.Describe(1, Stage(true, Enumerable.Range(0, 130).Select(i => new SessionControlRevertFile("f" + i, "modified", 1, 1)).ToArray()), false);
        Check(many.FilesLabel == "改回了 130 个文件" && many.Files.Count == 100 && many.FilesNotListed == 30
            && OpenCodeRevertBarPresentation.NotListed(many.FilesNotListed) == "还有 30 个文件没有列出", "a long list is capped and says how many are not listed");
    }

    // Orchestrator ruling 1: a request that was sent is not aborted when the page moves on; nothing is said on the
    // screen that is shown by then; and an outcome nobody could read never stays invisible.
    private static async Task UnknownWhileAway()
    {
        foreach (var branch in new[] { "answers: staged", "answers: not staged", "fails" })
        {
            using var f = new Fixture(); f.Page.ApplyHistory(Usual.ToList()); bool offline = false;
            var sent = Program.Signal<bool>(); var response = Program.Signal<HttpResponseMessage>();
            f.OnGet = _ => { if (offline) throw new HttpRequestException("synthetic offline"); };
            f.Mutation = _ => { sent.TrySetResult(true); return response.Task; };
            f.Page.DrainView(); await f.Page.StageNative(OpenCodeComposerClientActionKind.Undo, "undo");
            var action = f.Page.RunNative(); await sent.Task.WaitAsync(TimeSpan.FromSeconds(5));
            // He opens another session while the stage is on its way; the reply is lost and the state cannot be read.
            f.Page.Switch("ses_other"); f.Page.Text("typed in the other session");
            offline = true; if (branch == "answers: staged") f.Stage = "{\"messageID\":\"msg_newer\"}";
            response.SetException(new HttpRequestException("synthetic lost reply")); await action;
            Check(f.Http.Posts == 1 && f.Page.Messages.Count == 0 && f.Page.Reread is null && f.Page.Snapshot.Text == "typed in the other session",
                branch + ": nothing is said or written in the session that is on screen by then: " + Notices(f));
            Check(!await Unprotected(f), branch + ": the outcome is unknown, so the session it belongs to stays protected");
            f.Page.TouchHistory();
            Check(f.Page.RetainedSettlement is null, branch + ": another session's reads do not touch it");

            // He comes back. The page reads that session's messages, finds the retained 撤回 and makes the one read.
            if (branch != "fails") offline = false;
            f.Mutation = null; f.Page.Text(""); f.Page.Switch("ses_test"); f.Page.ApplyHistory(Usual.ToList());
            f.Mark = f.Http.Calls.Count; f.Page.TouchHistory();
            Check(f.Page.RetainedSettlement is not null, branch + ": coming back starts the settlement read");
            await f.Page.RetainedSettlement!;
            Check(f.Http.Posts == 1 && f.Since.All(call => call.StartsWith("GET ", StringComparison.Ordinal)), branch + ": a read, never a send: " + string.Join(" ", f.Since));
            if (branch == "fails")
            {
                Check(f.Page.Messages.Single() == "撤回结果未知没有收到回复，也没能读到会话状态。" && f.Page.Reread is not null && !await Unprotected(f),
                    "the read failed: he is told, with the button, in the session it belongs to: " + Notices(f));
                // The next reads of the session try again without saying it a second time.
                f.Page.TouchHistory(); await f.Page.RetainedSettlement!;
                Check(f.Page.Messages.Count == 1, "said once per visit, not on every read: " + Notices(f));
                // The connection comes back: the next read settles it, the notice goes, the outcome is shown.
                offline = false; f.Page.Messages.Clear(); f.Page.TouchHistory(); await f.Page.RetainedSettlement!;
                Check(f.Page.UnknownDismissals == 1 && await Unprotected(f) && f.Page.Boundary is null
                    && f.Page.Messages.Single() == "没有撤回连接中断，会话里还没有这次撤回。如果服务器仍在处理，会话稍后会自己更新。",
                    "when the connection is back the next read settles it: " + Notices(f));
            }
            else if (branch == "answers: staged")
                Check(await Unprotected(f) && f.Page.Boundary == "msg_newer" && f.Page.Messages.Single() == "已撤回，文字没有放回输入框newer text"
                    && f.Page.Snapshot.Text.Length == 0, "it had happened: the boundary is shown, the session is free, the text is given in a notice: " + Notices(f));
            else
                Check(await Unprotected(f) && f.Page.Boundary is null
                    && f.Page.Messages.Single() == "没有撤回连接中断，会话里还没有这次撤回。如果服务器仍在处理，会话稍后会自己更新。",
                    "it had not happened: said so, the session is free: " + Notices(f));
            f.Page.TouchHistory();
            Check(f.Page.RetainedSettlement is { IsCompleted: true }, "nothing is retained any more: no further read is started");
        }
    }

    private static async Task RestorationAndOwnership()
    {
        RollbackConfirmationModel();
        await RollbackFileChoices();
        await UndoTargets();
        await UndoWhileRunning();
        await RollbackOutcomes();
        foreach (var scenario in new[] { "current", "edited", "binding-aba", "source-generation" })
        {
            using var f = new Fixture();
            await f.Page.StageNative(OpenCodeComposerClientActionKind.EditDraft, "editor", "initial"); await f.Page.RunNative();
            Check(f.Page.FullScreenOpens == 0 && f.Page.Snapshot.Text == "initial" && f.Http.Posts == 0,
                "editor relinquishes command ownership before the queued live-editor handoff");
            if (scenario == "edited") { f.Page.DrainView(); f.Page.Text("later"); }
            if (scenario == "binding-aba") { f.Page.Switch("ses_other"); f.Page.Switch("ses_test"); }
            if (scenario == "source-generation") f.Page.AdvanceSourceGeneration();
            f.Page.DrainDispatcher();
            Check(f.Page.FullScreenOpens == (scenario == "current" ? 1 : 0) && f.Http.Posts == 0,
                "actual queued full-screen editor handoff fences draft/binding/source and never sends: " + scenario);
            if (scenario is "current" or "edited")
                Check(f.Page.Snapshot.Text == (scenario == "edited" ? "later" : "initial"),
                    "live editor handoff does not replace or detach the draft text");
        }
    }
    private static async Task GuardsAndEpoch()
    {
        using (var f = new Fixture())
        {
            await f.Page.StageNative(OpenCodeComposerClientActionKind.EditDraft, "editor", "draft");
            await f.Page.SendLegacyDirect(); f.Page.Click();
            Check(f.Http.Posts == 0, "pending intent blocks actual send/button");
            f.Page.EndCatalogLifetime(); await f.Page.RunNative();
            Check(f.Http.Posts == 0, "expired view lifetime yields no action ticket");
        }
        using (var f = new Fixture())
        {
            f.Page.SetWorking();
            using (var lease = await OpenCodeInteractionGate.Shared.EnterAsync(f.Source.Identity, "ses_test"))
            { lease.BeginSessionControl(Guid.NewGuid(), SessionControlKind.SwitchModel, new string('A', 64)); }
            Check(!f.Page.ShouldStop(), "control slot blocks Stop UI probe");
            await f.Page.StopDirect(); f.Page.Text("prompt"); await f.Page.SendLegacyDirect();
            Check(f.Http.Posts == 0, "actual Stop and legacy sender enforce control slot");
        }
        using (var f = new Fixture())
        {
            await f.Page.StageNative(OpenCodeComposerClientActionKind.NewSession, "new");
            f.Source.Revoke(); await f.Page.RunNative();
            Check(f.Http.Posts == 0, "revoked source produces zero create POST");
        }
        using (var f = new Fixture())
        {
            var response = Program.Signal<HttpResponseMessage>(); f.Mutation = _ => response.Task;
            await f.Page.StageNative(OpenCodeComposerClientActionKind.NewSession, "new"); var action = f.Page.RunNative();
            f.Page.Switch("other"); response.SetResult(Program.Json("{\"data\":{\"id\":\"stale\"}}")); await action;
            Check(f.Page.Created is null && f.Page.Tracked == 0, "old create response cannot publish/navigate newer selection");
        }
        using (var f = new Fixture())
        {
            var read = f.Page.CaptureReadCheck(); var epoch = f.Page.Epoch;
            f.Page.AcceptHistory("newer");
            Check(!read() && f.Page.Epoch == epoch + 1, "same-session accepted history invalidates captured latest/older read");
            f.Page.ApplyHistory(new() { new() { Id = "older" }, new() { Id = "newer" }, new() { Id = "idle" } });
            Check(f.Page.VisibleIds.SequenceEqual(new[] { "older" }), "rollback boundary filters server-retained tail");
            f.Page.AcceptHistory(null); f.Page.ApplyHistory(new() { new() { Id = "older" }, new() { Id = "newer" } });
            Check(f.Page.VisibleIds.SequenceEqual(new[] { "older", "newer" }), "redo epoch permits restored whole history");
        }
        // Wave 5 G1: answering a question or replying to a permission (or settling via notification/gate)
        // never shows transient informational ack notices like "表单回答已提交"/"权限决定已提交"/"服务器已接受该决定";
        // genuine uncertain-outcome warnings and errors still show.
        using (var f = new Fixture())
        {
            f.Page.TestSettleInteraction(true, "frm_1", "表单回答已提交", "服务端已明确接受（HTTP 204）。");
            f.Page.TestSettleInteraction(false, "prm_1", "权限决定已提交", "服务端已明确接受（HTTP 204）：允许一次。");
            f.Page.TestSettleInteraction(true, "frm_2", "表单已取消", "服务端已明确接受取消（HTTP 204）。");
            Check(f.Page.Messages.Count == 0 && f.Page.RemovedInteractions == 3,
                "G1: SettleInteraction removes settled form/permission without showing transient informational ack notice");

            f.Page.TestHandleProtectedAtSubmit(isForm: true, "frm_dup", NotificationInteractionStatus.Duplicate, sessionProtected: false);
            f.Page.TestHandleProtectedAtSubmit(isForm: true, "frm_exp", NotificationInteractionStatus.Expired, sessionProtected: false);
            f.Page.TestHandleProtectedAtSubmit(isForm: false, "prm_dup", NotificationInteractionStatus.Duplicate, sessionProtected: false);
            f.Page.TestHandleProtectedAtSubmit(isForm: false, "prm_exp", NotificationInteractionStatus.Expired, sessionProtected: false);
            Check(f.Page.Messages.Count == 0 && f.Page.SuppressedInteractions == 4,
                "G1: AlreadySettled Duplicate/Expired suppresses interaction silently without transient info notice");

            f.Page.TestHandleProtectedAtSubmit(isForm: true, "frm_unk", NotificationInteractionStatus.OutcomeUnknown, sessionProtected: false);
            Check(f.Page.Messages.Count == 1 && f.Page.Messages[0].Contains("该表单受共享保护", StringComparison.Ordinal),
                "G1: genuine protection/uncertainty warning is still shown");
            f.Page.Messages.Clear();

            f.Page.TestApplyNavigationResult(
                new NotificationNavigationTarget(NotificationSource.OpenCode, "ses_test", "frm_nav_ok", "msg_1", NotificationNavigationKind.Form),
                new NotificationInteractionResult(NotificationInteractionStatus.Succeeded, "ok"));
            f.Page.TestApplyNavigationResult(
                new NotificationNavigationTarget(NotificationSource.OpenCode, "ses_test", "prm_nav_dup", "msg_1", NotificationNavigationKind.Permission),
                new NotificationInteractionResult(NotificationInteractionStatus.Duplicate, "dup"));
            f.Page.TestApplyNavigationResult(
                new NotificationNavigationTarget(NotificationSource.OpenCode, "ses_test", "frm_nav_exp", "msg_1", NotificationNavigationKind.Form),
                new NotificationInteractionResult(NotificationInteractionStatus.Expired, "exp"));
            Check(f.Page.Messages.Count == 0 && f.Page.SuppressedInteractions == 7,
                "G1: notification Succeeded/Duplicate/Expired suppresses interaction silently without '服务器已接受该决定' notice");

            f.Page.TestApplyNavigationResult(
                new NotificationNavigationTarget(NotificationSource.OpenCode, "ses_test", "frm_nav_unk", "msg_1", NotificationNavigationKind.Form),
                new NotificationInteractionResult(NotificationInteractionStatus.OutcomeUnknown, "unk"));
            Check(f.Page.Messages.Count == 1 && f.Page.Messages[0].Contains("提交结果未知", StringComparison.Ordinal),
                "G1: notification OutcomeUnknown warning is still shown");
        }
    }
}

namespace FluentCode.Pages
{
    public sealed partial class OpenCodePage
    {
        private readonly ScrollViewer MessageScroll = new();
        private readonly XamlRoot XamlRoot = new();
        private readonly Dictionary<string, string> _lastIdleBySession = new();
        private const int MaxScrollSettlePasses = 3;
        // Unrelated message-page presentation/metadata surface; the real binding/pagination partials compile.
        private readonly Dictionary<string, OpenCodeSessionInfo> _sessionItems = new(StringComparer.Ordinal);
        private bool TryGetSessionInfo(string id, out OpenCodeSessionInfo info) => _sessionItems.TryGetValue(id, out info!);
        private void AcceptArchivedSessionInfo(OpenCodeSessionInfo info) => _sessionItems[info.Id!] = info;
        private void UpdateArchivedSessionBanner() { } // WinUI archive banner is compiled by the assigned app build.
        private bool _isRefreshing, _refreshQueued, _refreshQueuedInitial, _refreshQueuedForceFollow, _refreshQueuedExplicit;
        internal object MessagePageDiagnostics => (_isRefreshing, _refreshQueued, _refreshQueuedInitial,
            _refreshQueuedForceFollow, _refreshQueuedExplicit, _firstMessagesLoading, _messagesResponseEmpty, _messagesLoadError);
        internal int AckInvalidations;
        internal string? Created => _sessionItems.Keys.LastOrDefault();
        internal int NewTabRequests;
        internal int NewTabNavigations;
        internal int HomeNavigations;
        internal bool NavigationWhileNativeAction;
        partial void RequestNewSessionTab()
        {
            NewTabRequests++;
            DispatcherQueue.TryEnqueue(() => { NewTabNavigations++; NavigationWhileNativeAction |= _nativeActionOwner is not null; });
        }
        internal int AgentOpens => _agentSelector.Opens;
        internal long Epoch => _messageHistoryEpoch;
        internal string? Boundary => _messageRevertBoundary;
        internal bool RollbackDialogPending => _nativeDialogPending && _nativeActionOwner is not null;
        internal IEnumerable<string?> VisibleIds => _conversationView.Last.Select(m => m.Id);
        internal async Task StageNative(OpenCodeComposerClientActionKind kind, string name, string args = "")
        {
            Text("/" + name + (args.Length == 0 ? "" : " " + args));
            await Controller.LoadCatalogAsync(Snapshot.Token, _composerView!.Lifetime);
            if (!_composerView.Choose(Snapshot.Token, Snapshot.CatalogHandle!, new OpenCodeComposerCommandIdentity.Client(kind))) throw new Exception("Could not stage " + name);
            DrainView();
        }
        internal Task RunNative() { var s = Snapshot; var t = s.ClientIntent is { } i ? Controller.TryTakeClientAction(s.Token, i.Id) : null; return t is null ? Task.CompletedTask : RunClientActionAsync(t); }
        internal Task RunSidebarModel(bool variantOnly) { var t = Controller.TryTakeModelPickerAction(Snapshot.Token); return t is null ? Task.CompletedTask : RunClientActionAsync(t, variantOnly); }
        internal Task RunComboBoxModel(OpenCodeModelChoiceKey choice) { var t = Controller.TryTakeModelPickerAction(Snapshot.Token); return t is null ? Task.CompletedTask : RunClientActionAsync(t, selectedChoice: choice); }
        internal void LoseNormalPickerOwnership(string loss)
        {
            if (loss == "source") _source = null;
            else if (loss == "client") _client = null;
            else if (loss == "session") Switch("ses_other");
            else if (loss == "token") { DrainView(); Text("changed while loading recents"); }
            else throw new ArgumentException(loss);
        }
        internal bool InvokeNative(OpenCodeComposerClientActionKind forgedDisplayKind) => _composerView!.Invoke(forgedDisplayKind);
        internal void EndCatalogLifetime() => _composerView!.EndLifetime();
        internal Task StopDirect() => InterruptSelectedSessionAsync();
        internal void DrainDispatcher() { while (DispatcherQueue.Queue.TryDequeue(out var callback)) callback(); }
        internal Func<bool> CaptureReadCheck() { var r = CaptureMessageHistoryRead(_client!, _selectedSessionId!); return () => IsCurrentMessageHistoryRead(r); }
        internal void AcceptHistory(string? boundary) => ResetAcceptedHistoryProjection(boundary);
        internal void ApplyHistory(List<OpenCodeMessage> rows, string? next = null) => ApplyRefreshedMessages(rows, next, true);
        // r29-u: the transcript menu's gesture on one of the user's bubbles.
        internal Task RunMenuUndo(string messageId)
        {
            var ticket = Controller.TryTakeRollbackAction(Snapshot.Token, undo: true);
            return ticket is null ? Task.CompletedTask : RunClientActionAsync(ticket, rollbackMessageId: messageId);
        }
        // UI seams of the "结果未知" notice and of the staged-revert bar: recorded, not drawn.
        internal Func<Task>? Reread;
        internal Func<Task>? OperationReread;
        internal Task? OperationSettlement => _operationRecoveryRead;
        partial void ShowOperationRecoveryNotice(string title, string message, Func<Task> reread) { Messages.Add(title + message); OperationReread = reread; }
        internal Func<Task<bool>>? CanPromptResend;
        internal Func<Task>? PromptResend;
        internal Func<Task>? OperationRelease;
        internal bool ReleaseConfirmed;
        internal int ReleaseConfirmations;
        internal Action? OnReleaseConfirmation;
        internal string? ReleaseRiskText;
        partial void ShowPromptRecoveryNotice(string title, string message, Func<Task> reread, Func<Task<bool>> canResend, Func<Task> resend, Func<Task>? release)
        { Messages.Add(title + message); OperationReread = reread; CanPromptResend = canResend; PromptResend = resend; OperationRelease = release; }
        partial void ShowUnknownOperationRecoveryNotice(string title, string message, Func<Task> reread, Func<Task>? release)
        { Messages.Add(title + message); OperationReread = reread; OperationRelease = release; }
        private partial Task<bool> ConfirmOperationReleaseAsync(string risk, CancellationToken ct)
        { ReleaseConfirmations++; ReleaseRiskText = risk; OnReleaseConfirmation?.Invoke(); return Task.FromResult(ReleaseConfirmed && !ct.IsCancellationRequested); }
        partial void DismissOperationRecoveryNotice() { OperationReread = null; OperationRelease = null; }
        internal int UnknownDismissals;
        internal SessionControlRevert? ObservedStage;
        partial void ShowRollbackUnknownNotice(string title, string message, Func<Task> reread) { Messages.Add(title + message); Reread = reread; }
        internal Task? RetainedSettlement => _retainedRollbackSettlement;
        // The production trigger: the page is about to read this session's messages.
        internal void TouchHistory() => CaptureMessageHistoryRead(_client!, _selectedSessionId!);
        internal void SetIdle() { _workingSessions.Remove(_selectedSessionId!); UpdateComposerButtons(); }
        partial void DismissRollbackUnknownNotice() => UnknownDismissals++;
        partial void OnRollbackStageObserved(SessionControlRevert? stage) => ObservedStage = stage;
        private void InvalidateViewAcknowledgement() => AckInvalidations++;
        private void CancelSessionOperations() => _sessionCts?.Cancel();
        private void UpdateEmptyState() { }
        // Viewport ACK is outside this composer harness; real cache Apply now requests that surface.
        private void NotifyViewAcknowledgementRendered(IReadOnlyList<OpenCodeMessage> rows, bool visible) { }
        private const bool _hostWindowVisible = false;
        private bool HostAttentionVisible => _hostWindowVisible; // This inert ACK boundary is never foreground.
        private void RefreshSessionStateUi() { }
        internal Task? NewSessionRefresh;
        internal Action? NewSessionBound;
        private Task SwitchToSessionAsync(string id, Action? onBound = null, bool forceDraftTransition=false)
        {
            Switch(id); onBound?.Invoke(); NewSessionBound?.Invoke();
            return NewSessionRefresh ?? Task.CompletedTask;
        }
        private OpenCodeComposerToken? _newSessionHandoffToken;
        private string? _newSessionCreatedId;
        private OpenCodeComposerBinding? _newSessionCreatedBinding;
        private OpenCodeComposerToken? _newSessionCreatedToken;
        private long _newSessionCreateEpoch;
        private TabViewItem? _newSessionTab;
        private static readonly object NewSessionTabTag = new();
        private bool _suppressTabSelection;
        private readonly TabsStub SessionTabs = new();
        private void EnterNewSessionLayout(TabViewItem? selected=null) {if(selected is not null)_newSessionTab=selected;EnterBlank();} // Native placement boundary; real handlers live in opencode-tabs.
        internal void OpenBlankTab() => OpenNewSessionTab();
        private bool _homeActive, _blankPickerPending;
        private string? _activeTabSessionId;
        private long _blankPickerEpoch;
        private string? _blankMetadataRuntime,_blankMetadataDirectory;
        private Guid _blankMetadataDraft,_blankMetadataSlotId;
        private string? _homeDefaultDirectory="/synthetic";
        private sealed class HomeStub { internal OpenCodeHomeProjectKey? SelectedProject; }
        private readonly HomeStub _homeView=new();
        private void RefreshBlankPreferenceLabels(){}
        private void ShowSourceWaiting(){} // Native connection/recovery visibility is outside this controller/page-transport harness.
        private void ShowHomePage(){HomeNavigations++;NavigationWhileNativeAction |= _nativeActionOwner is not null;} // Native Home selection tested by opencode-tabs.
        private void SetBlankComposerPlacement(bool blank){} // Native layout only.
        private void UpdateSessionTabsEmptyState(){} // Actual native actor/selection routing is source-linked in opencode-tabs.
        private Task LoadBlankMetadataAsync(OpenCodeBlankDraftPreferences basis,OpenCodeComposerToken token)=>Task.CompletedTask; // I/O boundary; real defaults loader tested by opencode-draft-slots.
        // Native placement/indicator boundary; actual retired actor handlers are linked in opencode-draft-slots.
        private sealed class SessionTabEntry(TabViewItem item){internal readonly TabViewItem Item=item;internal OpenCodeDraftSlotKey? DraftSlotKey;internal readonly TabStatusStub Status=new();}
        private sealed class TabStatusStub { internal void Clear(){} }
        private readonly Dictionary<string,SessionTabEntry> _sessionTabs=new();
        private readonly Dictionary<string,string> _sessionTitles=new();
        internal int OpenReconnectTabs => _sessionTabs.Count;
        internal void AddActiveReconnectTab()
        {
            var id = _selectedSessionId!;
            CreateSessionTab(id);
            _sessionTabs[id].DraftSlotKey = _activeDraftSlot?.Key;
            _activeTabSessionId = id;
            SelectSessionTabSilently(id);
        }
        internal void GapForReconnect()
        {
            SuspendDraftSlotForSourceGap();
            _source = null;
            _client = null;
            _selectedSessionId = null;
            _sourceGeneration++;
            BindComposer();
            DrainView();
        }
        internal void BindReconnectSource(OpenCodePageSource source, OpenCodeClient client)
        {
            if (!source.SharesDraftScope(_draftEpochSource)) InvalidateDraftSourceEpoch();
            _source = source;
            _sourceRevision = source.Revision;
            _client = client;
            _sourceGeneration++;
            EnsureDraftSourceEpoch(source);
            if (_activeTabSessionId is { } id) Switch(id);
            else BindComposer();
            DrainView();
        }
        private void SelectSessionTabSilently(string? id)=>SessionTabs.SelectedItem=_homeActive?null:id is not null&&_sessionTabs.TryGetValue(id,out var s)?s.Item:_newSessionTab;
        private void CreateSessionTab(string id,int insertAt=-1)
        {var t=new TabViewItem{Tag=id,Header=id,IsClosable=true};_sessionTabs[id]=new(t);SessionTabs.TabItems.Insert(insertAt<0?SessionTabs.TabItems.Count:Math.Clamp(insertAt,0,SessionTabs.TabItems.Count),t);}
        private void RemoveSessionTab(SessionTabEntry entry)
        {
            if(entry.DraftSlotKey is{} key&&_draftSlots.TryGetValue(key,out var data))ReleaseDraftSlot(data);
            var pair=_sessionTabs.FirstOrDefault(p=>ReferenceEquals(p.Value,entry));if(pair.Key is not null)_sessionTabs.Remove(pair.Key);
            _retiredSessionTabs.Remove(entry.Item);SessionTabs.TabItems.Remove(entry.Item);
        }
        private string _homeRuntimeSource = "synthetic-runtime";
        private readonly Dictionary<string, OpenCodeHomeProject> _homeProjects = new(StringComparer.Ordinal)
            { ["/synthetic"] = new(new("synthetic-runtime", "/synthetic"), "synthetic") };
        private OpenCodeBlankDraftPreferences? _blankPreferences;
        private IReadOnlyList<OpenCodeAgentInfo> _blankAgents = Array.Empty<OpenCodeAgentInfo>();
        private IReadOnlyList<OpenCodeModelInfo> _blankModels = Array.Empty<OpenCodeModelInfo>();
        private bool _blankModelChosen;
        private string? _blankPreferenceError;
        internal OpenCodeBlankDraftPreferences BlankPreferences => _blankPreferences!;
        internal void UseBlankSelection(OpenCodeBlankDraftPreferences value) => _blankPreferences = value.BlankSlotId==Guid.Empty?value with{BlankSlotId=_activeBlankSlotId??Guid.Empty}:value;
        internal void ResolveBlankDefaults(IReadOnlyList<OpenCodeAgentInfo> agents, IReadOnlyList<OpenCodeModelInfo> models,
            string? configuredAgent, OpenCodeModelRef? configuredModel, OpenCodeModelInfo? directoryModel,
            bool chosenModel = false, OpenCodeBlankDraftPreferences? basis = null)
        {
            _blankAgents = agents; _blankModels = models; _blankModelChosen = chosenModel;
            ApplyBlankDefaults(basis ?? _blankPreferences!, configuredAgent, configuredModel, directoryModel);
        }
        internal static string StrengthCaption(OpenCodeModelInfo model, OpenCodeModelRef selected) => BlankStrengthText(model, selected);
        private readonly Dictionary<(string SourceIdentity, Guid BlankSlotId), string?> _blankCreationResults = new();
        internal void SetupBlankPreferences(string directory = "/synthetic", string? agent = null, OpenCodeModelRef? model = null)
        {
            _homeProjects[directory] = new(new(_homeRuntimeSource, directory), directory);
            if(_activeDraftSlot is{} current&&current.Key.Directory!=directory)ChangeBlankSlotDirectory(directory);
            _blankPreferences = new(_homeRuntimeSource, Snapshot.Token.Draft, directory, agent, model){BlankSlotId=_activeBlankSlotId??Guid.Empty};
            if(_activeDraftSlot is{} slot){slot.DefaultsInitialized=true;slot.AgentPresentationDirectory=directory;} // Explicit default-metadata boundary; actual acceptance/labels are exercised in opencode-draft-slots.
        }
        internal void StaleBlankSource() => _homeRuntimeSource = Guid.NewGuid().ToString("N");
        internal void BlankSourceAba()
        {
            var source = _source;
            InvalidateDraftSourceEpoch();_source = null; _sourceGeneration++; BindComposer();
            _source = source; _sourceGeneration++; BindComposer();
            _homeRuntimeSource = Guid.NewGuid().ToString("N");
        }
        private string? _convertNewSessionTabTo { get; set; }
        partial void OnSessionContextSelected(string id){_homeActive=false;_newSessionDraftActive=false;}
        internal Task CreateBlankSession() => CreateSessionAndSubmitAsync(Snapshot.Token);
        private readonly OpenCodePermissionOverlay _permissionOverlay = new();
        private readonly InteractionsViewStub _interactionsView = new();
        private readonly Panel PermissionOverlayHost = new();
        private bool _sessionProtectionHint;
        internal int RemovedInteractions => _interactionsView.Removed;
        internal int SuppressedInteractions => _interactionsView.Suppressed;
        internal void TestSettleInteraction(bool isForm, string id, string title, string message) => SettleInteraction(isForm, id, title, message);
        internal void TestHandleProtectedAtSubmit(bool isForm, string id, FluentCode.Services.Notifications.NotificationInteractionStatus protection, bool sessionProtected)
        {
            if (isForm) HandleProtectedFormAtSubmit(id, protection, sessionProtected);
            else HandleProtectedPermissionAtSubmit(id, protection, sessionProtected);
        }
        internal void TestApplyNavigationResult(FluentCode.Services.Notifications.NotificationNavigationTarget target, FluentCode.Services.Notifications.NotificationInteractionResult result) => ApplyNavigationResult(result, target);
        internal int ComposerFocuses => Composer.Focuses;
        internal void SetPermissionDismissal(bool focused)
        {
            _composerCoveredByPermission = true; _permissionOverlay.Focused = focused;
            Composer.FocusState = FocusState.Unfocused; UpdateComposerButtons();
        }
        internal int DismissPermission() => SyncPermissionOverlay();
        private bool IsScrollContextCurrent(int page, int session, string? id) => _pageActive && page == _pageGeneration && session == _sessionGeneration && id == _selectedSessionId;
    }
}
namespace Microsoft.UI.Xaml.Controls
{
    public sealed class ListView { public object? SelectedItem; public int Focuses; public bool Focus(FocusState state) { Focuses++; return true; } }
    public sealed class TextBlock { public string Text = ""; }
    public enum ScrollingInteractionState { Idle }
    public sealed class ScrollViewer
    {
        public double VerticalOffset, ViewportHeight, ScrollableHeight;
        public ScrollingInteractionState State => ScrollingInteractionState.Idle;
        public event Action<ScrollViewer, object>? StateChanged { add { } remove { } }
        public void UpdateLayout() { }
        public void ChangeView(double? x, double? y, double? zoom, bool disableAnimation) { VerticalOffset = y ?? VerticalOffset; }
    }
}
namespace FluentCode.Pages.OpenCode
{
    internal static class OpenCodeRollbackConfirmationDialog
    {
        internal static Func<SessionRevertFileDecision, CancellationToken, Task<SessionRevertFileChoice>> Next = null!;
        internal static Task<SessionRevertFileChoice> ShowAsync(XamlRoot? root, SessionRevertFileDecision decision, CancellationToken ct = default)
            => Next(decision, ct);
    }
    internal sealed class OpenCodePermissionCard { }
    internal sealed partial class InteractionsViewStub
    {
        public readonly List<object> Children = new();
        internal int Removed;
        internal int Suppressed;
        internal void RemoveSettled(bool isForm, string id) => Removed++;
        internal void Suppress(bool isForm, string id) => Suppressed++;
        internal void MarkPermissionBlocked(string id, string detail) { }
        internal void MarkFormBlocked(string id, string detail) { }
        internal void FocusPermission(string id) { }
        internal void FocusForm(string id) { }
    }
    internal sealed class OpenCodePermissionOverlay
    {
        internal bool Focused;
        internal bool ContainsFocus() => Focused;
        internal int Sync(IEnumerable<OpenCodePermissionCard> cards)
        {
            int count = cards.Count();
            if (count == 0) Focused = false; // Detaching final presenter destroys its focus ancestry.
            return count;
        }
        internal void FocusCurrent() => Focused = true;
    }
    internal static class OpenCodeModelPickerDialog
    {
        internal static Func<OpenCodeModelPickerPresentation, Task<OpenCodeModelPickerResult>> Next = null!;
        internal static string? LastSourceKey;
        internal static Task<OpenCodeModelPickerResult> ShowAsync(XamlRoot root, OpenCodeModelPickerPresentation p, Func<Task<OpenCodeModelPickerPresentation?>> refresh, string? sourceKey = null, FrameworkElement? anchor = null,
            OpenCodeClient? favoriteClient = null, string? favoriteDirectory = null, CancellationToken favoriteCancellation = default)
        { LastSourceKey = sourceKey; return Next(p); }
    }
    internal static class OpenCodeVariantPickerDialog
    {
        internal static Func<OpenCodeModelPickerPresentation, Task<OpenCodeModelPickerResult>> Next = null!;
        internal static Task<OpenCodeModelPickerResult> ShowAsync(XamlRoot root, OpenCodeModelPickerPresentation p, FrameworkElement? anchor = null) => Next(p);
    }
    internal sealed class OpenCodeDraftEditorDialog
    {
        internal static Func<OpenCodeDraftEditorDialog, Func<string, OpenCodeDraftEditorApplyOutcome>, Task<OpenCodeDraftEditorResult>> Next = null!;
        internal bool Stale;
        internal void MarkStale() => Stale = true;
        internal int SelectionStart { get; private set; }
        internal int SelectionLength { get; private set; }
        internal Task<OpenCodeDraftEditorResult> ShowAsync(XamlRoot root, string initial, Func<string, OpenCodeDraftEditorApplyOutcome> apply, int selectionStart = 0, int selectionLength = 0)
        { SelectionStart = selectionStart; SelectionLength = selectionLength; return Next(this, apply); }
    }
}
