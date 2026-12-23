using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;

internal static partial class Program
{
    private static int _checks;
    private static readonly SessionControlDraft Empty = new("captured-empty-draft-token", true);
    private static readonly SessionControlRequest ModelRequest = new(SessionControlKind.SwitchModel, new("alias", "provider", "fast"));
    private static SessionRevertRequest Undo(string messageId = "msg_a", bool stopFirst = false, bool stopIfBusy = false)
        => new(SessionControlKind.StageRevert, messageId, stopFirst, stopIfBusy);
    private static readonly SessionRevertRequest Redo = new(SessionControlKind.ClearRevert);
    // Existing stop/reply/ownership cases model an explicit restore-files choice whenever the new pre-read asks.
    // RevertFileFlow.cs checks the actual dialog/no-dialog decisions and every supported choice separately.
    private static Task<SessionRevertResult> RevertWithRestoreChoice(OpenCodeSessionControlCoordinator coordinator,
        SessionControlOrigin origin, SessionRevertRequest request, Guid operationId, Func<SessionControlOrigin, bool> owns,
        CancellationToken ct = default)
        => coordinator.RevertAsync(origin, request, operationId, owns, ct,
            static (_, _) => Task.FromResult(SessionRevertFileChoice.RestoreFiles));
    private static bool Current(SessionControlOrigin origin) => !origin.Source.IsRevoked;
    private static void Check(bool value, string label) { _checks++; if (!value) throw new Exception("FAIL " + label); }
    private static async Task<T> Throws<T>(Func<Task> action, string label) where T : Exception
    {
        _checks++;
        try { await action(); } catch (T e) { return e; }
        throw new Exception("FAIL missing " + typeof(T).Name + ": " + label);
    }
    public static async Task Main()
    {
        await SessionExportTests();
        await SessionForkTests(); Console.WriteLine("PASS session fork: exact before/whole wire, nullable metadata, typed rejection, retained timeout/revocation, guarded page navigation/draft and actual menu commands.");
        RevertFilePolicy(); Console.WriteLine("PASS withdrawal file policy: complete no-file evidence goes directly; possible/unknown asks with only server-supported choices.");
        await RevertFileFlow(); Console.WriteLine("PASS withdrawal file flow: bounded all-tail reads, direct no-file path, file choices, failed preview/cancel fences, preserve validation and no replay.");
        await Wire(); Console.WriteLine("PASS group 1: strict wire, model alias/variant/default/null, typed errors, guarded zero HTTP.");
        await Controls(); Console.WriteLine("PASS group 2: model preview/confirmation/source, acceptance vs refresh, fail-closed protection.");
        await ModelRecovery(); Console.WriteLine("PASS model recovery: one bounded current-model read, match/difference release, read failure/later-page recovery, no replay or wrong-kind settlement.");
        await InterruptRecovery(); Console.WriteLine("PASS stop recovery: one current foreground read, stopped/running release, failed/unknown-type read retained, later exact recovery, no replay.");
        await ExplicitReleaseTests.Run();
        await RootRecovery(); Console.WriteLine("PASS root recovery: exact title/archive/typed missing-session read, match/difference release, unreadable/wrong-kind retention, later one-read recovery.");
        await Revert(); Console.WriteLine("PASS group 2b: 撤回/恢复 by message id: bounded file pre-read, stop-wait-stage, queue refusal, every missing reply settled by one state read, no retained lock.");
        await GeneralRetainedGate(); Console.WriteLine("PASS group 2c: exact retained control/composer resolution, paired evidence and read-only cross-page probe.");
        await GateAndContinuation(); Console.WriteLine("PASS group 3: exact lease and paired continuation, existing request isolation, one prompt/zero explicit commit.");
        await ContinuationWithoutAsking(); Console.WriteLine("PASS group 3b: a prompt after a files-free undo the page was showing is permitted unasked; every other stage, kind or observation still asks or is refused.");
        await Background(); Console.WriteLine("PASS group 4: session background wire, rejection/unknown gate and guarded origin.");
        await RootManagement(); Console.WriteLine("PASS group 5: real V2 root delete/rename, exact guard, rejection/unknown and stale metadata.");
        await PersistentSelections(); Console.WriteLine("PASS group 6: persistent subsequent-turn model/variant selection, authoritative accepted state and typed model rejection.");
        await RootSettlementAfterNavigation(); Console.WriteLine("PASS group 7: root mutation transport/settlement outlive canceled Home ownership without replay.");
        await OpenCodeAgentSelector.VerifyStateAsync();
        Console.WriteLine($"PASS {_checks} assertions; headless fake HTTP only, not Page/native/live proof.");
    }

    private static void RevertFilePolicy()
    {
        foreach (bool complete in new[] { false, true })
        foreach (bool running in new[] { false, true })
        foreach (bool previousKnown in new[] { false, true })
        foreach (bool candidateFiles in new[] { false, true })
        foreach (bool previousFiles in new[] { false, true })
        {
            var candidates = candidateFiles ? ImmutableArray.Create("src/b.cs", "src/a.cs", "src/b.cs") : ImmutableArray<string>.Empty;
            var previous = previousFiles ? ImmutableArray.Create("src/a.cs", "old.txt") : ImmutableArray<string>.Empty;
            var decision = SessionRevertFilePolicy.Evaluate(new(complete, running, candidates, previousKnown, previous));
            bool known = complete && !running && previousKnown;
            var expected = !known ? SessionRevertFileKnowledge.Unknown
                : candidateFiles || previousFiles ? SessionRevertFileKnowledge.PossibleFiles : SessionRevertFileKnowledge.NoFiles;
            Check(decision.Knowledge == expected && decision.RequiresConfirmation == (expected != SessionRevertFileKnowledge.NoFiles),
                "withdrawal asks unless the complete tail and previous stage prove an empty restore plan");
            Check(decision.CanKeepFiles == (previousKnown && !previousFiles),
                "files:false cannot promise to preserve previous-stage restored files, or an unread previous stage");
            var expectedPaths = known ? candidates.Concat(previous).Distinct(StringComparer.Ordinal).OrderBy(path => path, StringComparer.Ordinal)
                : Enumerable.Empty<string>();
            Check(decision.Files.SequenceEqual(expectedPaths), "all-turn and previous-stage paths are deduplicated; unknown has no invented count");
            Check(decision.Choices.SequenceEqual(!decision.RequiresConfirmation ? Array.Empty<SessionRevertFileChoice>()
                : decision.CanKeepFiles ? new[] { SessionRevertFileChoice.RestoreFiles, SessionRevertFileChoice.KeepFiles, SessionRevertFileChoice.Cancelled }
                : new[] { SessionRevertFileChoice.RestoreFiles, SessionRevertFileChoice.Cancelled }), "exact direct/restore/preserve/cancel choices");
        }
        var changedBack = SessionRevertFilePolicy.Evaluate(new(true, false, ImmutableArray.Create("changed-and-back.txt"), true, ImmutableArray<string>.Empty));
        Check(changedBack.Knowledge == SessionRevertFileKnowledge.PossibleFiles && changedBack.Files.Single() == "changed-and-back.txt",
            "a file changed and changed back remains a candidate, rather than disappearing like a net diff");
        var noSnapshots = SessionRevertFilePolicy.Evaluate(new(true, false, ImmutableArray<string>.Empty, true, ImmutableArray<string>.Empty));
        Check(!noSnapshots.RequiresConfirmation && noSnapshots.Choices.IsEmpty, "a complete tail without snapshot paths restores no file");
    }

    private static async Task RootManagement()
    {
        foreach (var kind in new[] { SessionControlKind.DeleteRoot, SessionControlKind.RenameRoot, SessionControlKind.ArchiveRoot, SessionControlKind.UnarchiveRoot })
        {
            using var server = new Server { Title = "actual title" }; using var client = server.Client();
            Task Send(Func<Action, bool> start) => kind switch
            {
                SessionControlKind.DeleteRoot => client.DeleteSessionGuardedAsync("ses_control", start),
                SessionControlKind.ArchiveRoot => client.ArchiveSessionGuardedAsync("ses_control", "/work space", start),
                SessionControlKind.UnarchiveRoot => client.UnarchiveSessionGuardedAsync("ses_control", "/work space", start),
                _ => client.RenameSessionGuardedAsync("ses_control", "new title", "/work space", start),
            };
            await Throws<OperationCanceledException>(() => Send(_ => false), "root guard denied");
            Check(server.Requests.Count == 0, "denied root guard has zero HTTP");
            await Send(Start);
            Check(server.Requests.Last().Method == (kind == SessionControlKind.DeleteRoot ? "DELETE" : "PATCH")
                && server.Requests.Last().Path == "/api/session/ses_control" && server.Requests.Last().Query == ""
                && server.LastBody == (kind switch { SessionControlKind.DeleteRoot => "", SessionControlKind.ArchiveRoot => "{\"archived\":true}",
                    SessionControlKind.UnarchiveRoot => "{\"archived\":false}", _ => "{\"title\":\"new title\"}" }),
                "exact V2 method/path/body/204 " + kind);
            foreach (var rejection in new[] { (400, "InvalidRequestError"), (401, "UnauthorizedError"), (404, "SessionNotFoundError") })
            {
                server.OnMutation = _ => Task.FromResult(Server.Json(rejection.Item1, Error(rejection.Item2)));
                Check((await Throws<OpenCodeSessionControlException>(() => Send(Start), "typed root rejection")).VerifiedPreEffect,
                    "known root rejection releases exact slot " + rejection.Item1);
            }
            server.OnMutation = _ => Task.FromResult(Server.Json(400, "{\"_tag\":\"InvalidRequestError\",\"message\":\"PRIVATE\",\"kind\":null,\"field\":\"title\"}"));
            Check((await Throws<OpenCodeSessionControlException>(() => Send(Start), "documented nullable error fields")).VerifiedPreEffect,
                "root InvalidRequest accepts only documented optional typed kind/field");
            server.OnMutation = _ => Task.FromResult(Server.Json(400, "{\"_tag\":\"InvalidRequestError\",\"message\":\"PRIVATE\",\"field\":123}"));
            Check(!(await Throws<OpenCodeSessionControlException>(() => Send(Start), "malformed error field")).VerifiedPreEffect, "malformed root rejection cannot release protection");
            if (kind is SessionControlKind.RenameRoot or SessionControlKind.ArchiveRoot or SessionControlKind.UnarchiveRoot)
            {
                server.OnMutation = _ => Task.FromResult(Server.Json(404, "{\"_tag\":\"LocationNotFoundError\",\"message\":\"PRIVATE\",\"location\":{\"directory\":\"/work space\"}}"));
                Check((await Throws<OpenCodeSessionControlException>(() => Send(Start), "documented rename location 404")).VerifiedPreEffect,
                    "rename location rejection must match captured actual directory");
                server.OnMutation = _ => Task.FromResult(Server.Json(404, "{\"_tag\":\"LocationNotFoundError\",\"message\":\"PRIVATE\",\"location\":{\"directory\":\"/foreign\"}}"));
                Check(!(await Throws<OpenCodeSessionControlException>(() => Send(Start), "foreign location 404")).VerifiedPreEffect,
                    "wrong-directory rejection retains protection");
            }
            server.OnMutation = _ => Task.FromResult(Server.Json(200, "{}"));
            await Throws<OpenCodeProtocolException>(() => Send(Start), "root success must be exactly 204, no Session.Info assumed");
        }
        foreach (var kind in new[] { SessionControlKind.DeleteRoot, SessionControlKind.RenameRoot, SessionControlKind.ArchiveRoot, SessionControlKind.UnarchiveRoot })
        foreach (var outcome in new[] { "accepted", "rejected", "unknown" })
        {
            using var server = new Server { Title = "actual title", Archived = kind == SessionControlKind.UnarchiveRoot };
            var gate = new OpenCodeInteractionGate(); var coordinator = new OpenCodeSessionControlCoordinator(gate); var origin = server.Origin();
            var request = new SessionControlRequest(kind, Directory: "/work space", ExpectedTitle: "actual title", NewTitle: "new title");
            var preview = await Preview(server, coordinator, origin, request);
            server.OnMutation = _ => outcome switch
            {
                "accepted" => Task.FromResult(Server.Json(204, "")),
                "rejected" => Task.FromResult(Server.Json(400, Error("InvalidRequestError"))),
                _ => throw new HttpRequestException("PRIVATE transport"),
            };
            var result = await coordinator.ConfirmAsync(preview, Guid.NewGuid(), Empty, Current, Current);
            Check(server.Mutations == 1 && result.Status == (outcome == "accepted" ? SessionControlStatus.Accepted
                : outcome == "rejected" ? SessionControlStatus.DefinitivelyRejected : SessionControlStatus.NotObserved), "single root mutation exact outcome/current-state settlement " + kind + outcome);
            using var lease = await gate.EnterAsync(origin.Source.Identity, origin.SessionId);
            Check(lease.CanControlSession() && lease.CanSubmitComposer(), "root reply loss with readable differing state releases only its exact slot");
            Check(outcome != "unknown" || result.Recovery?.Operation.Control?.Kind == kind && !result.ProtectionRetained, "distinct exact root kind carried through read-backed settlement");
        }
        using (var server = new Server { Title = "actual title" })
        {
            var coordinator = new OpenCodeSessionControlCoordinator(new()); var origin = server.Origin();
            var request = new SessionControlRequest(SessionControlKind.DeleteRoot, Directory: "/work space", ExpectedTitle: "actual title");
            var preview = await Preview(server, coordinator, origin, request);
            server.Title = "foreign rename";
            Check((await coordinator.ConfirmAsync(preview, Guid.NewGuid(), Empty, Current, Current)).Status == SessionControlStatus.ConfirmationRequired
                && server.Mutations == 0, "fresh server metadata must still match confirmed actual root title");
            server.Title = "actual title"; server.HasInbox = true;
            Check((await coordinator.PreviewAsync(origin, request, Empty, Current)).Status == SessionControlStatus.Ready && server.HistoryReads == 0,
                "installed remove handles pending execution; root management does not depend on idle or full message history");
            server.HasInbox = false; server.ParentId = "ses_parent";
            Check((await coordinator.PreviewAsync(origin, request, Empty, Current)).Status == SessionControlStatus.ConfirmationRequired, "root cannot become child while confirmation is open");
            server.ParentId = null; origin.Source.Revoke();
            Check((await coordinator.PreviewAsync(origin, request, Empty, Current)).Status != SessionControlStatus.Ready && server.Mutations == 0, "revoked root origin never starts a mutation");
        }
        using (var server = new Server { Title = "actual title" })
        {
            var coordinator = new OpenCodeSessionControlCoordinator(new()); var origin = server.Origin();
            var preview = await Preview(server, coordinator, origin, new(SessionControlKind.DeleteRoot, Directory: "/work space", ExpectedTitle: "actual title"));
            server.Model = "{\"id\":\"streaming-choice\",\"providerID\":\"provider\"}";
            server.Stage = "{\"messageID\":\"msg_changed\"}"; server.HasInbox = true; server.History = "streaming history not relevant";
            Check((await coordinator.ConfirmAsync(preview, Guid.NewGuid(), Empty, Current, Current)).AcceptanceKnown && server.Mutations == 1 && server.HistoryReads == 0,
                "execution/selection changes do not endlessly invalidate root delete's confirmed target identity/title/directory");
        }
    }

    private static async Task PersistentSelections()
    {
        foreach (var running in new[] { false, true })
        foreach (var variant in new string?[] { null, "fast" })
        {
            using var server = new Server { HasInbox = running, History = running ? "malformed streaming history" : Server.Page("") };
            var coordinator = new OpenCodeSessionControlCoordinator(new()); var origin = server.Origin();
            var request = new SessionControlRequest(SessionControlKind.SwitchModel, new("alias", "provider", variant));
            var preview = await Preview(server, coordinator, origin, request);
            var result = await coordinator.ConfirmAsync(preview, Guid.NewGuid(), Empty, Current, Current);
            Check(result.AcceptanceKnown && result.Observed?.Model == request.Model && server.Mutations == 1,
                "selection accepted by backend and authoritative Session.Info contains selected model/variant, running=" + running);
            Check(server.HistoryReads == 0 && !server.Requests.Any(r => r.Path.EndsWith("/inbox") || r.Path.EndsWith("/active")),
                "subsequent-turn selection never requires execution-idle/history preconditions");
        }
        foreach (var rejection in new[] { (400, "InvalidRequestError"), (401, "UnauthorizedError"), (404, "SessionNotFoundError") })
        {
            using var server = new Server(); var gate = new OpenCodeInteractionGate(); var origin = server.Origin();
            var coordinator = new OpenCodeSessionControlCoordinator(gate);
            var preview = await Preview(server, coordinator, origin, ModelRequest);
            server.OnMutation = _ => Task.FromResult(Server.Json(rejection.Item1, Error(rejection.Item2)));
            var result = await coordinator.ConfirmAsync(preview, Guid.NewGuid(), Empty, Current, Current);
            using var lease = await gate.EnterAsync(origin.Source.Identity, origin.SessionId);
            Check(result.Status == SessionControlStatus.DefinitivelyRejected && !result.ProtectionRetained && lease.CanControlSession(),
                "documented pre-effect model rejection does not become permanent unknown " + rejection.Item1);
        }
    }

    private static async Task RootSettlementAfterNavigation()
    {
        foreach (var outcome in new[] { "accepted", "rejected", "unknown" })
        {
            using var server = new Server { Title = "actual title" }; var gate = new OpenCodeInteractionGate();
            var coordinator = new OpenCodeSessionControlCoordinator(gate); var origin = server.Origin();
            var preview = await Preview(server, coordinator, origin, new(SessionControlKind.DeleteRoot, Directory: "/work space", ExpectedTitle: "actual title"));
            var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            server.OnMutation = _ => response.Task;
            using var pageLifetime = new CancellationTokenSource(); bool owner = true;
            var operation = coordinator.ConfirmAsync(preview, Guid.NewGuid(), Empty, _ => owner, _ => owner, pageLifetime.Token);
            Check(server.Mutations == 1, "delete started under current Home owner");
            owner = false; pageLifetime.Cancel();
            Check(!server.MutationToken.IsCancellationRequested, "navigation retires UI authority but does not abort a started DELETE transport");
            if (outcome == "unknown") response.SetException(new HttpRequestException("connection lost"));
            else response.SetResult(Server.Json(outcome == "accepted" ? 204 : 400, outcome == "accepted" ? "" : Error("InvalidRequestError")));
            var result = await operation;
            using var lease = await gate.EnterAsync(origin.Source.Identity, origin.SessionId);
            Check(result.Status == (outcome == "accepted" ? SessionControlStatus.Accepted : outcome == "rejected" ? SessionControlStatus.DefinitivelyRejected : SessionControlStatus.NotObserved)
                && lease.CanControlSession() && server.Mutations == 1,
                "exact started root operation settles after Home owner loss by known reply or one authoritative read, " + outcome);
        }
    }

    private static async Task Background()
    {
        using var server = new Server();
        using var client = server.Client();
        var calls = server.Mutations;
        await Throws<OperationCanceledException>(() => client.BackgroundGuardedAsync("ses_control", _ => false), "background denied guard");
        Check(server.Mutations == calls, "background rejected guard sends zero requests");
        await client.BackgroundGuardedAsync("ses_control", Start);
        Check(server.Requests.Last().Method == "POST" && server.Requests.Last().Path == "/api/session/ses_control/background"
            && server.LastBody == "" && server.Requests.Last().Query == "", "exact session-scoped bodyless background POST/204, no guessed tool or job ID");
        foreach (var rejection in new[] { (400, "InvalidRequestError"), (401, "UnauthorizedError"), (404, "SessionNotFoundError") })
        {
            server.OnMutation = _ => Task.FromResult(Server.Json(rejection.Item1, Error(rejection.Item2)));
            var error = await Throws<OpenCodeSessionControlException>(() => client.BackgroundGuardedAsync("ses_control", Start), "documented background rejection");
            Check(error.VerifiedPreEffect && error.StatusCode == rejection.Item1 && !error.ToString().Contains("PRIVATE"), "bounded typed background rejection " + rejection.Item1);
        }
        server.OnMutation = _ => Task.FromResult(Server.Json(200, "{}"));
        await Throws<OpenCodeProtocolException>(() => client.BackgroundGuardedAsync("ses_control", Start), "background requires exactly 204");
        var gate = new OpenCodeInteractionGate();
        var source = server.Origin().Source;
        var operation = Guid.NewGuid();
        using (var lease = await gate.EnterAsync(source.Identity, "ses_control"))
        {
            server.OnMutation = _ => throw new HttpRequestException("offline");
            await Throws<OpenCodeTransportException>(() => client.BackgroundGuardedAsync("ses_control", action => source.TryExecute(CancellationToken.None, () =>
            {
                lease.BeginSessionControl(operation, SessionControlKind.Background, new string('A', 64));
                action();
            })), "background ambiguous transport");
        }
        using (var lease = await gate.EnterAsync(source.Identity, "ses_control"))
        {
            Check(!lease.CanControlSession() && !lease.CanSubmitComposer() && lease.GetSessionControlProtection()?.Kind == SessionControlKind.Background,
                "ambiguous background retains distinct control protection; duplicate and composer cannot proceed");
            Check(lease.CanSubmit("frm_other", NotificationNavigationKind.Form), "background protection does not suppress unrelated form responses");
        }
        source.Revoke();
        calls = server.Mutations;
        await Throws<OperationCanceledException>(() => client.BackgroundGuardedAsync("ses_control", action => source.TryExecute(CancellationToken.None, action)), "revoked source background");
        Check(server.Mutations == calls, "revoked source starts zero background mutations");
    }

    private static async Task Wire()
    {
        using var server = new Server(); using var client = server.Client();
        var models = await client.GetSelectableModelsAsync("/work space");
        var offered = models.Models.Single();
        foreach (var variants in new[] { System.Collections.Immutable.ImmutableArray<string>.Empty, offered.Variants })
        {
            var catalog = offered with { Variants = variants };
            Check(catalog.Offers(new("alias", "provider")), "omitted variant offers base model regardless of variant list");
            Check(catalog.Offers(new("alias", "provider", "default")), "canonical session default is equivalent to omitted base variant");
            Check(!catalog.Offers(new("alias", "provider", "unlisted")), "unlisted named variant remains unavailable");
            Check(!catalog.Offers(new("alias", "provider", "Default")), "default equivalence does not invent case-insensitive aliases");
            Check(!(catalog with { Enabled = false }).Offers(new("alias", "provider", "default")), "default equivalence cannot enable disabled model");
            Check(!catalog.Offers(new("other", "provider", "default")) && !catalog.Offers(new("alias", "other", "default")), "default equivalence preserves model/provider identity");
        }
        Check(offered.Offers(new("alias", "provider", "fast")), "listed named variant still available");
        Check(models.Directory == "/work space" && models.Models.Single().Id == "alias", "authoritative directory/catalog alias");
        Check(models.Models[0].ModelId == "provider-facing" && models.Models[0].Variants.SequenceEqual(new[] { "fast" }), "provider model ID kept distinct");
        Check(Uri.UnescapeDataString(server.Requests.Last().Query) == "?location[directory]=/work space", "deepObject directory query");
        Check((await client.GetDefaultModelAsync("/work space")).Model?.Id == "alias", "default is complete Model.Info");
        server.Default = "null";
        Check((await client.GetDefaultModelAsync("/work space")).Model is null, "default null means none");
        server.Default = "{\"id\":\"alias\",\"providerID\":\"provider\"}";
        await Throws<OpenCodeProtocolException>(() => client.GetDefaultModelAsync("/work space"), "default ref not info");
        Check((await client.GetSessionControlStateAsync("ses_control")).Model is null, "absent selection inherits");
        server.Model = "null";
        await Throws<OpenCodeProtocolException>(() => client.GetSessionControlStateAsync("ses_control"), "wire-null selection is malformed");
        server.Model = "{\"id\":\"unavailable\",\"providerID\":\"old\"}";
        Check((await client.GetSessionControlStateAsync("ses_control")).Model?.Id == "unavailable", "explicit unavailable survives projection");
        server.Model = null;
        int requests = server.Requests.Count, starts = 0;
        await Throws<OperationCanceledException>(() => client.SwitchModelGuardedAsync("ses_control", new("alias", "provider"), a => { starts++; return false; }), "declined guard");
        Check(server.Requests.Count == requests && starts == 1, "guard zero HTTP");
        await Throws<ArgumentException>(() => client.SwitchModelGuardedAsync("ses_control", new("", "provider"), a => { starts++; a(); return true; }), "invalid ref before guard");
        Check(starts == 1 && server.Requests.Count == requests, "validation zero guard zero HTTP");
        await client.SwitchModelGuardedAsync("ses_control", new("alias", "provider"), Start);
        Check(server.LastBody == "{\"model\":{\"id\":\"alias\",\"providerID\":\"provider\"}}", "base omits variant; not modelID");
        await client.SwitchModelGuardedAsync("ses_control", new("alias", "provider", "fast"), Start);
        Check(server.LastBody.Contains("\"variant\":\"fast\"", StringComparison.Ordinal), "explicit variant ID");
        var stage = await client.StageRevertGuardedAsync("ses_control", "msg_a", Start);
        Check(stage.MessageId == "msg_a" && server.LastBody == "{\"messageID\":\"msg_a\"}", "stage body names the message and leaves files out: " + server.LastBody);
        Check(!stage.HasSnapshot && stage.Files.IsEmpty && stage.FileCount == 0, "a stage without a snapshot put no file back");
        server.OnMutation = _ => Task.FromResult(Server.Json(200, "{\"data\":" + FileStage + "}"));
        stage = await client.StageRevertGuardedAsync("ses_control", "msg_a", Start);
        Check(stage.HasSnapshot && stage.FileCount == 1 && stage.Files.Single() == new SessionControlRevertFile("a.txt", "modified", 1, 0),
            "the files the server put back are kept as path, status, additions and deletions; the patch is not kept");
        server.OnMutation = _ => Task.FromResult(Server.Json(200, "{\"data\":" + FileStage.Replace("modified", "renamed") + "}"));
        await Throws<OpenCodeProtocolException>(() => client.StageRevertGuardedAsync("ses_control", "msg_a", Start), "unknown file status");
        server.OnMutation = null;
        await client.ClearRevertGuardedAsync("ses_control", Start);
        Check(server.Requests.Last().Method == "DELETE" && server.LastBody == "", "whole-stage DELETE has no body");

        foreach (var item in new[] {
            (409, "SessionBusyError", SessionControlErrorKind.SessionBusy, true),
            (404, "SessionNotFoundError", SessionControlErrorKind.SessionNotFound, true),
            (404, "MessageNotFoundError", SessionControlErrorKind.MessageNotFound, true),
            (400, "InvalidRequestError", SessionControlErrorKind.InvalidRequest, false),
            (401, "UnauthorizedError", SessionControlErrorKind.Unauthorized, true),
            (404, "OtherError", SessionControlErrorKind.Unclassified, false) })
        {
            server.OnMutation = _ => Task.FromResult(Server.Json(item.Item1, Error(item.Item2)));
            var error = await Throws<OpenCodeSessionControlException>(() => client.StageRevertGuardedAsync("ses_control", "msg_a", Start), item.Item2);
            Check(error.Kind == item.Item3 && error.VerifiedPreEffect == item.Item4 && !error.ToString().Contains("PRIVATE"), "typed exact sanitized error " + item.Item2);
        }
        server.OnMutation = _ => Task.FromResult(Server.Json(409, Error("SessionBusyError")));
        var busy = await Throws<OpenCodeSessionControlException>(() => client.SwitchModelGuardedAsync("ses_control", new("alias", "provider"), Start), "undocumented model 409");
        Check(!busy.VerifiedPreEffect, "model busy is native policy, not server pre-effect contract");
        server.OnMutation = _ => Task.FromResult(Server.Json(404, Error("SessionNotFoundError").Replace("ses_control", "ses_other")));
        Check(!(await Throws<OpenCodeSessionControlException>(() => client.ClearRevertGuardedAsync("ses_control", Start), "error owner mismatch")).VerifiedPreEffect, "wrong owner retains unknown");
        server.OnMutation = _ => Task.FromResult(Server.Json(404, Error("SessionNotFoundError").Replace("\"_tag\"", "\"unexpected\":true,\"_tag\"")));
        Check(!(await Throws<OpenCodeSessionControlException>(() => client.ClearRevertGuardedAsync("ses_control", Start), "malformed documented error")).VerifiedPreEffect,
            "extra fields cannot masquerade as a verified pre-effect rejection");
        server.OnMutation = _ => Task.FromResult(Server.Json(200, "{\"data\":{\"messageID\":\"msg_other\"}}"));
        await Throws<OpenCodeProtocolException>(() => client.StageRevertGuardedAsync("ses_control", "msg_a", Start), "malformed/mismatched accepted body");
        server.OnMutation = _ => Task.FromResult(Server.Json(404, Error("MessageNotFoundError").Replace("msg_a", "msg_other")));
        Check(!(await Throws<OpenCodeSessionControlException>(() => client.StageRevertGuardedAsync("ses_control", "msg_a", Start), "another message's 404")).VerifiedPreEffect,
            "a MessageNotFound that names another message is not this request's refusal");
        server.OnMutation = _ => Task.FromResult(Server.Json(404, Error("MessageNotFoundError")));
        Check(!(await Throws<OpenCodeSessionControlException>(() => client.ClearRevertGuardedAsync("ses_control", Start), "clear has no message")).VerifiedPreEffect,
            "MessageNotFound is a plain refusal only for a stage");
        server.OnMutation = _ => Task.FromResult(Server.Json(200, "{}"));
        await Throws<OpenCodeProtocolException>(() => client.ClearRevertGuardedAsync("ses_control", Start), "clear requires 204");
        // The wait route answers 204 when nothing runs. It is experimental: a server without it is not a missing session.
        server.OnMutation = null; int mutations = server.Mutations;
        Check(await client.WaitForIdleAsync("ses_control") == SessionWaitOutcome.Idle
            && server.Requests.Last() is { Method: "POST", Path: "/api/experimental/session/ses_control/wait", Query: "" } && server.LastBody == "",
            "wait is a bodyless POST to the experimental route");
        Check(server.Mutations == mutations + 1, "the fake counts the wait as a non-GET request");
        foreach (var (status, body, expected) in new[] {
            (404, Error("SessionNotFoundError"), SessionWaitOutcome.SessionNotFound),
            (404, "Not Found", SessionWaitOutcome.Unsupported),
            (404, "{\"error\":\"no such route\"}", SessionWaitOutcome.Unsupported),
            (404, Error("SessionNotFoundError").Replace("ses_control", "ses_other"), SessionWaitOutcome.Unsupported),
            (405, "", SessionWaitOutcome.Unsupported), (501, "", SessionWaitOutcome.Unsupported),
            (503, "{\"_tag\":\"ServiceUnavailableError\",\"message\":\"x\"}", SessionWaitOutcome.Failed),
            (200, "{}", SessionWaitOutcome.Failed) })
        {
            server.OnMutation = _ => Task.FromResult(Server.Json(status, body));
            var outcome = await client.WaitForIdleAsync("ses_control");
            Check(outcome == expected, "wait " + status + " " + body + " -> " + outcome);
        }
        server.OnMutation = _ => throw new HttpRequestException("PRIVATE transport");
        Check(await client.WaitForIdleAsync("ses_control") == SessionWaitOutcome.Failed, "wait transport failure is a failure, not an exception");
        using (var cancelled = new CancellationTokenSource())
        {
            server.OnMutation = async _ => { cancelled.Cancel(); await Task.Delay(Timeout.Infinite, cancelled.Token); return Server.Json(204, ""); };
            await Throws<OperationCanceledException>(() => client.WaitForIdleAsync("ses_control", cancelled.Token), "the caller's cancellation is not a timeout");
        }
        server.OnMutation = null;
    }

    private static async Task<SessionControlPreview> Preview(Server server, OpenCodeSessionControlCoordinator coordinator,
        SessionControlOrigin origin, SessionControlRequest? request = null)
    {
        var result = await coordinator.PreviewAsync(origin, request ?? ModelRequest, Empty, Current);
        Check(result.Status == SessionControlStatus.Ready && result.Preview is not null, "ready preview " + result.Status);
        Check(server.Mutations == 0, "preview never mutates");
        return result.Preview!;
    }

    private static async Task Controls()
    {
        // 撤回 / 恢复 no longer go through a preview: the two-step API refuses them outright.
        using (var server = new Server())
        {
            var coordinator = new OpenCodeSessionControlCoordinator(new());
            foreach (var kind in new[] { SessionControlKind.StageRevert, SessionControlKind.ClearRevert })
                await Throws<ArgumentException>(() => coordinator.PreviewAsync(server.Origin(), new(kind), Empty, Current), "revert kinds have one entry: RevertAsync");
            Check(server.Requests.Count == 0, "refused before any request");
        }
        using (var server = new Server { Model = "{\"id\":\"gone\",\"providerID\":\"old\"}" })
        {
            var coordinator = new OpenCodeSessionControlCoordinator(new()); var origin = server.Origin();
            var preview = await Preview(server, coordinator, origin, ModelRequest);
            Check(preview.ExplicitModelUnavailable && preview.Inherited is null && !server.Requests.Any(r => r.Path.EndsWith("/default")), "explicit unavailable never inherits");
            server.FailRefresh = true;
            var result = await coordinator.ConfirmAsync(preview, Guid.NewGuid(), Empty, Current, Current);
            Check(result.Status == SessionControlStatus.Accepted && result.AcceptanceKnown && result.Observed is null && !result.ProtectionRetained, "204 retained across failed display GET");
        }
        using (var server = new Server())
        {
            var coordinator = new OpenCodeSessionControlCoordinator(new()); var origin = server.Origin();
            var bad = new SessionControlRequest(SessionControlKind.SwitchModel, new("provider-facing", "provider", "invented"));
            Check((await coordinator.PreviewAsync(origin, bad, Empty, Current)).Status == SessionControlStatus.Blocked && server.Mutations == 0, "alias/variant membership fails closed");
            var preview = await Preview(server, coordinator, origin);
            Check((await coordinator.ConfirmAsync(preview, Guid.NewGuid(), new("later-typing", false), Current, Current)).Status == SessionControlStatus.ConfirmationRequired && server.Mutations == 0, "later typing never uses fresh token");
        }
        foreach (bool documented in new[] { false, true })
        {
            // A verified rejection releases directly; an ambiguous rejection is settled by the current model read.
            using var server = new Server(); var gate = new OpenCodeInteractionGate(); var coordinator = new OpenCodeSessionControlCoordinator(gate); var origin = server.Origin();
            var preview = await Preview(server, coordinator, origin);
            server.OnMutation = _ => Task.FromResult(Server.Json(documented ? 400 : 409, Error(documented ? "InvalidRequestError" : "SessionBusyError")));
            var result = await coordinator.ConfirmAsync(preview, Guid.NewGuid(), Empty, Current, Current);
            Check(result.Status == (documented ? SessionControlStatus.DefinitivelyRejected : SessionControlStatus.NotObserved) && !result.ProtectionRetained, "verified rejection or authoritative differing-model read clears exact slot");
            using var lease = await gate.EnterAsync(origin.Source.Identity, origin.SessionId);
            Check(lease.CanControlSession() && lease.CanSubmit("frm_next", NotificationNavigationKind.Form), "settlement releases control without changing Form protection");
        }
        using (var server = new Server())
        {
            var gate = new OpenCodeInteractionGate(); var coordinator = new OpenCodeSessionControlCoordinator(gate); var origin = server.Origin();
            var preview = await Preview(server, coordinator, origin);
            server.OnMutation = _ => Task.FromResult(Server.Json(200, "{\"data\":{}}"));
            server.FailRefresh = true;
            Check((await coordinator.ConfirmAsync(preview, Guid.NewGuid(), Empty, Current, Current)).ProtectionRetained, "malformed model reply AND unreadable current model keep protection");
            int before = server.Requests.Count;
            Check((await coordinator.PreviewAsync(origin, ModelRequest, Empty, Current)).Status == SessionControlStatus.Blocked && server.Requests.Count == before,
                "an unreadable model outcome is not replayed or unlocked by a preview");
            // r29-u: that retained unknown is not a revert's, so 撤回 is refused before any request and leaves it alone.
            var undo = await RevertWithRestoreChoice(coordinator, origin, Undo(), Guid.NewGuid(), Current);
            using var lease = await gate.EnterAsync(origin.Source.Identity, origin.SessionId);
            Check(undo.Status == SessionRevertStatus.NotDone && undo.Cause == SessionRevertCause.Protected && server.Requests.Count == before
                && lease.GetSessionControlProtection()?.Kind == SessionControlKind.SwitchModel,
                "another kind's unknown still blocks 撤回: " + undo.Status + " " + undo.Cause);
        }
        using (var server = new Server())
        {
            var gate = new OpenCodeInteractionGate(); var coordinator = new OpenCodeSessionControlCoordinator(gate); var origin = server.Origin();
            var preview = await Preview(server, coordinator, origin, ModelRequest);
            Check((await coordinator.ConfirmAsync(preview, Guid.NewGuid(), Empty, _ => false, _ => false)).Status == SessionControlStatus.OriginLost && server.Mutations == 0, "owner loss before start zero mutation");
            preview = await Preview(server, coordinator, origin, ModelRequest);
            server.OnMutation = _ => { origin.Source.Revoke(); return Task.FromResult(Server.Json(204, "")); };
            var result = await coordinator.ConfirmAsync(preview, Guid.NewGuid(), Empty, Current, Current);
            Check(result.Status == SessionControlStatus.OutcomeUnknown && result.ProtectionRetained && server.Mutations == 1, "source lost post-start retains exact protection");
            using var lease = await gate.EnterAsync(origin.Source.Identity, origin.SessionId);
            Check(!lease.CanSubmitComposer() && !lease.CanSwitchAgent(), "same endpoint/session protection survives source disposal");
        }
        using (var server = new Server())
        {
            var origin = server.Origin() with { LocalSubmissionInProgress = true };
            Check((await new OpenCodeSessionControlCoordinator(new()).PreviewAsync(origin, ModelRequest, Empty, Current)).Status == SessionControlStatus.Blocked,
                "known local submission blocks native model control");
        }
    }

    private static async Task ModelRecovery()
    {
        foreach (var reply in new[] { "lost", "malformed", "server-error" })
        foreach (var read in new[] { "matched", "different", "fails" })
        {
            using var server = new Server(); var (gate, coordinator, origin) = Rig(server);
            var preview = await Preview(server, coordinator, origin); var id = Guid.NewGuid();
            server.OnMutation = _ =>
            {
                if (read == "matched") server.Model = "{\"id\":\"alias\",\"providerID\":\"provider\",\"variant\":\"fast\"}";
                if (reply == "lost") throw new HttpRequestException("PRIVATE missing response");
                return Task.FromResult(Server.Json(reply == "malformed" ? 200 : 500, "{}"));
            };
            server.FailRefresh = read == "fails";
            int from = server.Requests.Count;
            var result = await coordinator.ConfirmAsync(preview, id, Empty, Current, Current);
            Check(Calls(server, from).EndsWith("POST/model GET", StringComparison.Ordinal) && server.HistoryReads == 0 && server.Mutations == 1,
                "model uncertainty makes exactly one session read after one mutation: " + reply + "/" + read + " " + Calls(server, from));
            Check(result.Status == (read == "matched" ? SessionControlStatus.Accepted : read == "different" ? SessionControlStatus.NotObserved : SessionControlStatus.OutcomeUnknown)
                && result.AcceptanceKnown == (read == "matched") && result.ProtectionRetained == (read == "fails"), "current model settles match/difference, not an unreadable read");
            if (read != "fails") { Check(await Free(gate, origin), "answered model read frees sends/controls"); continue; }
            Check(gate.TryPeekRetainedOperation(origin.Source.Identity, origin.SessionId, out var retained) && retained?.OperationId == id,
                "retained model ID and target evidence survive the initiating page");
            int before = server.Requests.Count;
            var failed = await coordinator.SettleRetainedControlAsync(origin, retained!, Current);
            Check(failed?.Status == OpenCodeOperationRecoveryStatus.ReadFailed && !await Free(gate, origin) && server.Requests.Count == before + 1,
                "manual reread failure leaves exact protection and makes no mutation");
            server.FailRefresh = false; server.Model = "{\"id\":\"alias\",\"providerID\":\"provider\",\"variant\":\"fast\"}";
            before = server.Requests.Count;
            var later = await coordinator.SettleRetainedControlAsync(server.Origin(), retained!, Current);
            Check(later?.Status == OpenCodeOperationRecoveryStatus.Matched && await Free(gate, origin) && server.Requests.Count == before + 1 && server.Mutations == 1,
                "a later page rereads and resolves the same operation, with no original request replay");
        }
        foreach (var variant in new string?[] { null, "default" })
        {
            using var server = new Server(); var (gate, coordinator, origin) = Rig(server);
            var preview = await Preview(server, coordinator, origin, new(SessionControlKind.SwitchModel, new("alias", "provider", variant)));
            server.OnMutation = _ => { server.Model = "{\"id\":\"alias\",\"providerID\":\"provider\",\"variant\":\"default\"}"; throw new HttpRequestException("missing reply"); };
            Check((await coordinator.ConfirmAsync(preview, Guid.NewGuid(), Empty, Current, Current)).AcceptanceKnown && await Free(gate, origin),
                "omitted and wire-default variants have identical target evidence");
        }
        using (var server = new Server())
        {
            var (gate, coordinator, origin) = Rig(server); var id = Guid.NewGuid(); RetainedSessionOperation retained;
            using (var lease = await gate.EnterAsync(origin.Source.Identity, origin.SessionId))
            { lease.BeginSessionControl(id, SessionControlKind.Interrupt, new string('A', 64)); lease.CompleteSessionControl(id, NotificationInteractionStatus.OutcomeUnknown); retained = lease.GetRetainedOperation()!; }
            var expectedModel = retained with { Control = retained.Control! with { Kind = SessionControlKind.SwitchModel } };
            Check(await coordinator.SettleRetainedControlAsync(origin, expectedModel, Current) is null && server.Requests.Count == 0 && !await Free(gate, origin),
                "model recovery leaves another retained kind untouched without any read");
        }
    }

    // r29-u. 撤回 / 恢复 as the TUI does them. The coordinator is given a message id; it reads no history.
    private static string Calls(Server server, int from = 0) => string.Join(" ", server.Requests.Skip(from).Select(r => r.Method
        + r.Path.Replace("/api/experimental/session/ses_control", "").Replace("/api/session/ses_control", "")));
    private static int Count(Server server, string suffix) => server.Requests.Count(r => r.Method != "GET" && r.Path.EndsWith(suffix, StringComparison.Ordinal));
    private static async Task<bool> Free(OpenCodeInteractionGate gate, SessionControlOrigin origin)
    {
        using var lease = await gate.EnterAsync(origin.Source.Identity, origin.SessionId);
        return lease.GetSessionControlProtection() is null && lease.CanControlSession() && lease.CanSubmitComposer();
    }
    private static (OpenCodeInteractionGate Gate, OpenCodeSessionControlCoordinator Coordinator, SessionControlOrigin Origin) Rig(Server server)
    {
        var gate = new OpenCodeInteractionGate();
        return (gate, new(gate), server.Origin());
    }

    private static async Task Revert()
    {
        // 1. A session of any length: the file pre-read stops at its budget, asks on unknown, then still stages any target.
        using (var server = new Server { CursorBudget = true })
        {
            var (gate, coordinator, origin) = Rig(server);
            var newest = await RevertWithRestoreChoice(coordinator, origin, Undo("msg_m1000"), Guid.NewGuid(), Current);
            Check(newest.Status == SessionRevertStatus.Done && newest.Stage?.MessageId == "msg_m1000" && newest.StateKnown && !newest.Stopped
                && Calls(server) == "GET/inbox GET GET/message GET/message GET/message GET/message POST/revert/stage" && server.LastBody == "{\"messageID\":\"msg_m1000\"}",
                "1,000-message session, newest message: " + newest.Status + " " + newest.Cause + " [" + Calls(server) + "]");
            int before = server.Requests.Count;
            var older = await RevertWithRestoreChoice(coordinator, origin, Undo("msg_m0003"), Guid.NewGuid(), Current);
            Check(older.Status == SessionRevertStatus.Done && older.Stage?.MessageId == "msg_m0003"
                && Calls(server, before) == "GET/inbox GET GET/message GET/message GET/message GET/message POST/revert/stage" && server.HistoryReads == 8,
                "an older message is staged over the first stage without a clear; an inconclusive bounded preview asks rather than refusing: [" + Calls(server, before) + "]");
            Check(await Free(gate, origin), "an accepted 撤回 leaves no protection");
            before = server.Requests.Count;
            var redo = await RevertWithRestoreChoice(coordinator, origin, Redo, Guid.NewGuid(), Current);
            Check(redo.Status == SessionRevertStatus.Done && redo.Stage is null && redo.StateKnown && server.Stage is null
                && Calls(server, before) == "DELETE/revert" && server.LastBody == "" && await Free(gate, origin),
                "恢复 is one bodyless DELETE: [" + Calls(server, before) + "]");
        }

        // 2. What used to refuse and is no business of the server's: a background child that never reported, a
        // send the page believes is under way, a pending permission or question. None of them is even read.
        using (var server = new Server())
        {
            var (_, coordinator, _) = Rig(server);
            var origin = server.Origin() with
            {
                PreviouslyKnownUnresolvedChildSessionIds = System.Collections.Immutable.ImmutableArray.Create("ses_child"),
                LocalSubmissionInProgress = true,
            };
            var result = await RevertWithRestoreChoice(coordinator, origin, Undo(), Guid.NewGuid(), Current);
            Check(result.Status == SessionRevertStatus.Done && Calls(server) == "GET/inbox GET GET/message POST/revert/stage"
                && !server.Requests.Any(r => r.Path.EndsWith("/permission") || r.Path.EndsWith("/form") || r.Path.EndsWith("/active")),
                "an unresolved background child does not block 撤回; only queue and file evidence are read: " + result.Status + " [" + Calls(server) + "]");
        }
        using (var server = new Server { InboxJson = "{\"data\":[{\"id\":\"inb_report\",\"sessionID\":\"ses_control\",\"type\":\"synthetic\",\"payload\":{\"text\":\"child report\"}}]}" })
        {
            var (_, coordinator, origin) = Rig(server);
            Check((await RevertWithRestoreChoice(coordinator, origin, Undo(), Guid.NewGuid(), Current)).Status == SessionRevertStatus.Done,
                "a waiting report that is not the user's prompt is no reason to refuse");
        }

        // 3. A running session: stop it, wait until the server runs nothing, then stage.
        using (var server = new Server { Running = true })
        {
            var (gate, coordinator, origin) = Rig(server);
            var result = await RevertWithRestoreChoice(coordinator, origin, Undo(stopFirst: true), Guid.NewGuid(), Current);
            Check(result.Status == SessionRevertStatus.Done && result.Stopped && result.Stage?.MessageId == "msg_a"
                && Calls(server) == "GET/inbox GET POST/interrupt POST/wait POST/revert/stage" && await Free(gate, origin),
                "running: interrupt, wait, stage, in that order and once each: " + result.Status + " " + result.Cause + " [" + Calls(server) + "]");
            Check(server.Requests.Single(r => r.Path.EndsWith("/interrupt", StringComparison.Ordinal)).Query == "", "the interrupt does not ask the server to resume queued work");
        }
        using (var server = new Server { Running = true })
        {
            // The page believed the session idle. The server's 409 is a refusal before any change, so the stop
            // follows and the stage is sent once more; the refused request is not a second send of an accepted one.
            var (gate, coordinator, origin) = Rig(server);
            var result = await RevertWithRestoreChoice(coordinator, origin, Undo(stopIfBusy: true), Guid.NewGuid(), Current);
            Check(result.Status == SessionRevertStatus.Done && result.Stopped
                && Calls(server) == "GET/inbox GET GET/message POST/revert/stage GET POST/interrupt POST/wait POST/revert/stage" && await Free(gate, origin),
                "busy found by the server: stop, wait, stage: [" + Calls(server) + "]");
        }
        using (var server = new Server { Running = true })
        {
            var (gate, coordinator, origin) = Rig(server);
            var result = await RevertWithRestoreChoice(coordinator, origin, Undo(), Guid.NewGuid(), Current);
            Check(result.Status == SessionRevertStatus.NotDone && result.Cause == SessionRevertCause.Busy && !result.Stopped && result.HttpStatus == 409
                && Calls(server) == "GET/inbox GET GET/message POST/revert/stage" && server.Running && await Free(gate, origin),
                "without leave to stop, a busy session is a plain refusal and nothing is interrupted");
        }
        using (var server = new Server { Running = true, WakeAfterWait = true })
        {
            // Something started the session again between the wait and the stage.
            var (gate, coordinator, origin) = Rig(server);
            var result = await RevertWithRestoreChoice(coordinator, origin, Undo(stopFirst: true, stopIfBusy: true), Guid.NewGuid(), Current);
            Check(result.Status == SessionRevertStatus.NotDone && result.Cause == SessionRevertCause.Busy && result.Stopped
                && Calls(server) == "GET/inbox GET POST/interrupt POST/wait POST/revert/stage" && server.Stage is null && await Free(gate, origin),
                "409 after the wait is reported as busy, says the run was stopped, and does not loop: " + result.Cause + " [" + Calls(server) + "]");
        }
        using (var server = new Server { Running = true, IgnoreInterrupt = true, Timeout = TimeSpan.FromMilliseconds(400) })
        {
            var (gate, coordinator, origin) = Rig(server);
            var result = await RevertWithRestoreChoice(coordinator, origin, Undo(stopFirst: true), Guid.NewGuid(), Current).WaitAsync(TimeSpan.FromSeconds(20));
            Check(result.Status == SessionRevertStatus.NotDone && result.Cause == SessionRevertCause.NotIdleInTime && result.Stopped
                && Calls(server) == "GET/inbox GET POST/interrupt POST/wait" && await Free(gate, origin),
                "the wait is bounded; when it runs out nothing is staged and nothing stays locked: " + result.Cause + " [" + Calls(server) + "]");
        }
        foreach (var (reply, cause) in new[] {
            (Server.Json(404, "Not Found"), SessionRevertCause.WaitUnsupported),
            (Server.Json(404, Error("SessionNotFoundError")), SessionRevertCause.SessionNotFound),
            (Server.Json(503, "{\"_tag\":\"ServiceUnavailableError\",\"message\":\"x\"}"), SessionRevertCause.WaitFailed) })
        {
            using var server = new Server { Running = true }; var (gate, coordinator, origin) = Rig(server);
            server.OnRoute = request => request.RequestUri!.AbsolutePath.EndsWith("/wait") ? Task.FromResult(reply) : null;
            var result = await RevertWithRestoreChoice(coordinator, origin, Undo(stopFirst: true, stopIfBusy: true), Guid.NewGuid(), Current);
            Check(result.Status == SessionRevertStatus.NotDone && result.Cause == cause && result.Stopped
                && Calls(server) == "GET/inbox GET POST/interrupt POST/wait" && await Free(gate, origin),
                "a wait that cannot be had ends the act after the stop, with one wait and no stage: " + result.Cause + " [" + Calls(server) + "]");
        }
        foreach (var (lost, cause) in new[] { (false, SessionRevertCause.SessionNotFound), (true, SessionRevertCause.StopUnanswered) })
        {
            using var server = new Server { Running = true }; var (gate, coordinator, origin) = Rig(server);
            server.OnRoute = request => !request.RequestUri!.AbsolutePath.EndsWith("/interrupt") ? null
                : lost ? Task.FromException<HttpResponseMessage>(new HttpRequestException("PRIVATE")) : Task.FromResult(Server.Json(404, Error("SessionNotFoundError")));
            var result = await RevertWithRestoreChoice(coordinator, origin, Undo(stopFirst: true), Guid.NewGuid(), Current);
            Check(result.Status == SessionRevertStatus.NotDone && result.Cause == cause && !result.Stopped
                && Calls(server) == "GET/inbox GET POST/interrupt" && await Free(gate, origin),
                "a stop that failed or was not answered sends no revert and leaves no lock: " + result.Cause + " [" + Calls(server) + "]");
        }

        // 4. Prompts waiting in the queue: refused before anything is stopped, with their number.
        using (var server = new Server { Running = true, InboxUsers = 2 })
        {
            var (gate, coordinator, origin) = Rig(server);
            var result = await RevertWithRestoreChoice(coordinator, origin, Undo(stopFirst: true, stopIfBusy: true), Guid.NewGuid(), Current);
            Check(result.Status == SessionRevertStatus.NotDone && result.Cause == SessionRevertCause.Queued && result.Queued == 2 && !result.Stopped
                && Calls(server) == "GET/inbox" && server.Running && await Free(gate, origin),
                "queued prompts refuse 撤回 before the interrupt: " + result.Cause + " " + result.Queued + " [" + Calls(server) + "]");
            server.Stage = PlainStage; int before = server.Requests.Count;
            var redo = await RevertWithRestoreChoice(coordinator, origin, Redo, Guid.NewGuid(), Current);
            Check(redo.Status == SessionRevertStatus.NotDone && redo.Cause == SessionRevertCause.Busy && !redo.Stopped
                && Calls(server, before) == "DELETE/revert" && server.Stage == PlainStage && server.Running && await Free(gate, origin),
                "恢复 while running is the server's refusal; it never interrupts: [" + Calls(server, before) + "]");
        }
        foreach (bool transport in new[] { false, true })
        {
            using var server = new Server { Running = true }; var (gate, coordinator, origin) = Rig(server);
            server.OnRoute = request => !request.RequestUri!.AbsolutePath.EndsWith("/inbox") ? null
                : transport ? Task.FromException<HttpResponseMessage>(new HttpRequestException("PRIVATE")) : Task.FromResult(Server.Json(500, "{}"));
            var result = await RevertWithRestoreChoice(coordinator, origin, Undo(stopFirst: true), Guid.NewGuid(), Current);
            Check(result.Status == SessionRevertStatus.NotDone && result.Cause == SessionRevertCause.Transport && !result.Stopped
                && Calls(server) == "GET/inbox" && await Free(gate, origin),
                "the queue could not be read: nothing is stopped, nothing is sent: " + result.Cause + " [" + Calls(server) + "]");
        }

        // 5. Plain refusals: the server looked and said no. No settlement read is needed and nothing stays locked.
        foreach (var (status, tag, cause) in new[] {
            (404, "MessageNotFoundError", SessionRevertCause.MessageNotFound),
            (404, "SessionNotFoundError", SessionRevertCause.SessionNotFound),
            (401, "UnauthorizedError", SessionRevertCause.Unauthorized) })
        {
            using var server = new Server(); var (gate, coordinator, origin) = Rig(server);
            server.OnMutation = _ => Task.FromResult(Server.Json(status, Error(tag)));
            var result = await RevertWithRestoreChoice(coordinator, origin, Undo(), Guid.NewGuid(), Current);
            Check(result.Status == SessionRevertStatus.NotDone && result.Cause == cause && result.HttpStatus == status
                && Calls(server) == "GET/inbox GET GET/message POST/revert/stage" && await Free(gate, origin),
                tag + " is a refusal, never an unknown: " + result.Status + " " + result.Cause + " [" + Calls(server) + "]");
        }

        // 6. A reply that is missing, late or unreadable. The request is not sent again; the session's own state
        // says whether it happened, in both directions, and the protection is released by that answer.
        foreach (var (name, staged, reply, cause) in new (string, bool, Func<Task<HttpResponseMessage>>, SessionRevertCause)[]
        {
            ("connection lost", true, () => Task.FromException<HttpResponseMessage>(new HttpRequestException("PRIVATE")), SessionRevertCause.Transport),
            ("connection lost", false, () => Task.FromException<HttpResponseMessage>(new HttpRequestException("PRIVATE")), SessionRevertCause.Transport),
            ("unreadable 200", true, () => Task.FromResult(Server.Json(200, "{\"data\":{}}")), SessionRevertCause.Rejected),
            ("unreadable 200", false, () => Task.FromResult(Server.Json(200, "not json")), SessionRevertCause.Rejected),
            ("500 from the snapshot", false, () => Task.FromResult(Server.Json(500, "{\"_tag\":\"UnknownError\",\"message\":\"PRIVATE\"}")), SessionRevertCause.ServerError),
            ("500 after it staged", true, () => Task.FromResult(Server.Json(500, "<html>")), SessionRevertCause.ServerError),
            ("undocumented 400", false, () => Task.FromResult(Server.Json(400, Error("InvalidRequestError"))), SessionRevertCause.Rejected),
        })
        {
            using var server = new Server(); var (gate, coordinator, origin) = Rig(server);
            server.OnMutation = _ => { if (staged) server.Stage = PlainStage; return reply(); };
            var result = await RevertWithRestoreChoice(coordinator, origin, Undo(), Guid.NewGuid(), Current);
            Check(Calls(server) == "GET/inbox GET GET/message POST/revert/stage GET" && Count(server, "/revert/stage") == 1, name + ": file pre-read, one stage, then one settlement read: [" + Calls(server) + "]");
            Check(result.StateKnown && result.Pending is null && (staged
                    ? result.Status == SessionRevertStatus.Done && result.Stage?.MessageId == "msg_a"
                    : result.Status == SessionRevertStatus.NotDone && result.Cause == cause && result.Stage is null),
                name + (staged ? ", staged on the server: reported done" : ", not staged: reported not done with its cause") + ": " + result.Status + " " + result.Cause);
            Check(await Free(gate, origin), name + ": no protection is left once the read answered");
        }
        using (var server = new Server { Timeout = TimeSpan.FromMilliseconds(400) })
        {
            var (gate, coordinator, origin) = Rig(server);
            server.OnMutation = async request => { server.Stage = PlainStage; await Task.Delay(TimeSpan.FromSeconds(30), server.MutationToken); return Server.Json(204, ""); };
            var result = await RevertWithRestoreChoice(coordinator, origin, Undo(), Guid.NewGuid(), Current).WaitAsync(TimeSpan.FromSeconds(20));
            Check(result.Status == SessionRevertStatus.Done && result.Stage?.MessageId == "msg_a" && Count(server, "/revert/stage") == 1 && await Free(gate, origin),
                "a reply that never comes: the state read finds the stage and reports it done: " + result.Status + " " + result.Cause);
        }
        foreach (bool cleared in new[] { true, false })
        {
            using var server = new Server { Stage = PlainStage }; var (gate, coordinator, origin) = Rig(server);
            server.OnMutation = _ => { if (cleared) server.Stage = null; return Task.FromException<HttpResponseMessage>(new HttpRequestException("PRIVATE")); };
            var result = await RevertWithRestoreChoice(coordinator, origin, Redo, Guid.NewGuid(), Current);
            Check(Calls(server) == "DELETE/revert GET" && result.StateKnown && (cleared
                    ? result.Status == SessionRevertStatus.Done && result.Stage is null
                    : result.Status == SessionRevertStatus.NotDone && result.Cause == SessionRevertCause.Transport && result.Stage?.MessageId == "msg_a")
                && await Free(gate, origin), "恢复 with a lost reply is settled the same way, cleared=" + cleared + ": " + result.Status + " " + result.Cause);
        }

        // 7. Only when that read fails too is the outcome unknown. Then one read, asked for by the user, settles it.
        foreach (bool staged in new[] { true, false })
        {
            using var server = new Server(); var (gate, coordinator, origin) = Rig(server);
            bool offline = false;
            server.OnRoute = _ => offline ? Task.FromException<HttpResponseMessage>(new HttpRequestException("PRIVATE")) : null;
            server.OnMutation = _ => { offline = true; if (staged) server.Stage = PlainStage; return Task.FromException<HttpResponseMessage>(new HttpRequestException("PRIVATE")); };
            var operation = Guid.NewGuid();
            var result = await RevertWithRestoreChoice(coordinator, origin, Undo(), operation, Current);
            Check(result.Status == SessionRevertStatus.Unknown && !result.StateKnown && result.Pending is { } kept && kept.OperationId == operation
                && Count(server, "/revert/stage") == 1, "reply lost and state unreadable: unknown, with what is needed to read again: " + result.Status);
            using (var lease = await gate.EnterAsync(origin.Source.Identity, origin.SessionId))
                Check(lease.GetSessionControlProtection() is { Kind: SessionControlKind.StageRevert } protection && protection.OperationId == operation
                    && !lease.CanSubmitComposer(), "while nobody knows, the session stays protected");
            int before = server.Requests.Count;
            var again = await coordinator.ResolveRevertAsync(result.Pending!, Current);
            Check(again.Status == SessionRevertStatus.Unknown && again.Pending == result.Pending && Calls(server, before) == "GET" && !await Free(gate, origin),
                "reading again while still offline: one GET, still unknown, still protected");
            // A second 撤回 in that state reads first and sends nothing when the read fails.
            before = server.Requests.Count;
            var blocked = await RevertWithRestoreChoice(coordinator, origin, Undo("msg_z"), Guid.NewGuid(), Current);
            Check(blocked.Status == SessionRevertStatus.NotDone && blocked.Cause == SessionRevertCause.Transport && Calls(server, before) == "GET"
                && !await Free(gate, origin), "another 撤回 cannot go round an unknown one: [" + Calls(server, before) + "]");
            offline = false; server.OnMutation = null; before = server.Requests.Count;
            var settled = await coordinator.ResolveRevertAsync(result.Pending!, Current);
            Check(Calls(server, before) == "GET" && settled.StateKnown && settled.Pending is null && (staged
                    ? settled.Status == SessionRevertStatus.Done && settled.Stage?.MessageId == "msg_a"
                    : settled.Status == SessionRevertStatus.NotDone && settled.Cause == SessionRevertCause.Transport && settled.Stage is null),
                "one read settles it, staged=" + staged + ": " + settled.Status + " " + settled.Cause);
            Check(await Free(gate, origin) && Count(server, "/revert/stage") == 1, "the read releases the protection; the stage was sent once in all");
            before = server.Requests.Count;
            var repeat = await coordinator.ResolveRevertAsync(result.Pending!, Current);
            Check(repeat.Status == settled.Status && Calls(server, before) == "GET" && await Free(gate, origin), "reading once more changes nothing");
        }
        using (var server = new Server())
        {
            // The unknown of an earlier 撤回 is settled by the next one's first read; then that one runs.
            var (gate, coordinator, origin) = Rig(server); bool offline = false;
            server.OnRoute = _ => offline ? Task.FromException<HttpResponseMessage>(new HttpRequestException("PRIVATE")) : null;
            server.OnMutation = _ => { offline = true; return Task.FromException<HttpResponseMessage>(new HttpRequestException("PRIVATE")); };
            Check((await RevertWithRestoreChoice(coordinator, origin, Undo(), Guid.NewGuid(), Current)).Status == SessionRevertStatus.Unknown, "set up an unknown");
            offline = false; server.OnMutation = null; int before = server.Requests.Count;
            var next = await RevertWithRestoreChoice(coordinator, origin, Undo("msg_z"), Guid.NewGuid(), Current);
            Check(next.Status == SessionRevertStatus.Done && next.Stage?.MessageId == "msg_z" && Calls(server, before) == "GET GET/inbox GET GET/message POST/revert/stage"
                && await Free(gate, origin), "the next 撤回 reads the state, releases the old protection and proceeds: [" + Calls(server, before) + "]");
        }

        // 8. Unknowns that are not a revert's are not settled by a revert's read and still refuse 撤回.
        using (var server = new Server())
        {
            var (gate, coordinator, origin) = Rig(server);
            using (var lease = await gate.EnterAsync(origin.Source.Identity, origin.SessionId))
            {
                lease.BeginMutation("frm_unrelated", NotificationNavigationKind.Form);
                lease.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown);
            }
            var result = await RevertWithRestoreChoice(coordinator, origin, Undo(), Guid.NewGuid(), Current);
            Check(result.Status == SessionRevertStatus.NotDone && result.Cause == SessionRevertCause.Protected && server.Requests.Count == 0,
                "an unanswered question reply of unknown outcome still refuses 撤回, before any request");
        }
        {
            var gate = new OpenCodeInteractionGate(); string hash = new('D', 64);
            foreach (var kind in new[] { SessionControlKind.SwitchModel, SessionControlKind.Interrupt, SessionControlKind.Background, SessionControlKind.RevertContinuation })
            {
                var id = Guid.NewGuid();
                using var lease = await gate.EnterAsync("endpoint", "ses_" + kind);
                lease.BeginSessionControl(id, kind, hash); lease.CompleteSessionControl(id, NotificationInteractionStatus.OutcomeUnknown);
                await Throws<InvalidOperationException>(() => { lease.ResolveRevertUnknown(id); return Task.CompletedTask; }, "not a revert's unknown: " + kind);
                Check(lease.GetSessionControlProtection()?.OperationId == id && !lease.CanControlSession(), kind + " unknown is left exactly as it was");
            }
            foreach (var kind in new[] { SessionControlKind.StageRevert, SessionControlKind.ClearRevert })
            {
                var id = Guid.NewGuid();
                using var lease = await gate.EnterAsync("endpoint", "ses_" + kind);
                lease.BeginSessionControl(id, kind, hash);
                await Throws<InvalidOperationException>(() => { lease.ResolveRevertUnknown(id); return Task.CompletedTask; }, "not while the request is in flight");
                lease.CompleteSessionControl(id, NotificationInteractionStatus.OutcomeUnknown);
                await Throws<InvalidOperationException>(() => { lease.ResolveRevertUnknown(Guid.NewGuid()); return Task.CompletedTask; }, "another operation's id");
                await Throws<InvalidOperationException>(() => { lease.ResolveRevertUnknown(Guid.Empty); return Task.CompletedTask; }, "empty id");
                Check(!lease.CanControlSession(), "refused settlements change nothing");
                lease.ResolveRevertUnknown(id);
                Check(lease.GetSessionControlProtection() is null && lease.CanControlSession() && lease.CanSubmitComposer(), kind + " unknown is released by its own id");
                await Throws<InvalidOperationException>(() => { lease.ResolveRevertUnknown(id); return Task.CompletedTask; }, "nothing left to settle");
            }
        }

        // 9. Ownership. The page's owner gates every start; a known answer settles the gate whoever owns the page by then.
        using (var server = new Server())
        {
            var (gate, coordinator, origin) = Rig(server);
            var lost = await RevertWithRestoreChoice(coordinator, origin, Undo(), Guid.NewGuid(), _ => false);
            Check(lost.Status == SessionRevertStatus.OriginLost && server.Requests.Count == 0 && await Free(gate, origin), "no owner: no request at all");
            origin.Source.Revoke();
            Check((await RevertWithRestoreChoice(coordinator, origin, Undo(), Guid.NewGuid(), Current)).Status == SessionRevertStatus.OriginLost && server.Requests.Count == 0,
                "a revoked source starts nothing");
        }
        foreach (var outcome in new[] { "accepted", "refused", "lost-staged", "lost-unstaged" })
        {
            using var server = new Server(); var (gate, coordinator, origin) = Rig(server);
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            server.OnMutation = _ => { started.SetResult(true); return response.Task; };
            using var pageLifetime = new CancellationTokenSource(); bool owner = true;
            var pending = RevertWithRestoreChoice(coordinator, origin, Undo(), Guid.NewGuid(), _ => owner, pageLifetime.Token);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            owner = false; pageLifetime.Cancel(); // The tab changed while the stage was on its way.
            Check(!server.MutationToken.IsCancellationRequested, "leaving the tab does not abort a stage that was sent");
            if (outcome != "refused" && outcome != "lost-unstaged") server.Stage = PlainStage;
            if (outcome.StartsWith("lost", StringComparison.Ordinal)) response.SetException(new HttpRequestException("PRIVATE"));
            else response.SetResult(outcome == "accepted" ? Server.Json(200, "{\"data\":" + PlainStage + "}") : Server.Json(409, Error("SessionBusyError")));
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(20));
            Check(result.Status == (outcome is "accepted" or "lost-staged" ? SessionRevertStatus.Done : SessionRevertStatus.NotDone)
                && Count(server, "/revert/stage") == 1 && Count(server, "/interrupt") == 0 && await Free(gate, origin),
                "the answer is known and the gate is settled after the page moved on, " + outcome + ": " + result.Status + " " + result.Cause);
        }
        using (var server = new Server { Running = true })
        {
            // The tab changed while waiting for the run to stop: the run was stopped, no stage is sent.
            var (gate, coordinator, origin) = Rig(server); bool owner = true;
            var waiting = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            server.OnRoute = request => { if (!request.RequestUri!.AbsolutePath.EndsWith("/wait")) return null; waiting.SetResult(true); return release.Task; };
            var pending = RevertWithRestoreChoice(coordinator, origin, Undo(stopFirst: true), Guid.NewGuid(), _ => owner);
            await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
            owner = false; release.SetResult(Server.Json(204, ""));
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(20));
            Check(result.Status == SessionRevertStatus.OriginLost && result.Stopped && Calls(server) == "GET/inbox GET POST/interrupt POST/wait" && await Free(gate, origin),
                "abandoned during the wait: the run was stopped, nothing was staged, nothing is locked: " + result.Status + " [" + Calls(server) + "]");
        }

        // 9b. An unknown left behind by a page that moved on (or by an app that was offline) is settled by whoever
        // comes to the session next: one read, no send. The message is not known there; the fingerprint decides.
        foreach (var found in new[] { "staged at the target", "staged elsewhere", "not staged", "unreadable" })
        {
            using var server = new Server(); var (gate, coordinator, origin) = Rig(server); bool offline = false;
            server.OnRoute = _ => offline ? Task.FromException<HttpResponseMessage>(new HttpRequestException("PRIVATE")) : null;
            server.OnMutation = _ => { offline = true; return Task.FromException<HttpResponseMessage>(new HttpRequestException("PRIVATE")); };
            var operation = Guid.NewGuid();
            Check((await RevertWithRestoreChoice(coordinator, origin, Undo(), operation, Current)).Status == SessionRevertStatus.Unknown, "set up a retained unknown");
            Check(gate.TryPeekRevertUnknown(origin.Source.Identity, origin.SessionId, out var peeked) && peeked?.OperationId == operation
                && peeked.Kind == SessionControlKind.StageRevert, "the probe finds the retained 撤回 without a lease and without a request");
            server.OnMutation = null; offline = found == "unreadable";
            server.Stage = found switch { "staged at the target" => PlainStage, "staged elsewhere" => "{\"messageID\":\"msg_z\"}", _ => null };
            int before = server.Requests.Count;
            var later = server.Origin(); // Another page object on the same endpoint and session.
            var settlement = await coordinator.SettleRetainedRevertAsync(later, Current);
            Check(settlement is not null && Calls(server, before) == "GET" && settlement.Result.OperationId == operation, found + ": one read, no send: [" + Calls(server, before) + "]");
            var result = settlement!.Result;
            switch (found)
            {
                case "staged at the target":
                    Check(result.Status == SessionRevertStatus.Done && result.Stage?.MessageId == "msg_a" && settlement.Request == new SessionRevertRequest(SessionControlKind.StageRevert, "msg_a")
                        && await Free(gate, origin), "the stage found is the retained act's own: done, protection released");
                    break;
                case "staged elsewhere":
                    Check(result.Status == SessionRevertStatus.NotDone && result.StateKnown && result.Stage?.MessageId == "msg_z" && result.Cause == SessionRevertCause.Transport
                        && await Free(gate, origin), "a stage at another message is not this act's: not done, the stage that is there is reported, protection released");
                    break;
                case "not staged":
                    Check(result.Status == SessionRevertStatus.NotDone && result.StateKnown && result.Stage is null && await Free(gate, origin), "not staged: not done, protection released");
                    break;
                default:
                    Check(result.Status == SessionRevertStatus.Unknown && result.Pending is { } kept && kept.OperationId == operation && kept.TargetFingerprint == peeked!.TargetFingerprint
                        && !await Free(gate, origin), "the read failed: still unknown, still protected, with what the button needs");
                    offline = false; server.Stage = PlainStage; before = server.Requests.Count;
                    var read = await coordinator.ResolveRevertAsync(result.Pending!, Current);
                    Check(read.Status == SessionRevertStatus.Done && read.Stage?.MessageId == "msg_a" && Calls(server, before) == "GET" && await Free(gate, origin),
                        "the button's read settles a retained act by its fingerprint too");
                    break;
            }
            Check(gate.TryPeekRevertUnknown(origin.Source.Identity, origin.SessionId, out var after) && after is null, found + ": nothing is retained in the end");
            Check(Count(server, "/revert/stage") == 1, found + ": the stage was sent once in all");
        }
        using (var server = new Server { Stage = PlainStage })
        {
            // A retained 恢复: done exactly when no stage is left.
            var (gate, coordinator, origin) = Rig(server); bool offline = false;
            server.OnRoute = _ => offline ? Task.FromException<HttpResponseMessage>(new HttpRequestException("PRIVATE")) : null;
            server.OnMutation = _ => { offline = true; server.Stage = null; return Task.FromException<HttpResponseMessage>(new HttpRequestException("PRIVATE")); };
            Check((await RevertWithRestoreChoice(coordinator, origin, Redo, Guid.NewGuid(), Current)).Status == SessionRevertStatus.Unknown, "set up a retained 恢复");
            offline = false; server.OnMutation = null;
            var settlement = await coordinator.SettleRetainedRevertAsync(server.Origin(), Current);
            Check(settlement is { Request.Kind: SessionControlKind.ClearRevert, Result.Status: SessionRevertStatus.Done, Result.Stage: null } && await Free(gate, origin),
                "a retained 恢复 is settled the same way");
        }
        using (var server = new Server())
        {
            var (gate, coordinator, origin) = Rig(server);
            Check(await coordinator.SettleRetainedRevertAsync(origin, Current) is null && server.Requests.Count == 0
                && gate.TryPeekRevertUnknown(origin.Source.Identity, origin.SessionId, out var none) && none is null, "nothing retained: nothing read");
            var model = Guid.NewGuid();
            using (var lease = await gate.EnterAsync(origin.Source.Identity, origin.SessionId))
            { lease.BeginSessionControl(model, SessionControlKind.SwitchModel, new string('E', 64)); lease.CompleteSessionControl(model, NotificationInteractionStatus.OutcomeUnknown); }
            Check(await coordinator.SettleRetainedRevertAsync(origin, Current) is null && server.Requests.Count == 0
                && gate.TryPeekRevertUnknown(origin.Source.Identity, origin.SessionId, out var other) && other is null, "another kind's unknown is neither reported nor read for");
            using (var lease = await gate.EnterAsync(origin.Source.Identity, origin.SessionId))
            {
                Check(lease.GetSessionControlProtection()?.OperationId == model, "and it is left exactly as it was");
                Check(!gate.TryPeekRevertUnknown(origin.Source.Identity, origin.SessionId, out _), "a session whose lease is held cannot be probed: false is not 'nothing retained'");
            }
            Check(!gate.TryPeekRevertUnknown("bad identity!", origin.SessionId, out _), "illegal identity is unreadable, not unprotected");
            Check(await coordinator.SettleRetainedRevertAsync(origin, _ => false) is null && server.Requests.Count == 0, "no owner: no read");
        }

        // 10. Arguments.
        using (var server = new Server())
        {
            var (_, coordinator, origin) = Rig(server);
            foreach (var bad in new SessionRevertRequest[] {
                new(SessionControlKind.StageRevert), new(SessionControlKind.StageRevert, "bad id"), new(SessionControlKind.StageRevert, "ses_a"),
                new(SessionControlKind.ClearRevert, "msg_a"), new(SessionControlKind.SwitchModel), new(SessionControlKind.Interrupt, "msg_a") })
                await Throws<ArgumentException>(() => RevertWithRestoreChoice(coordinator, origin, bad, Guid.NewGuid(), Current), "invalid revert request " + bad);
            await Throws<ArgumentException>(() => RevertWithRestoreChoice(coordinator, origin, Undo(), Guid.Empty, Current), "operation id required");
            Check(server.Requests.Count == 0, "argument errors precede every request");
        }
    }

    private static async Task RootRecovery()
    {
        foreach (var kind in new[] { SessionControlKind.RenameRoot, SessionControlKind.DeleteRoot, SessionControlKind.ArchiveRoot, SessionControlKind.UnarchiveRoot })
        foreach (var reply in new[] { "lost", "malformed", "server-error" })
        foreach (var observation in new[] { "matched", "different", "failed" })
        {
            using var server = new Server { Title = "actual title", Archived = kind == SessionControlKind.UnarchiveRoot }; var (gate, coordinator, origin) = Rig(server);
            var request = new SessionControlRequest(kind, Directory: "/work space", ExpectedTitle: "actual title", NewTitle: "new title");
            var preview = await Preview(server, coordinator, origin, request); var id = Guid.NewGuid();
            server.OnMutation = _ =>
            {
                if (observation == "matched")
                {
                    if (kind == SessionControlKind.RenameRoot) server.Title = "new title";
                    if (kind == SessionControlKind.ArchiveRoot) server.Archived = true;
                    if (kind == SessionControlKind.UnarchiveRoot) server.Archived = false;
                    if (kind == SessionControlKind.DeleteRoot) server.Deleted = true;
                }
                return reply == "lost" ? Task.FromException<HttpResponseMessage>(new HttpRequestException("synthetic lost root reply"))
                    : Task.FromResult(Server.Json(reply == "malformed" ? 200 : 500, "{}"));
            };
            server.FailRefresh = observation == "failed"; int from = server.Requests.Count;
            var result = await coordinator.ConfirmAsync(preview, id, Empty, Current, Current);
            Check(server.Mutations == 1 && server.Requests.Skip(from).Count(r => r.Method == "GET") == 2 && server.HistoryReads == 0,
                "one fresh preflight, one root mutation and one settlement read, no history/replay: " + kind + "/" + reply + "/" + observation);
            Check(result.Status == (observation == "matched" ? SessionControlStatus.Accepted : observation == "different"
                    ? SessionControlStatus.NotObserved : SessionControlStatus.OutcomeUnknown)
                && result.ProtectionRetained == (observation == "failed") && result.AcceptanceKnown == (observation == "matched"),
                "root current yes/no releases, failed read alone retains");
            if (observation != "failed") { Check(await Free(gate, origin), "answered root operation frees its exact session slots"); continue; }
            Check(gate.TryPeekRetainedOperation(origin.Source.Identity, origin.SessionId, out var retained) && retained?.OperationId == id
                && retained.Control?.Kind == kind, "failed root read keeps ID/kind/target evidence for a later page");
            server.FailRefresh = false;
            server.Title = "new title"; server.Archived = kind != SessionControlKind.UnarchiveRoot; server.Deleted = kind == SessionControlKind.DeleteRoot;
            from = server.Requests.Count;
            var later = await coordinator.SettleRetainedControlAsync(server.Origin(), retained!, Current);
            Check(later is { Status: OpenCodeOperationRecoveryStatus.Matched, ProtectionRetained: false } && await Free(gate, origin)
                && server.Requests.Count == from + 1 && server.Mutations == 1, "later root page makes one read, releases exact operation, never resends");
        }
        foreach (var body in new[] { "{}", "{\"_tag\":\"SessionNotFoundError\",\"message\":\"PRIVATE\",\"sessionID\":\"ses_foreign\"}" })
        {
            using var server = new Server { Title = "actual title" }; var (gate, coordinator, origin) = Rig(server);
            var preview = await Preview(server, coordinator, origin, new(SessionControlKind.DeleteRoot, Directory: "/work space", ExpectedTitle: "actual title"));
            server.OnMutation = _ => throw new HttpRequestException("synthetic loss");
            server.OnRoute = request => server.Mutations > 0 && request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == "/api/session/ses_control"
                ? Task.FromResult(Server.Json(404, body)) : null;
            var result = await coordinator.ConfirmAsync(preview, Guid.NewGuid(), Empty, Current, Current);
            Check(result.Status == SessionControlStatus.OutcomeUnknown && result.ProtectionRetained && !await Free(gate, origin),
                "generic or another session's 404 never proves this root deletion");
        }
        foreach (var kind in new[] { SessionControlKind.RenameRoot, SessionControlKind.DeleteRoot, SessionControlKind.ArchiveRoot, SessionControlKind.UnarchiveRoot })
        {
            using var server = new Server(); var (gate, coordinator, origin) = Rig(server); RetainedSessionOperation model;
            using (var lease = await gate.EnterAsync(origin.Source.Identity, origin.SessionId))
            {
                var id = Guid.NewGuid(); lease.BeginSessionControl(id, SessionControlKind.SwitchModel, new string('A', 64));
                lease.CompleteSessionControl(id, NotificationInteractionStatus.OutcomeUnknown); model = lease.GetRetainedOperation()!;
            }
            var expectedRoot = model with { Control = model.Control! with { Kind = kind } };
            Check(await coordinator.SettleRetainedControlAsync(origin, expectedRoot, Current) is null && server.Requests.Count == 0 && !await Free(gate, origin),
                "root recovery cannot read or release another retained kind: " + kind);
        }
    }

    private static async Task InterruptRecovery()
    {
        foreach (var reply in new[] { "lost", "malformed" })
        foreach (var observation in new[] { "idle", "running", "failed", "unknown-type" })
        {
            using var server = new Server(); var (gate, coordinator, origin) = Rig(server);
            using var client = server.Client();
            server.OnRoute = request => request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == "/api/session/active"
                ? Task.FromResult(observation == "failed" ? Server.Json(500, "{}")
                    : Server.Json(200, observation == "idle" ? "{\"data\":{\"ses_other\":{\"type\":\"running\"}}}"
                        : "{\"data\":{\"ses_control\":{\"type\":\"" + (observation == "unknown-type" ? "future" : "running") + "\"}}}"))
                : request.RequestUri!.AbsolutePath.EndsWith("/interrupt", StringComparison.Ordinal)
                    ? reply == "lost" ? Task.FromException<HttpResponseMessage>(new HttpRequestException("synthetic lost stop reply"))
                        : Task.FromResult(Server.Json(200, "{}")) : null;
            var id = Guid.NewGuid(); RetainedSessionOperation operation;
            using (var lease = await gate.EnterAsync(origin.Source.Identity, origin.SessionId))
            {
                lease.BeginSessionControl(id, SessionControlKind.Interrupt, new string('A', 64));
                await Throws<OpenCodeException>(() => client.InterruptGuardedAsync(origin.SessionId, Start), "unknown stop reply");
                lease.CompleteSessionControl(id, NotificationInteractionStatus.OutcomeUnknown);
                operation = lease.GetRetainedOperation()!;
                var result = await OpenCodeOperationRecovery.ReadAndResolveAsync(lease, client, origin.Source.Identity, origin.SessionId, operation);
                bool unreadable = observation is "failed" or "unknown-type";
                Check(result.Status == (unreadable ? OpenCodeOperationRecoveryStatus.ReadFailed : observation == "idle"
                        ? OpenCodeOperationRecoveryStatus.Matched : OpenCodeOperationRecoveryStatus.NotMatched)
                    && result.ProtectionRetained == unreadable && (lease.GetRetainedOperation() == operation) == unreadable,
                    "only a readable exact foreground observation settles Interrupt: " + reply + "/" + observation);
            }
            Check(server.Requests.Select(r => r.Method + " " + r.Path).SequenceEqual(new[] { "POST /api/session/ses_control/interrupt", "GET /api/session/active" }),
                "one stop POST and one foreground settlement GET, never another session/history/wait call");
            if (observation is "failed" or "unknown-type")
            {
                server.OnRoute = request => request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == "/api/session/active"
                    ? Task.FromResult(Server.Json(200, "{\"data\":{}}")) : null;
                var later = await coordinator.SettleRetainedControlAsync(origin, operation, Current);
                Check(later is { Status: OpenCodeOperationRecoveryStatus.Matched, ProtectionRetained: false } && await Free(gate, origin)
                    && server.Requests.Count(r => r.Method == "POST") == 1, "later-page stop recovery reads again and releases without replay");
            }
        }
        using (var server = new Server())
        {
            var (gate, _, origin) = Rig(server); using var client = server.Client();
            using var lease = await gate.EnterAsync(origin.Source.Identity, origin.SessionId);
            var id = Guid.NewGuid(); lease.BeginSessionControl(id, SessionControlKind.SwitchModel, new string('A', 64));
            lease.CompleteSessionControl(id, NotificationInteractionStatus.OutcomeUnknown);
            var model = lease.GetRetainedOperation()!;
            var expectedStop = model with { Control = model.Control! with { Kind = SessionControlKind.Interrupt } };
            var result = await OpenCodeOperationRecovery.ReadAndResolveAsync(lease, client, origin.Source.Identity, origin.SessionId, expectedStop);
            Check(result.Status == OpenCodeOperationRecoveryStatus.NotApplicable && server.Requests.Count == 0
                && lease.GetRetainedOperation() == model, "stop settlement never reads or releases another retained kind");
        }
    }

    private static async Task GeneralRetainedGate()
    {
        var gate = new OpenCodeInteractionGate(); string hash = new('B', 64);
        var prompt = new PromptSubmissionIdentity("msg_client", hash);
        foreach (var kind in Enum.GetValues<SessionControlKind>())
        {
            var id = Guid.NewGuid(); var session = "ses_exact_" + kind;
            RetainedSessionOperation retained;
            using (var lease = await gate.EnterAsync("endpoint", session))
            {
                lease.BeginSessionControl(id, kind, hash, kind == SessionControlKind.RevertContinuation ? prompt : null);
                retained = lease.GetRetainedOperation()!;
                Check(!lease.TryResolveRetainedOperation(retained), "in-flight control cannot be released: " + kind);
                lease.CompleteSessionControl(id, NotificationInteractionStatus.OutcomeUnknown);
            }
            Check(gate.TryPeekRetainedOperation("endpoint", session, out var found) && found == retained,
                "later-page probe carries exact ID/kind/fingerprint: " + kind);
            Check(gate.TryPeekRetainedOperation("other_endpoint", session, out var foreign) && foreign is null,
                "another endpoint is not this retained scope");
            using (var lease = await gate.EnterAsync("endpoint", session))
            {
                Check(!gate.TryPeekRetainedOperation("endpoint", session, out _), "busy probe is unreadable");
                Check(!lease.TryResolveRetainedOperation(retained with { Control = retained.Control! with { OperationId = Guid.NewGuid() } }), "wrong operation ID stays protected");
                Check(!lease.TryResolveRetainedOperation(retained with { Control = retained.Control! with { Kind = kind == SessionControlKind.Interrupt ? SessionControlKind.Background : SessionControlKind.Interrupt } }), "wrong kind stays protected");
                Check(!lease.TryResolveRetainedOperation(retained with { Control = retained.Control! with { TargetFingerprint = new string('C', 64) } }), "wrong target evidence stays protected");
                Check(lease.GetRetainedOperation() == retained && !lease.CanControlSession(), "failed settlement leaves exact operation untouched");
                Check(lease.TryResolveRetainedOperation(retained) && lease.CanControlSession() && lease.CanSubmitComposer(), "own exact snapshot releases " + kind);
                Check(!lease.TryResolveRetainedOperation(retained), "settlement is one-use");
            }
            Check(gate.TryPeekRetainedOperation("endpoint", session, out var cleared) && cleared is null, "settled state retires");
        }
        foreach (var kind in Enum.GetValues<ComposerSubmissionKind>())
        foreach (bool paired in new[] { false, true })
        {
            using var lease = await gate.EnterAsync("endpoint", "ses_composer_" + kind + paired);
            var id = Guid.NewGuid(); var identity = kind == ComposerSubmissionKind.Prompt ? prompt : null;
            if (paired) lease.BeginComposerContinuation(id, kind, hash, identity);
            else lease.BeginComposerSubmission(id, kind, identity);
            var retained = lease.GetRetainedOperation()!;
            Check(retained.Prompt == identity && !lease.TryResolveRetainedOperation(retained), "prompt metadata is retained without releasing in-flight operation");
            if (paired) lease.CompleteComposerContinuation(id, NotificationInteractionStatus.OutcomeUnknown, NotificationInteractionStatus.OutcomeUnknown);
            else lease.CompleteComposerSubmission(id, NotificationInteractionStatus.OutcomeUnknown);
            if (paired)
                Check(!lease.TryResolveRetainedOperation(retained with { Control = null })
                    && !lease.TryResolveRetainedOperation(retained with { Composer = null }), "paired slots cannot settle independently");
            lease.BeginMutation("frm_unrelated", NotificationNavigationKind.Form);
            lease.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown);
            Check(lease.TryResolveRetainedOperation(retained) && lease.GetRetainedOperation() is null
                && lease.GetProtectionStatus("frm_unrelated", NotificationNavigationKind.Form) == NotificationInteractionStatus.OutcomeUnknown,
                "exact composer/control settlement leaves another kind's question unknown untouched");
        }
        Check(!gate.TryPeekRetainedOperation("illegal identity!", "ses_control", out _), "illegal probe is unreadable");
        using (var lease = await gate.EnterAsync("endpoint", "ses_agent"))
        {
            var id = Guid.NewGuid(); lease.BeginAgentSwitch(id, "agent"); lease.CompleteAgentSwitch(id, NotificationInteractionStatus.OutcomeUnknown);
            Check(lease.GetRetainedOperation() is null && !lease.TryResolveRetainedOperation(new(null, null))
                && lease.GetAgentSwitchProtection()?.OperationId == id, "general resolver never releases agent unknown");
        }
    }

    private static async Task GateAndContinuation()
    {
        var gate = new OpenCodeInteractionGate(); string hash = new('A', 64); var id = Guid.NewGuid();
        using (var lease = await gate.EnterAsync("endpoint", "ses_gate"))
        {
            lease.BeginSessionControl(id, SessionControlKind.StageRevert, hash);
            Check(!lease.CanSubmitComposer() && !lease.CanSwitchAgent() && !lease.CanControlSession(), "all control/send paths blocked by typed slot");
            Check(lease.GetSessionProtection() is null && lease.GetAgentSwitchProtection() is null
                && lease.CanSubmit("frm_x", NotificationNavigationKind.Form) && lease.CanSubmit("per_x", NotificationNavigationKind.Permission), "request guards unchanged");
            await Throws<InvalidOperationException>(() => { lease.CompleteSessionControl(Guid.NewGuid(), NotificationInteractionStatus.Succeeded); return Task.CompletedTask; }, "wrong settlement ID");
            lease.CompleteSessionControl(id, NotificationInteractionStatus.OutcomeUnknown);
        }
        using (var lease = await gate.EnterAsync("endpoint", "ses_gate"))
            Check(lease.GetSessionControlProtection()?.OperationId == id && !lease.CanControlSession(), "unknown persists without TTL");
        using (var lease = await gate.EnterAsync("endpoint", "ses_pair"))
        {
            lease.BeginComposerContinuation(id, ComposerSubmissionKind.Command, hash);
            Check(lease.GetComposerSubmissionProtection()?.OperationId == lease.GetSessionControlProtection()?.OperationId, "atomic same operation ID");
            await Throws<InvalidOperationException>(() => { lease.CompleteComposerSubmission(id, NotificationInteractionStatus.Succeeded); return Task.CompletedTask; }, "no independent paired settlement");
            await Throws<InvalidOperationException>(() => { lease.BeginComposerSubmission(Guid.NewGuid(), ComposerSubmissionKind.Prompt); return Task.CompletedTask; }, "no self bypass");
            lease.CompleteComposerContinuation(id, NotificationInteractionStatus.Succeeded, NotificationInteractionStatus.OutcomeUnknown);
            Check(lease.GetComposerSubmissionProtection() is null && lease.GetSessionControlProtection() is not null, "command 204 does not prove commit");
        }
        using (var lease = await gate.EnterAsync("endpoint", "ses_old"))
        {
            lease.BeginMutation("per_reject", NotificationNavigationKind.Permission, true);
            lease.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown);
            Check(!lease.CanSubmit("frm_other", NotificationNavigationKind.Form), "existing whole-session permission rejection semantics retained");
        }
        using var server = new Server { Stage = "{\"messageID\":\"msg_a\"}" };
        var continuationGate = new OpenCodeInteractionGate(); var coordinator = new OpenCodeSessionControlCoordinator(continuationGate); var origin = server.Origin();
        using var held = await continuationGate.EnterAsync(origin.Source.Identity, origin.SessionId);
        var first = await coordinator.PrepareContinuationAsync(origin, held, Empty, null, Current).WaitAsync(TimeSpan.FromSeconds(3));
        Check(first.Status == SessionControlStatus.ConfirmationRequired && first.RequiredConsent is not null && server.Mutations == 0, "fresh stage explicit consent, no lease reacquisition");
        var changed = await coordinator.PrepareContinuationAsync(origin, held, new("changed-draft", false), first.RequiredConsent, Current);
        Check(changed.Status == SessionControlStatus.ConfirmationRequired && changed.Permit is null, "exact draft consent required");
        server.Stage = "{\"messageID\":\"msg_z\"}";
        Check((await coordinator.PrepareContinuationAsync(origin, held, Empty, first.RequiredConsent, Current)).Status == SessionControlStatus.ConfirmationRequired, "new stage requires new consent");
        server.Stage = null;
        Check((await coordinator.PrepareContinuationAsync(origin, held, Empty, first.RequiredConsent, Current)).Status == SessionControlStatus.ConfirmationRequired,
            "cleared stage is also changed consent, not silent unstaged fallthrough");
        Check((await coordinator.PrepareContinuationAsync(origin, held, Empty, null, Current)).Status == SessionControlStatus.NoStage,
            "fresh unstaged invocation needs no continuation protection");
        server.Stage = "{\"messageID\":\"msg_a\"}";
        var permitted = await coordinator.PrepareContinuationAsync(origin, held, Empty, first.RequiredConsent, Current);
        Check(permitted.Status == SessionControlStatus.Ready && permitted.Permit is not null, "immutable permitted stage");
        using (var wrong = await continuationGate.EnterAsync(origin.Source.Identity, "ses_other"))
            Check((await coordinator.PrepareContinuationAsync(origin, wrong, Empty, first.RequiredConsent, Current)).Status == SessionControlStatus.Blocked, "wrong held lease rejected");
        using var client = server.Client();
        var operation = Guid.NewGuid();
        await client.SendPromptGuardedAsync(origin.SessionId, "continue", null,
            send => coordinator.TryStartContinuation(permitted.Permit!, held, operation, Empty, ComposerSubmissionKind.Prompt, Current, send), default);
        Check(server.Mutations == 1 && server.Requests.Count(r => r.Path.EndsWith("/prompt")) == 1
            && !server.Requests.Any(r => r.Path.EndsWith("/commit")), "one existing prompt POST; zero explicit commit");
        Check(!coordinator.TryStartContinuation(permitted.Permit!, held, operation, Empty, ComposerSubmissionKind.Prompt, Current, () => throw new Exception("duplicate")), "one-use permit");
        Check(coordinator.CompleteContinuation(permitted.Permit!, held, operation, NotificationInteractionStatus.Succeeded,
            NotificationInteractionStatus.Succeeded, Current) && held.CanControlSession(), "exact paired acceptance settlement");
        await ReviewUnstagedPolicy();
    }

    // r21-K: sending after an undo. The coordinator, not the page, decides when no question is needed.
    private const string PlainStage = "{\"messageID\":\"msg_a\"}";
    private const string SnapshotStage = "{\"messageID\":\"msg_a\",\"snapshot\":\"snap\",\"files\":[]}";
    private const string FileStage = "{\"messageID\":\"msg_a\",\"snapshot\":\"snap\",\"files\":["
        + "{\"file\":\"a.txt\",\"patch\":\"\",\"additions\":1,\"deletions\":0,\"status\":\"modified\"}]}";
    private static async Task ContinuationWithoutAsking()
    {
        const ComposerSubmissionKind prompt = ComposerSubmissionKind.Prompt;
        // The one fact behind "restored files": the stage's file list, not the presence of a snapshot.
        var snapshotOnly = new SessionControlRevert("msg_a", null, true, 0, new string('A', 64));
        var withFiles = snapshotOnly with { FileCount = 2 };
        Check(snapshotOnly.MayHaveFileEffects && !SessionControlContinuationRule.RestoredFiles(snapshotOnly)
            && SessionControlContinuationRule.RestoredFileCount(snapshotOnly) == 0
            && SessionControlContinuationRule.RestoredFiles(withFiles) && SessionControlContinuationRule.RestoredFileCount(withFiles) == 2
            && !SessionControlContinuationRule.RestoredFiles(null) && SessionControlContinuationRule.RestoredFileCount(null) == 0,
            "restored files = revert.files is not empty; a snapshot alone restored nothing");

        foreach (var stage in new[] { PlainStage, SnapshotStage })
        {
            using var server = new Server { Stage = stage }; var gate = new OpenCodeInteractionGate();
            var coordinator = new OpenCodeSessionControlCoordinator(gate);
            var origin = server.Origin() with { ObservedStage = new("msg_a") };
            using var held = await gate.EnterAsync(origin.Source.Identity, origin.SessionId);
            var ready = await coordinator.PrepareContinuationAsync(origin, held, Empty, null, Current, sends: prompt);
            Check(ready.Status == SessionControlStatus.Ready && ready.RequiredConsent is null && ready.Permit is { } permit
                && permit.Stage.MessageId == "msg_a" && permit.Stage.Fingerprint == ready.State!.Revert!.Fingerprint
                && ReferenceEquals(permit.Origin, origin) && permit.Draft == Empty && server.Mutations == 0,
                "prompt after a files-free undo that was on screen: permitted without consent, bound to the stage just read");
            Check(held.GetSessionControlProtection() is null && held.GetComposerSubmissionProtection() is null,
                "preparing installs no protection");
            // The permit is the same capability a confirmed send gets: exact lease, exact draft, one use, paired settlement.
            using var client = server.Client(); var operation = Guid.NewGuid();
            Check(!coordinator.TryStartContinuation(ready.Permit!, held, operation, new("another-draft", false), prompt, Current,
                () => throw new Exception("wrong draft started")), "the unasked permit still needs the exact draft");
            var again = await coordinator.PrepareContinuationAsync(origin, held, Empty, null, Current, sends: prompt);
            await client.SendPromptGuardedAsync(origin.SessionId, "continue", null,
                send => coordinator.TryStartContinuation(again.Permit!, held, operation, Empty, prompt, Current, send), default);
            Check(server.Mutations == 1 && server.Requests.Count(r => r.Path.EndsWith("/prompt")) == 1
                && !server.Requests.Any(r => r.Path.EndsWith("/commit"))
                && held.GetSessionControlProtection()?.Kind == SessionControlKind.RevertContinuation
                && held.GetSessionControlProtection()?.TargetFingerprint == again.Permit!.Stage.Fingerprint,
                "one prompt POST, no commit call, and the stage it commits is recorded under the lease");
            Check(!coordinator.TryStartContinuation(again.Permit!, held, operation, Empty, prompt, Current, () => throw new Exception("duplicate")), "one-use permit");
            Check(coordinator.CompleteContinuation(again.Permit!, held, operation, NotificationInteractionStatus.Succeeded,
                NotificationInteractionStatus.Succeeded, Current) && held.CanControlSession(), "accepted prompt settles both protections");
        }

        // Anything else found by the fresh read asks, exactly as before: the required consent names the stage read now.
        foreach (var (name, stage, observed, sends) in new (string, string, SessionControlObservedStage?, ComposerSubmissionKind?)[]
        {
            ("undo restored files", FileStage, new("msg_a"), prompt),
            ("server command", PlainStage, new("msg_a"), ComposerSubmissionKind.Command),
            ("kind not stated", PlainStage, new("msg_a"), null),
            ("another client undid further", "{\"messageID\":\"msg_z\"}", new("msg_a"), prompt),
            ("page was showing no undo", PlainStage, new(null), prompt),
            ("page had not read the undo state", PlainStage, null, prompt),
        })
        {
            using var server = new Server { Stage = stage }; var gate = new OpenCodeInteractionGate();
            var coordinator = new OpenCodeSessionControlCoordinator(gate);
            var origin = server.Origin() with { ObservedStage = observed };
            using var held = await gate.EnterAsync(origin.Source.Identity, origin.SessionId);
            var asked = await coordinator.PrepareContinuationAsync(origin, held, Empty, null, Current, sends: sends);
            var read = asked.State?.Revert?.Fingerprint;
            Check(asked.Status == SessionControlStatus.ConfirmationRequired && asked.Permit is null && read is not null
                && asked.RequiredConsent is { } consent && consent.StageFingerprint == read
                && consent.DraftFingerprint == Empty.Fingerprint && ReferenceEquals(consent.Origin, origin) && server.Mutations == 0,
                name + ": not committed silently; asks about the stage just read");
            var confirmed = await coordinator.PrepareContinuationAsync(origin, held, Empty, asked.RequiredConsent, Current, sends: sends);
            Check(confirmed.Status == SessionControlStatus.Ready && confirmed.Permit?.Stage.Fingerprint == read,
                name + ": the answer to that question permits that stage");
        }

        using (var server = new Server { Stage = FileStage })
        {
            var gate = new OpenCodeInteractionGate(); var coordinator = new OpenCodeSessionControlCoordinator(gate);
            var origin = server.Origin() with { ObservedStage = new("msg_a") };
            using var held = await gate.EnterAsync(origin.Source.Identity, origin.SessionId);
            var asked = await coordinator.PrepareContinuationAsync(origin, held, Empty, null, Current, sends: prompt);
            // While the question is open the undo is replaced by a plain one at the same message.
            server.Stage = PlainStage;
            var stale = await coordinator.PrepareContinuationAsync(origin, held, Empty, asked.RequiredConsent, Current, sends: prompt);
            Check(stale.Status == SessionControlStatus.ConfirmationRequired && stale.Permit is null
                && stale.RequiredConsent != asked.RequiredConsent,
                "an answer given for another stage is never swapped for the no-ask rule: it asks again");
            Check((await coordinator.PrepareContinuationAsync(origin, held, new("typed-more", false), asked.RequiredConsent, Current, sends: prompt)).Permit is null,
                "nor is an answer given for another draft");
        }

        // The guards that do not depend on consent hold on the unasked path too.
        using (var server = new Server { Stage = PlainStage })
        {
            var gate = new OpenCodeInteractionGate(); var coordinator = new OpenCodeSessionControlCoordinator(gate);
            var origin = server.Origin() with { ObservedStage = new("msg_a") };
            using (var wrong = await gate.EnterAsync(origin.Source.Identity, "ses_other"))
                Check((await coordinator.PrepareContinuationAsync(origin, wrong, Empty, null, Current, sends: prompt)).Status == SessionControlStatus.Blocked
                    && server.Requests.Count == 0, "a lease for another session is refused before any read");
            using (var held = await gate.EnterAsync(origin.Source.Identity, origin.SessionId))
            {
                int reads = server.Requests.Count;
                var lost = await coordinator.PrepareContinuationAsync(origin, held, Empty, null, _ => false, sends: prompt);
                Check(lost.Permit is null && lost.State is null && server.Requests.Count == reads, "no start authority: no read, no permit");
                held.BeginMutation("frm_unrelated", NotificationNavigationKind.Form);
                held.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown);
                var blocked = await coordinator.PrepareContinuationAsync(origin, held, Empty, null, Current, sends: prompt);
                Check(blocked.Status == SessionControlStatus.Blocked && blocked.Permit is null && blocked.RequiredConsent is null,
                    "an unresolved earlier request refuses a send that would commit an undo; it is not turned into a question");
            }
        }
        using (var server = new Server { Stage = PlainStage })
        {
            var gate = new OpenCodeInteractionGate(); var coordinator = new OpenCodeSessionControlCoordinator(gate);
            var origin = server.Origin() with { ObservedStage = new("msg_a") };
            using var held = await gate.EnterAsync(origin.Source.Identity, origin.SessionId);
            var earlier = Guid.NewGuid();
            held.BeginSessionControl(earlier, SessionControlKind.StageRevert, new string('C', 64));
            held.CompleteSessionControl(earlier, NotificationInteractionStatus.OutcomeUnknown);
            int reads = server.Requests.Count;
            Check((await coordinator.PrepareContinuationAsync(origin, held, Empty, null, Current, sends: prompt)).Status == SessionControlStatus.Blocked
                && server.Requests.Count == reads && held.GetSessionControlProtection()?.OperationId == earlier,
                "an undo whose outcome is unknown refuses the send before any read and stays protected");
        }
        using (var server = new Server { Stage = PlainStage, FailRefresh = true })
        {
            var gate = new OpenCodeInteractionGate(); var coordinator = new OpenCodeSessionControlCoordinator(gate);
            var origin = server.Origin() with { ObservedStage = new("msg_a") };
            server.Mutations = 1; // FailRefresh answers 500 to the state read from now on.
            using var held = await gate.EnterAsync(origin.Source.Identity, origin.SessionId);
            var unreadable = await coordinator.PrepareContinuationAsync(origin, held, Empty, null, Current, sends: prompt);
            Check(unreadable.Status == SessionControlStatus.ConfirmationRequired && unreadable.State is null
                && unreadable.RequiredConsent is null && unreadable.Permit is null,
                "a stage that cannot be read is never treated as plain or as absent: no permit and nothing to consent to");
        }
    }

    private static async Task ReviewUnstagedPolicy()
    {
        using var server = new Server(); var gate = new OpenCodeInteractionGate(); var origin = server.Origin();
        var coordinator = new OpenCodeSessionControlCoordinator(gate);
        using (var held = await gate.EnterAsync(origin.Source.Identity, origin.SessionId))
        {
            held.BeginMutation("frm_unrelated", NotificationNavigationKind.Form);
            held.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown);
            Check(held.CanSubmitComposer() && !held.CanControlSession(), "Form-only unknown has existing sender policy, not control eligibility");
            var preparation = await coordinator.PrepareContinuationAsync(origin, held, Empty, null, Current);
            Check(preparation.Status == SessionControlStatus.NoStage && preparation.State?.Revert is null
                && preparation.Permit is null && server.Mutations == 0, "fresh NoStage is returned without inventing a permit or changing sender policy");
            Check(held.GetProtectionStatus("frm_unrelated", NotificationNavigationKind.Form) == NotificationInteractionStatus.OutcomeUnknown
                && held.GetSessionControlProtection() is null && held.CanSubmitComposer(), "Form protection unchanged after unstaged read");
            server.Stage = "{\"messageID\":\"msg_a\"}";
            Check((await coordinator.PrepareContinuationAsync(origin, held, Empty, null, Current)).Status == SessionControlStatus.Blocked,
                "actual staged continuation still requires stricter control eligibility");
            int reads = server.Requests.Count;
            Check((await coordinator.PrepareContinuationAsync(origin, held, Empty, null, _ => false)).Permit is null
                && server.Requests.Count == reads, "NoStage reader does not bypass source/start authority");
        }
        server.Stage = null;
        var protectedGate = new OpenCodeInteractionGate(); var protectedCoordinator = new OpenCodeSessionControlCoordinator(protectedGate);
        using var protectedLease = await protectedGate.EnterAsync(origin.Source.Identity, origin.SessionId);
        var operationId = Guid.NewGuid();
        protectedLease.BeginSessionControl(operationId, SessionControlKind.RevertContinuation, new string('B', 64));
        protectedLease.CompleteSessionControl(operationId, NotificationInteractionStatus.OutcomeUnknown);
        int before = server.Requests.Count;
        Check((await protectedCoordinator.PrepareContinuationAsync(origin, protectedLease, Empty, null, Current)).Status == SessionControlStatus.Blocked
            && server.Requests.Count == before && !protectedLease.CanSubmitComposer()
            && protectedLease.GetSessionControlProtection()?.OperationId == operationId,
            "retained control protection blocks even an unstaged preparation; no read-to-unlock");
    }

    private static bool Start(Action action) { action(); return true; }
    private static string Error(string tag) => $"{{\"_tag\":\"{tag}\",\"message\":\"PRIVATE server body\""
        + (tag is "SessionBusyError" or "SessionNotFoundError" or "MessageNotFoundError" ? ",\"sessionID\":\"ses_control\"" : "")
        + (tag == "MessageNotFoundError" ? ",\"messageID\":\"msg_a\"" : "") + "}";
}

internal sealed class Server : HttpMessageHandler
{
    internal const string ModelInfo = "{\"id\":\"alias\",\"modelID\":\"provider-facing\",\"providerID\":\"provider\",\"name\":\"Choice\",\"capabilities\":{\"tools\":true,\"input\":[\"text\"],\"output\":[\"text\"]},\"variants\":[{\"id\":\"fast\"}],\"time\":{\"released\":1},\"cost\":[],\"status\":\"active\",\"enabled\":true,\"limit\":{\"context\":1000,\"output\":100}}";
    private readonly HttpClient _http;
    internal string Default = ModelInfo;
    internal string? Model, Stage;
    internal string? Title, ParentId;
    internal bool FailRefresh, CursorBudget, HasInbox, Deleted, Archived;
    // r29-u: a session that runs. While Running the server refuses stage and clear with 409. An interrupt marks it
    // stopping, and the wait answers once it has stopped; without an interrupt the wait does not answer.
    internal bool Running, IgnoreInterrupt, WakeAfterWait;
    private bool _stopping;
    internal int InboxUsers;
    internal string? InboxJson;
    internal TimeSpan? Timeout;
    /// <summary>Answers a request instead of the fake routes when it returns a task; the request is still recorded.</summary>
    internal Func<HttpRequestMessage, Task<HttpResponseMessage>?>? OnRoute;
    internal int Mutations, HistoryReads;
    internal string LastBody = "";
    internal Func<HttpRequestMessage, Task<HttpResponseMessage>>? OnMutation;
    internal CancellationToken MutationToken;
    internal CancellationToken RequestToken;
    internal readonly List<(string Method, string Path, string Query, string Host)> Requests = new();
    internal string History = Page("{\"id\":\"msg_i\",\"type\":\"idle\",\"time\":{\"created\":3},\"outcome\":\"succeeded\"},"
        + User("msg_a", 2, "newer") + "," + User("msg_z", 1, "older", true));
    internal Server() { _http = new(this, false); }
    internal OpenCodeClient Client() => new(_http, Timeout is { } timeout
        ? new() { BaseUrl = "https://control.invalid", AuthenticationMode = OpenCodeAuthenticationMode.None, Timeout = timeout }
        : new() { BaseUrl = "https://control.invalid", AuthenticationMode = OpenCodeAuthenticationMode.None }, true);
    internal SessionControlOrigin Origin() => new(new OpenCodePageSource("control-endpoint", 7, Client), 7, "ses_control", 1);
    internal static string Page(string rows, string? next = null) => "{\"data\":[" + rows + "],\"cursor\":{\"next\":" + JsonSerializer.Serialize(next) + "}}";
    internal static string User(string id, int created, string text, bool references = false) => $"{{\"id\":\"{id}\",\"type\":\"user\",\"time\":{{\"created\":{created}}},\"text\":{JsonSerializer.Serialize(text)}"
        + (references ? ",\"files\":[{\"data\":\"\",\"mime\":\"text/plain\",\"source\":{\"type\":\"uri\",\"uri\":\"https://never-fetch.invalid/private\"}}],\"agents\":[{\"name\":\"agent\"}],\"skills\":[{\"id\":\"skill\",\"name\":\"Skill\"}]" : "") + "}";
    internal static HttpResponseMessage Json(int status, string json) => new((HttpStatusCode)status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!; Requests.Add((request.Method.Method, uri.AbsolutePath, uri.Query, uri.Host));
        RequestToken = cancellationToken;
        if (OnRoute?.Invoke(request) is { } routed) return await routed;
        if (request.Method != HttpMethod.Get)
        {
            MutationToken = cancellationToken;
            Mutations++; LastBody = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            if (uri.AbsolutePath.EndsWith("/interrupt"))
            {
                bool interrupted = Running; _stopping = Running && !IgnoreInterrupt;
                return Json(200, "{\"interrupted\":" + (interrupted ? "true" : "false") + "}");
            }
            if (uri.AbsolutePath.EndsWith("/wait") && OnMutation is null)
            {
                if (Running && !_stopping) await Task.Delay(System.Threading.Timeout.Infinite, cancellationToken);
                Running = WakeAfterWait; _stopping = false;
                return Json(204, "");
            }
            if (OnMutation is not null) return await OnMutation(request);
            const string busy = "{\"_tag\":\"SessionBusyError\",\"message\":\"Session is busy\",\"sessionID\":\"ses_control\"}";
            if (Running && (uri.AbsolutePath.EndsWith("/revert/stage") || uri.AbsolutePath.EndsWith("/revert"))) return Json(409, busy);
            if (uri.AbsolutePath.EndsWith("/revert/stage"))
            {
                using var body = JsonDocument.Parse(LastBody);
                Stage = "{\"messageID\":" + body.RootElement.GetProperty("messageID").GetRawText() + "}";
                return Json(200, "{\"data\":" + Stage + "}");
            }
            if (uri.AbsolutePath.EndsWith("/prompt"))
            {
                using var body = JsonDocument.Parse(LastBody);
                return Json(200, JsonSerializer.Serialize(new { data = new { id = body.RootElement.GetProperty("id").GetString(),
                    sessionID = "ses_control", type = "user", payload = new { text = body.RootElement.GetProperty("text").GetString() } } }));
            }
            if (uri.AbsolutePath.EndsWith("/revert")) Stage = null;
            if (uri.AbsolutePath.EndsWith("/model")) { using var body = JsonDocument.Parse(LastBody); Model = body.RootElement.GetProperty("model").GetRawText(); }
            return Json(204, "");
        }
        if (uri.AbsolutePath == "/api/model") return Json(200, "{\"location\":{\"directory\":\"/work space\"},\"data\":[" + ModelInfo + "]}");
        if (uri.AbsolutePath == "/api/model/default") return Json(200, "{\"location\":{\"directory\":\"/work space\"},\"data\":" + Default + "}");
        if (uri.AbsolutePath == "/api/session/active") return Json(200, "{\"data\":{}}");
        if (uri.AbsolutePath == "/api/session/ses_control")
        {
            if (FailRefresh && Mutations != 0) return Json(500, "{}");
            if (Deleted) return Json(404, "{\"_tag\":\"SessionNotFoundError\",\"message\":\"missing\",\"sessionID\":\"ses_control\"}");
            return Json(200, "{\"data\":{\"id\":\"ses_control\",\"projectID\":\"project\",\"cost\":0,\"tokens\":{},\"time\":{\"created\":1,\"updated\":3" + (Archived ? ",\"archived\":4" : "") + "},\"location\":{\"directory\":\"/work space\"}"
                + (Title is null ? "" : ",\"title\":" + JsonSerializer.Serialize(Title)) + (ParentId is null ? "" : ",\"parentID\":" + JsonSerializer.Serialize(ParentId))
                + (Model is null ? "" : ",\"model\":" + Model) + (Stage is null ? "" : ",\"revert\":" + Stage) + "}}");
        }
        if (uri.AbsolutePath.EndsWith("/message"))
        {
            HistoryReads++;
            return Json(200, CursorBudget ? Page(User("msg_page" + HistoryReads, 100 - HistoryReads, "x"), "cursor" + HistoryReads) : History);
        }
        if (uri.AbsolutePath.EndsWith("/inbox") && InboxJson is not null) return Json(200, InboxJson);
        if (uri.AbsolutePath.EndsWith("/inbox") && InboxUsers > 0)
            return Json(200, "{\"data\":[" + string.Join(",", Enumerable.Range(0, InboxUsers).Select(i =>
                "{\"id\":\"inb_queued" + i + "\",\"sessionID\":\"ses_control\",\"type\":\"user\",\"payload\":{\"text\":\"queued\"}}")) + "]}");
        if (uri.AbsolutePath.EndsWith("/inbox") && HasInbox)
            return Json(200, "{\"data\":[{\"id\":\"inb_pending\",\"sessionID\":\"ses_control\",\"type\":\"user\",\"payload\":{\"text\":\"pending\"}}]}");
        if (uri.AbsolutePath.EndsWith("/permission") || uri.AbsolutePath.EndsWith("/form") || uri.AbsolutePath.EndsWith("/inbox")) return Json(200, "{\"data\":[]}");
        throw new InvalidOperationException("Unexpected fake route.");
    }
    protected override void Dispose(bool disposing) { if (disposing) _http.Dispose(); base.Dispose(disposing); }
}
