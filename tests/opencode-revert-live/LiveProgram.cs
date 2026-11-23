using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;

internal static class LiveProgram
{
    private static readonly OpenCodeInteractionGate Gate = new();
    private static readonly List<string> CreatedSessions = new();
    private static readonly HashSet<string> DeletedSessions = new(StringComparer.Ordinal);
    private static readonly List<object> Findings = new();
    private static readonly Dictionary<string, int> Exceptions = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, (int Pass, int Fail)> Counts = new(StringComparer.Ordinal);
    private static readonly CancellationTokenSource Lifetime = new(TimeSpan.FromSeconds(210));
    private static OpenCodePageSource _source = null!;
    private static OpenCodeClientOptions _options = null!;
    private static HttpClient _http = null!;
    private static WireCapture _wire = null!;
    private static string _evidence = "", _directory = "", _directoryUnc = "", _scenario = "setup";
    private static int _pass, _fail, _scenarioFirstRequest;
    private static CancellationToken Ct => Lifetime.Token;
    private static bool Owns(SessionControlOrigin origin) => ReferenceEquals(origin.Source, _source)
        && origin.Revision == _source.Revision && origin.OwnerGeneration == 1
        && CreatedSessions.Contains(origin.SessionId) && !origin.Source.IsRevoked;
    private static OpenCodeClient Client() => new(_http, _options, transportSafetyConfirmed: true);

    private static void Check(bool value, string sentence)
    {
        if (value) _pass++; else _fail++;
        var counts = Counts.GetValueOrDefault(_scenario);
        Counts[_scenario] = (counts.Pass + (value ? 1 : 0), counts.Fail + (value ? 0 : 1));
        Console.WriteLine((value ? "PASS " : "FAIL ") + _scenario + ": " + sentence);
        if (!value) Findings.Add(new { scenario = _scenario, expected = sentence,
            first_request = _scenarioFirstRequest, last_request = _wire?.Count ?? 0,
            evidence = "answers.jsonl and observations.jsonl" });
    }

    private static void Observe(string fact, object actual)
    {
        string line = JsonSerializer.Serialize(new { scenario = _scenario, fact, actual });
        File.AppendAllText(Path.Combine(_evidence, "observations.jsonl"), line + "\n", Encoding.UTF8);
        Console.WriteLine("OBSERVE " + line);
    }

    private static void Begin(string scenario)
    {
        _scenario = scenario;
        _wire.Scenario = scenario;
        _scenarioFirstRequest = _wire.Count + 1;
        Console.WriteLine("SCENARIO " + scenario);
    }

    public static async Task<int> Main(string[] args)
    {
        var watch = Stopwatch.StartNew();
        int exit = 2;
        try
        {
            var arguments = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < args.Length; i += 2) arguments.Add(args[i], args[i + 1]);
            _evidence = arguments["--evidence"];
            _directory = arguments["--directory"];
            _directoryUnc = arguments["--directory-unc"];
            string passwordFile = arguments["--password-file"];
            var uri = new Uri(arguments["--base-url"]);
            if (uri.Scheme != "http" || uri.Host != "127.0.0.1" || uri.Port is 49375 or 18789
                || uri.Port <= 0 || uri.AbsolutePath != "/" || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "")
                throw new HarnessException("Only the explicit self-started loopback URL is permitted.");
            if (!_directory.StartsWith("/", StringComparison.Ordinal) || !_directory.EndsWith("/repository", StringComparison.Ordinal)
                || !(_directoryUnc.StartsWith(@"\\wsl.localhost\", StringComparison.OrdinalIgnoreCase)
                    || _directoryUnc.StartsWith(@"\\wsl$\", StringComparison.OrdinalIgnoreCase)))
                throw new HarnessException("Expected the script's WSL repository and its WSL UNC path.");
            string runUnc = Path.GetDirectoryName(_directoryUnc)!;
            if (!string.Equals(Path.GetFullPath(passwordFile), Path.Combine(runUnc, "password"), StringComparison.OrdinalIgnoreCase))
                throw new HarnessException("The password file must be this run's newly created file.");
            string secret = File.ReadAllText(passwordFile).Trim();
            if (secret.Length != 48 || !secret.All(Uri.IsHexDigit)) throw new HarnessException("Invalid per-run password file.");
            _wire = new WireCapture(uri, _evidence, secret);
            _http = new HttpClient(_wire) { Timeout = Timeout.InfiniteTimeSpan };
            _options = new() { BaseUrl = uri.AbsoluteUri, AuthenticationMode = OpenCodeAuthenticationMode.Basic,
                Username = "opencode", Secret = secret };
            _source = new OpenCodePageSource("revert-live:" + uri.Port, 1, Client);
            using (var isolation = JsonDocument.Parse(File.ReadAllText(Path.Combine(runUnc, "config-before-api.json"))))
                Console.WriteLine("INFO native built-in server plugins: " + isolation.RootElement.GetProperty("builtin_plugins").GetRawText());
            Check(File.ReadAllText(Path.Combine(_directoryUnc, "kept.txt")) == "kept-before\n", "Windows reads the isolated repository through UNC");

            await Scenario("S1", NoFilesAsync);
            await Scenario("S2", rig => FileChoiceAsync(rig, SessionRevertFileChoice.RestoreFiles));
            await Scenario("S3", rig => FileChoiceAsync(rig, SessionRevertFileChoice.KeepFiles));
            await Scenario("S4", rig => FileChoiceAsync(rig, SessionRevertFileChoice.Cancelled));
            await Scenario("S5", EarlierAndMovingAsync);
            await Scenario("S7", FinalizedByPromptAsync);
            await Scenario("S8", RunningAsync);
            await Scenario("S9", OlderPageAsync);
            await Scenario("S10", QueuedAsync);
            Begin("S11");
            Check(_wire.MessagePages.Count > 0, "real message pages were collected");
            foreach (var page in _wire.MessagePages)
                Check(page.PageAccepted == true, $"message page request {page.Index} was accepted by GetRevertFilePageAsync's own parser");
            Observe("Every real message type returned", _wire.Types.OrderBy(type => type, StringComparer.Ordinal).ToArray());
            Check(_wire.AssistantShape is not null, "a real assistant time/snapshot shape was collected");
            if (_wire.AssistantShape is not null) Observe("Assistant time and snapshot (keys/value kinds only)", _wire.AssistantShape);
            Begin("S12");
            using (var client = Client())
            {
                var list = await client.ListSessionsAsync(new() { Directory = _directory, Limit = 100 }, Ct);
                Observe("Final session list", list.Data!.Select(session => session.Id).ToArray());
                Check(CreatedSessions.Count > 0, "the harness created real sessions");
                Check(CreatedSessions.All(DeletedSessions.Contains), "every created session was deleted through the product's guarded delete call");
                Check(!list.Data!.Any(session => session.Id is { } id && CreatedSessions.Contains(id)), "the real session list no longer contains any harness session");
            }
            exit = _fail == 0 ? 0 : 1;
        }
        catch (Exception error)
        {
            if (_wire is { SuccessfulResponses: 0 } && _wire.Rows.Any(row => row.Status == 0))
                Console.WriteLine("STOP Windows cannot reach the harness WSL port on 127.0.0.1; no alternate bind was attempted.");
            else Console.WriteLine("STOP " + error.GetType().Name + ": " + error.Message);
            if (_wire is not null) Check(false, "the end-to-end run completed without a setup/transport stop");
            exit = 2;
        }
        finally
        {
            watch.Stop();
            if (_wire is not null)
            {
                _wire.Flush();
                _http.Dispose();
                _source?.Revoke();
            }
            if (Directory.Exists(_evidence))
            {
                File.WriteAllText(Path.Combine(_evidence, "findings.json"), JsonSerializer.Serialize(Findings,
                    new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
                File.WriteAllText(Path.Combine(_evidence, "summary.json"), JsonSerializer.Serialize(new {
                    exit, pass = _pass, fail = _fail, seconds = watch.Elapsed.TotalSeconds,
                    scenarios = Counts.ToDictionary(pair => pair.Key, pair => new { pass = pair.Value.Pass, fail = pair.Value.Fail }),
                    created_sessions = CreatedSessions.Count, deleted_sessions = DeletedSessions.Count,
                    message_pages = _wire?.MessagePages.Count ?? 0,
                    limitations = new[] { "No page classes, UI, desktop, real owner service/plugins or owner history", "Only message types emitted by these scripted scenarios" },
                }, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
            }
            Console.WriteLine($"SUMMARY pass={_pass} fail={_fail} LIVE_PROGRAM_EXIT={exit}");
            Lifetime.Dispose();
        }
        return exit;
    }

    private static async Task Scenario(string name, Func<Rig, Task> action)
    {
        Begin(name);
        ResetFiles();
        Rig? rig = null;
        try
        {
            using var client = Client();
            var session = await client.CreateSessionAsync(_directory, Ct);
            rig = new(session.Id!);
            CreatedSessions.Add(rig.Id);
            var state = await client.GetSessionControlStateAsync(rig.Id, Ct);
            Check(state.Directory == _directory && state.Revert is null, "fresh session belongs to the test repository and has no stage");
            await action(rig);
        }
        catch (Exception error) when (error is not StopRunException)
        {
            if (error is OperationCanceledException || _wire.SuccessfulResponses == 0) throw;
            Observe("Scenario exception", new { type = error.GetType().Name, error.Message });
            Check(false, "the scenario reached all its required checks");
            string signature = error.GetType().Name + ": " + error.Message;
            Exceptions[signature] = Exceptions.GetValueOrDefault(signature) + 1;
            if (Exceptions[signature] >= 2)
                throw new StopRunException("Two scenarios failed with the same unexplained exception; see their answers and observations.");
        }
        finally
        {
            if (rig is not null) await DeleteAsync(rig);
        }
    }

    private static void ResetFiles()
    {
        // The server is idle and the preceding session has been deleted; only these self-created names are removed.
        foreach (string name in new[] { "new.txt", "b.txt", "c.txt", "first.txt" }) File.Delete(Path.Combine(_directoryUnc, name));
        File.WriteAllText(Path.Combine(_directoryUnc, "kept.txt"), "kept-before\n", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(_directoryUnc, "anchor.txt"), "anchor-before\n", new UTF8Encoding(false));
    }

    private static async Task DeleteAsync(Rig rig)
    {
        try
        {
            using var lease = await Gate.EnterAsync(_source.Identity, rig.Id);
            if (!lease.CanControlSession())
            {
                Check(false, "session cleanup is permitted by the product gate; unknown protection is never bypassed");
                return;
            }
            using var client = Client();
            var operation = Guid.NewGuid();
            bool started = false;
            try
            {
                await client.DeleteSessionGuardedAsync(rig.Id, send => _source.TryExecute(CancellationToken.None, () => {
                    lease.BeginSessionControl(operation, SessionControlKind.DeleteRoot, SessionControlJson.Hash(new { rig.Id }));
                    started = true; send();
                }));
                lease.CompleteSessionControl(operation, NotificationInteractionStatus.Succeeded);
                DeletedSessions.Add(rig.Id);
                Check(true, "session deleted through DeleteSessionGuardedAsync (HTTP 204)");
            }
            catch
            {
                if (started) lease.CompleteSessionControl(operation, NotificationInteractionStatus.OutcomeUnknown);
                throw;
            }
        }
        catch (Exception error)
        {
            Observe("Session cleanup exception", new { type = error.GetType().Name, error.Message });
            Check(false, "session deletion completed through the product call");
        }
    }

    private static async Task<string> SendAsync(Rig rig, string text, bool wait = true, string? delivery = null, bool continuation = false)
    {
        using var client = Client();
        var prepared = await client.PreparePromptAsync(rig.Id, text, null, Ct, delivery);
        using (var lease = await Gate.EnterAsync(_source.Identity, rig.Id, Ct))
        {
            if (!lease.CanSubmitComposer()) throw new HarnessException("Product gate blocked this prompt; it was not sent.");
            var operation = Guid.NewGuid();
            SessionControlContinuationPermit? permit = null;
            var origin = rig.Origin with { ObservedStage = new(rig.StageId) };
            var draft = new SessionControlDraft(prepared.PayloadFingerprint, false);
            if (continuation)
            {
                var ready = await rig.Coordinator.PrepareContinuationAsync(origin, lease, draft, null, Owns, Ct, ComposerSubmissionKind.Prompt);
                if (ready.Status == SessionControlStatus.ConfirmationRequired && ready.RequiredConsent is not null)
                    ready = await rig.Coordinator.PrepareContinuationAsync(origin, lease, draft, ready.RequiredConsent, Owns, Ct, ComposerSubmissionKind.Prompt);
                if (ready.Permit is null) throw new HarnessException("Product continuation preparation did not permit the scenario prompt.");
                permit = ready.Permit;
            }
            bool started = false;
            bool Start(Action send)
            {
                if (permit is not null)
                    return rig.Coordinator.TryStartContinuation(permit, lease, operation, draft, ComposerSubmissionKind.Prompt,
                        Owns, () => { started = true; send(); }, Ct, new(prepared.Id, prepared.PayloadFingerprint));
                return _source.TryExecute(Ct, () => {
                    lease.BeginComposerSubmission(operation, ComposerSubmissionKind.Prompt, new(prepared.Id, prepared.PayloadFingerprint));
                    started = true; send();
                });
            }
            void Complete(NotificationInteractionStatus status)
            {
                if (!started) return;
                if (permit is not null) rig.Coordinator.CompleteContinuation(permit, lease, operation, status, status, Owns);
                else lease.CompleteComposerSubmission(operation, status);
            }
            try
            {
                var receipt = await client.SendPreparedPromptGuardedAsync(prepared, Start, Ct);
                Check(receipt.Id == prepared.Id && receipt.Payload?.Text == text, "real prompt receipt matches the submitted client ID and text");
                Complete(NotificationInteractionStatus.Succeeded);
            }
            catch { Complete(NotificationInteractionStatus.OutcomeUnknown); throw; }
        }
        if (wait)
        {
            bool delivered = false;
            var deadline = Stopwatch.StartNew();
            while (deadline.Elapsed < TimeSpan.FromSeconds(10))
            {
                if (await client.GetPromptMessageAsync(rig.Id, prepared.Id, Ct) is not null) { delivered = true; break; }
                await Task.Delay(50, Ct);
            }
            Check(delivered, "the exact prompted user message was durably delivered");
            if (!delivered) throw new HarnessException("Prompt delivery was not observed; no prompt retry was attempted.");
            Check(await client.WaitForIdleAsync(rig.Id, Ct) == SessionWaitOutcome.Idle, "product WaitForIdleAsync reached real server idle");
            var page = await client.GetRevertFilePageAsync(rig.Id, null, Ct);
            Check(page.Messages.Any(message => message.MessageId == prepared.Id && message.Type == "user"), "the real metadata page contains this prompted user ID");
            Check(page.Messages.Where(message => message.Type == "assistant").All(message => message.Completed), "assistant rows after idle are completed");
        }
        return prepared.Id;
    }

    private static async Task<SessionRevertResult> RevertAsync(Rig rig, string? messageId,
        SessionRevertFileChoice choice = SessionRevertFileChoice.RestoreFiles, Action<SessionRevertFileDecision>? inspect = null,
        bool stopFirst = false)
    {
        var request = messageId is null ? new SessionRevertRequest(SessionControlKind.ClearRevert)
            : new(SessionControlKind.StageRevert, messageId, StopFirst: stopFirst, StopIfBusy: false);
        var result = await rig.Coordinator.RevertAsync(rig.Origin, request, Guid.NewGuid(), Owns, Ct, (decision, _) => {
            rig.Decisions.Add(decision);
            Observe("File question", new { knowledge = decision.Knowledge.ToString(), files = decision.Files.ToArray(),
                decision.CanKeepFiles, choices = decision.Choices.Select(value => value.ToString()).ToArray(),
                wording_class = decision.Knowledge == SessionRevertFileKnowledge.Unknown ? "unknown" : "known files",
                answer = choice.ToString() });
            inspect?.Invoke(decision);
            return Task.FromResult(choice);
        });
        rig.StageId = result.Stage?.MessageId;
        Observe("Coordinator result", new { status = result.Status.ToString(), cause = result.Cause.ToString(), result.Stopped,
            result.StateKnown, result.HttpStatus, result.Queued, stage = result.Stage?.MessageId,
            files = result.Stage?.Files.Select(file => file.Path).ToArray() });
        return result;
    }

    private static async Task<SessionControlState> StateAsync(Rig rig)
    {
        using var client = Client();
        var state = await client.GetSessionControlStateAsync(rig.Id, Ct);
        Observe("Session stage", new { message = state.Revert?.MessageId, files = state.Revert?.Files.Select(file => file.Path).ToArray(),
            count = state.Revert?.FileCount, snapshot = state.Revert?.HasSnapshot });
        return state;
    }

    private static bool Exactly(IEnumerable<string>? actual, params string[] expected)
        => actual is not null && actual.OrderBy(path => path, StringComparer.Ordinal).SequenceEqual(expected.OrderBy(path => path, StringComparer.Ordinal));

    private static void FileCheck(string name, string? expected)
    {
        string path = Path.Combine(_directoryUnc, name);
        string? actual = File.Exists(path) ? File.ReadAllText(path) : null;
        Observe("File " + name, new { exists = actual is not null, content = actual });
        Check(actual == expected, expected is null ? name + " is absent on disk" : name + " has the required content on disk");
    }

    private static async Task NoFilesAsync(Rig rig)
    {
        string target = await SendAsync(rig, "S1 plain text");
        var result = await RevertAsync(rig, target);
        Check(rig.Decisions.Count == 0, "text-only withdrawal does not call chooseFiles");
        Check(result.Status == SessionRevertStatus.Done, "text-only withdrawal returns Done");
        var state = await StateAsync(rig);
        Check(state.Revert is { } stage && stage.MessageId == target && stage.FileCount == 0, "real state stages this user message with zero files");
        await RestoreAsync(rig);
    }

    private static async Task RestoreAsync(Rig rig)
    {
        int questions = rig.Decisions.Count;
        var result = await RevertAsync(rig, null);
        Check(result.Status == SessionRevertStatus.Done, "restore returns Done");
        Check(rig.Decisions.Count == questions, "restore asks no file question");
        Check((await StateAsync(rig)).Revert is null, "restore clears the real session stage");
    }

    private static async Task FileChoiceAsync(Rig rig, SessionRevertFileChoice choice)
    {
        string target = await SendAsync(rig, "[[write new.txt=ai-new\\n]] [[write kept.txt=ai-kept\\n]]");
        FileCheck("new.txt", "ai-new\n");
        FileCheck("kept.txt", "ai-kept\n");
        int from = _wire.Count;
        var result = await RevertAsync(rig, target, choice, decision => {
            Check(decision.Knowledge == SessionRevertFileKnowledge.PossibleFiles, "the decision is known possible files, not unknown");
            Check(Exactly(decision.Files, "new.txt", "kept.txt"), "the decision lists exactly new.txt and kept.txt");
            Check(decision.CanKeepFiles && decision.Choices.Contains(SessionRevertFileChoice.KeepFiles), "keeping the files is offered");
        });
        Check(rig.Decisions.Count == 1, "chooseFiles is called exactly once");
        var requests = _wire.Rows.Where(row => row.Index > from && row.Path.EndsWith("/revert/stage", StringComparison.Ordinal)).ToArray();
        var state = await StateAsync(rig);
        if (choice == SessionRevertFileChoice.Cancelled)
        {
            Check(result.Status == SessionRevertStatus.Cancelled, "cancel returns Cancelled");
            Check(requests.Length == 0, "cancel sends no stage request");
            Check(state.Revert is null, "cancel leaves no stage");
            FileCheck("new.txt", "ai-new\n"); FileCheck("kept.txt", "ai-kept\n");
            return;
        }
        Check(result.Status == SessionRevertStatus.Done, "the chosen withdrawal returns Done");
        Check(requests.Length == 1, "the chosen withdrawal sends exactly one stage request");
        if (choice == SessionRevertFileChoice.KeepFiles)
        {
            using var body = requests.Length == 1 ? JsonDocument.Parse(requests[0].Request!) : null;
            Check(body is not null && body.RootElement.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.False,
                "only-message withdrawal sends files:false in its real request body");
            FileCheck("new.txt", "ai-new\n"); FileCheck("kept.txt", "ai-kept\n");
            Check(state.Revert is { } stage && stage.MessageId == target && stage.FileCount == 0, "only-message stage names the target and lists zero files");
        }
        else
        {
            FileCheck("new.txt", null); FileCheck("kept.txt", "kept-before\n");
            Check(state.Revert is { } stage && stage.MessageId == target && Exactly(stage.Files.Select(file => file.Path), "new.txt", "kept.txt"),
                "restore-files stage names the target and both restored files");
        }
        await RestoreAsync(rig);
        FileCheck("new.txt", "ai-new\n"); FileCheck("kept.txt", "ai-kept\n");
    }

    private static async Task EarlierAndMovingAsync(Rig rig)
    {
        string first = await SendAsync(rig, "S5 turn one, no file");
        string second = await SendAsync(rig, "[[write b.txt=turn-two\\n]]");
        await SendAsync(rig, "[[write c.txt=turn-three\\n]]");
        var result = await RevertAsync(rig, second, inspect: decision =>
            Check(Exactly(decision.Files, "b.txt", "c.txt"), "withdrawing turn two lists both turn-two and turn-three files"));
        Check(result.Status == SessionRevertStatus.Done && rig.Decisions.Count == 1, "earlier-turn withdrawal asks once and returns Done");
        FileCheck("b.txt", null); FileCheck("c.txt", null);
        var state = await StateAsync(rig);
        Check(state.Revert is { } stage && stage.MessageId == second && Exactly(stage.Files.Select(file => file.Path), "b.txt", "c.txt"),
            "real state is staged at turn two with both files");
        Begin("S6");
        rig.Decisions.Clear();
        result = await RevertAsync(rig, first, inspect: decision => {
            Check(decision.RequiresConfirmation, "moving the file-restoring stage asks a question");
            Check(!decision.CanKeepFiles && !decision.Choices.Contains(SessionRevertFileChoice.KeepFiles), "only-message withdrawal is not offered over a file-restoring stage");
            Check(Exactly(decision.Files, "b.txt", "c.txt"), "moving the stage still lists both restored files");
        });
        Check(result.Status == SessionRevertStatus.Done && rig.Decisions.Count == 1, "moving to turn one asks once and returns Done");
        Check((await StateAsync(rig)).Revert?.MessageId == first, "the real stage moved to turn one's user message");
        FileCheck("b.txt", null); FileCheck("c.txt", null);
        await RestoreAsync(rig);
        FileCheck("b.txt", "turn-two\n"); FileCheck("c.txt", "turn-three\n");
    }

    private static async Task<List<SessionRevertFileMessage>> HistoryAsync(Rig rig)
    {
        using var client = Client();
        var rows = new List<SessionRevertFileMessage>();
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        do
        {
            var page = await client.GetRevertFilePageAsync(rig.Id, cursor, Ct);
            rows.AddRange(page.Messages);
            cursor = page.NextCursor;
            if (cursor is not null && !cursors.Add(cursor)) throw new HarnessException("Real history cursor repeated; paging stopped.");
        } while (cursor is not null);
        return rows;
    }

    private static async Task FinalizedByPromptAsync(Rig rig)
    {
        string first = await SendAsync(rig, "S7 first turn");
        await SendAsync(rig, "S7 second turn");
        var before = await HistoryAsync(rig);
        var withdrawn = before.Take(before.FindIndex(message => message.MessageId == first) + 1).Select(message => message.MessageId).ToArray();
        Check(withdrawn.Length > 1, "the real tail to be withdrawn contains the first and later turns");
        Check((await RevertAsync(rig, first)).Status == SessionRevertStatus.Done, "the initial withdrawal is staged");
        await SendAsync(rig, "S7 replacement prompt", continuation: true);
        var history = await HistoryAsync(rig);
        Check(!history.Any(message => withdrawn.Contains(message.MessageId)), "the next prompt permanently removes every withdrawn history row");
        Check((await StateAsync(rig)).Revert is null, "the next prompt clears the stage");
        var redo = await RevertAsync(rig, null);
        Check(redo.Status == SessionRevertStatus.NotDone || redo.Status == SessionRevertStatus.Done && redo.Stage is null,
            "restore after finalization is refused or an unstaged no-op");
        Check(!(await HistoryAsync(rig)).Any(message => withdrawn.Contains(message.MessageId)), "restore does not bring the finalized messages back");
        Check((await StateAsync(rig)).Revert is null, "restore after finalization leaves no stage");
    }

    private static int DelayCount()
    {
        string log = Path.Combine(Path.GetDirectoryName(_directoryUnc)!, "model-events.jsonl");
        return File.ReadLines(log).Count(line => line.Contains("\"event\":\"delay-open\"", StringComparison.Ordinal));
    }

    private static async Task RunningProofAsync(Rig rig, int previousDelays)
    {
        using var client = Client();
        var watch = Stopwatch.StartNew();
        bool running = false, delayed = false;
        while (watch.Elapsed < TimeSpan.FromSeconds(10))
        {
            var active = await client.GetActiveSessionsAsync(Ct);
            running = active.Data!.TryGetValue(rig.Id, out var state) && state.Type == "running";
            delayed = DelayCount() > previousDelays;
            if (running && delayed) break;
            await Task.Delay(100, Ct);
        }
        Check(running, "the product's real active-session read reports this session running");
        Check(delayed, "the harness's scripted endpoint has the 25-second answer open");
        if (!running || !delayed) throw new HarnessException("Could not establish the required real running delay.");
    }

    private static async Task RunningAsync(Rig rig)
    {
        int delays = DelayCount();
        string target = await SendAsync(rig, "S8 [[delay 25]]", wait: false);
        await RunningProofAsync(rig, delays);
        int from = _wire.Count;
        var result = await RevertAsync(rig, target, stopFirst: true, inspect: decision =>
            Check(decision.Knowledge == SessionRevertFileKnowledge.Unknown, "running withdrawal asks with unknown-file wording before stopping"));
        Check(rig.Decisions.Count == 1, "running withdrawal asks exactly one unknown-file question");
        Check(result.Status == SessionRevertStatus.Done && result.Stopped, "stop-running-and-withdraw stops the run and returns Done");
        var operations = _wire.Rows.Where(row => row.Index > from && row.Method != "GET").Select(row => row.Path).ToArray();
        Observe("Running mutation/wait sequence", operations);
        Check(operations.Length == 3 && operations[0].EndsWith("/interrupt", StringComparison.Ordinal)
            && operations[1].EndsWith("/wait", StringComparison.Ordinal) && operations[2].EndsWith("/revert/stage", StringComparison.Ordinal),
            "real requests are interrupt, wait, then stage in that order");
        Check((await StateAsync(rig)).Revert?.MessageId == target, "the running turn is now the stage boundary");
        using var client = Client();
        Check(await client.WaitForIdleAsync(rig.Id, Ct) == SessionWaitOutcome.Idle, "the session is idle after stop-and-stage");
        Check(!(await client.GetActiveSessionsAsync(Ct)).Data!.ContainsKey(rig.Id), "the session no longer appears in real foreground drains");
        await RestoreAsync(rig);
    }

    private static async Task OlderPageAsync(Rig rig)
    {
        string first = await SendAsync(rig, "[[write first.txt=first-turn\\n]]");
        for (int turn = 1; turn <= 55; turn++) await SendAsync(rig, "S9 text-only turn " + turn);
        var history = await HistoryAsync(rig);
        Check(history.Count > 100, "the real session has more than 100 history rows after 55 later text-only turns");
        int from = _wire.Count;
        var result = await RevertAsync(rig, first, inspect: decision => {
            Check(decision.Knowledge == SessionRevertFileKnowledge.PossibleFiles, "the older-page decision remains known files");
            Check(Exactly(decision.Files, "first.txt"), "the older-page decision still lists first.txt exactly");
        });
        int pages = _wire.Rows.Count(row => row.Index > from && row.Method == "GET" && row.Path.EndsWith("/message", StringComparison.Ordinal));
        Observe("Withdrawal metadata page requests", pages);
        Check(pages > 1, "the product withdrawal reads more than one real message page");
        Check(rig.Decisions.Count == 1 && result.Status == SessionRevertStatus.Done, "older-than-first-page withdrawal asks once and returns Done");
        Check((await StateAsync(rig)).Revert?.MessageId == first, "the real stage is at the first turn's user message");
        FileCheck("first.txt", null);
        await RestoreAsync(rig);
        FileCheck("first.txt", "first-turn\n");
    }

    private static async Task QueuedAsync(Rig rig)
    {
        int delays = DelayCount();
        string target = await SendAsync(rig, "S10 [[delay 25]]", wait: false);
        await RunningProofAsync(rig, delays);
        string queued = await SendAsync(rig, "S10 queued second prompt", wait: false, delivery: "queue");
        using var client = Client();
        var inbox = await client.GetInboxAsync(rig.Id, Ct);
        Observe("Real inbox user IDs", inbox.Where(item => item.Type == "user").Select(item => item.Id).ToArray());
        Check(inbox.Any(item => item.Type == "user" && item.Id == queued), "the second prompt is actually waiting in the real inbox");
        int from = _wire.Count;
        var result = await RevertAsync(rig, target, stopFirst: true);
        Check(result.Status == SessionRevertStatus.NotDone && result.Cause == SessionRevertCause.Queued && result.Queued == 1,
            "withdrawal is refused with cause Queued and the real queued-prompt count one");
        Check(rig.Decisions.Count == 0, "queued-prompt refusal asks no file question");
        Check(!_wire.Rows.Any(row => row.Index > from && row.Path.EndsWith("/revert/stage", StringComparison.Ordinal)), "queued-prompt refusal sends no stage request");
        Check(!_wire.Rows.Any(row => row.Index > from && row.Path.EndsWith("/interrupt", StringComparison.Ordinal)), "queued-prompt refusal does not stop the running turn");
        Check((await StateAsync(rig)).Revert is null, "queued-prompt refusal leaves no stage");
        using (var lease = await Gate.EnterAsync(_source.Identity, rig.Id, Ct))
        {
            var operation = Guid.NewGuid();
            bool started = false;
            try
            {
                bool stopped = await client.InterruptGuardedAsync(rig.Id, send => _source.TryExecute(Ct, () => {
                    if (!lease.CanControlSession()) throw new HarnessException("The product gate refused cleanup interrupt.");
                    lease.BeginSessionControl(operation, SessionControlKind.Interrupt, SessionControlJson.Hash(new { rig.Id }));
                    started = true; send();
                }), Ct);
                lease.CompleteSessionControl(operation, NotificationInteractionStatus.Succeeded);
                Check(stopped, "cleanup interrupt stops the real running delay");
            }
            catch { if (started) lease.CompleteSessionControl(operation, NotificationInteractionStatus.OutcomeUnknown); throw; }
        }
        Check(await client.WaitForIdleAsync(rig.Id, Ct) == SessionWaitOutcome.Idle, "queued scenario is idle before its session is deleted");
    }

    private sealed class Rig(string id)
    {
        internal string Id { get; } = id;
        internal SessionControlOrigin Origin => new(_source, 1, Id, 1);
        internal OpenCodeSessionControlCoordinator Coordinator { get; } = new(Gate);
        internal List<SessionRevertFileDecision> Decisions { get; } = new();
        internal string? StageId { get; set; }
    }
    private class HarnessException(string message) : Exception(message);
    private sealed class StopRunException(string message) : HarnessException(message);
}

internal sealed record WireRow(int Index, string Scenario, string Method, string Path, int Status,
    string? Request, string? Answer, bool? PageAccepted);

internal sealed class WireCapture : DelegatingHandler
{
    private readonly Uri _baseUri;
    private readonly string _evidence, _secret, _basic;
    private readonly List<WireRow> _rows = new();
    private readonly object _sync = new();
    private int _number;
    internal string Scenario { get; set; } = "setup";
    internal int Count => Volatile.Read(ref _number);
    internal int SuccessfulResponses => Rows.Count(row => row.Status is >= 200 and < 300);
    internal IReadOnlyList<WireRow> Rows { get { lock (_sync) return _rows.OrderBy(row => row.Index).ToArray(); } }
    internal IReadOnlyList<WireRow> MessagePages => Rows.Where(row => row.PageAccepted is not null).ToArray();
    internal HashSet<string> Types { get; } = new(StringComparer.Ordinal);
    internal object? AssistantShape { get; private set; }

    internal WireCapture(Uri baseUri, string evidence, string secret) : base(new HttpClientHandler {
        AllowAutoRedirect = false, UseProxy = false, UseDefaultCredentials = false, UseCookies = false,
    })
    {
        _baseUri = baseUri; _evidence = evidence; _secret = secret;
        _basic = Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:" + secret));
    }

    private string Redact(string text) => text.Replace(_secret, "[redacted]", StringComparison.Ordinal)
        .Replace(_basic, "[redacted]", StringComparison.Ordinal);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri!;
        if (uri.Scheme != _baseUri.Scheme || uri.Host != "127.0.0.1" || uri.Port != _baseUri.Port
            || !uri.AbsolutePath.StartsWith("/api/", StringComparison.Ordinal))
            throw new InvalidOperationException("Harness transport refused a target other than its self-started server.");
        int number = Interlocked.Increment(ref _number);
        string scenario = Scenario;
        string? body = request.Content is null ? null : Redact(await request.Content.ReadAsStringAsync(ct));
        HttpResponseMessage response;
        try { response = await base.SendAsync(request, ct); }
        catch (Exception error)
        {
            Record(new(number, scenario, request.Method.Method, uri.AbsolutePath, 0, body, "transport:" + error.GetType().Name, null));
            throw;
        }
        string answer = Redact(await response.Content.ReadAsStringAsync(ct));
        bool? accepted = null;
        if (request.Method == HttpMethod.Get && uri.AbsolutePath.EndsWith("/message", StringComparison.Ordinal))
        {
            accepted = false;
            try
            {
                using var document = JsonDocument.Parse(answer);
                var root = document.RootElement;
                foreach (var row in root.GetProperty("data").EnumerateArray())
                {
                    string type = row.GetProperty("type").GetString()!;
                    Types.Add(type);
                    if (type == "assistant" && (AssistantShape is null
                        || row.TryGetProperty("snapshot", out var sample) && sample.TryGetProperty("files", out var paths) && paths.GetArrayLength() > 0))
                        AssistantShape = new { time = Shape(row, "time"), snapshot = Shape(row, "snapshot") };
                }
                // This is the same source-linked parser GetRevertFilePageAsync calls on this exact response.
                SessionControlJson.RevertFilePage(root);
                accepted = true;
                answer = JsonSerializer.Serialize(new { data = root.GetProperty("data").EnumerateArray().Select(row => new {
                    id = row.GetProperty("id").GetString(), type = row.GetProperty("type").GetString(),
                    time = row.TryGetProperty("time", out var time) ? time.Clone() : (JsonElement?)null,
                    snapshot = row.TryGetProperty("snapshot", out var snapshot) ? snapshot.Clone() : (JsonElement?)null,
                }).ToArray(), cursor = root.GetProperty("cursor").Clone() });
            }
            catch (Exception error) when (error is JsonException or OpenCodeProtocolException or InvalidOperationException or KeyNotFoundException)
            {
                // Keep the real unaccepted answer as finding evidence; do not change the response consumed by the client.
            }
        }
        Record(new(number, scenario, request.Method.Method, uri.AbsolutePath, (int)response.StatusCode, body, answer, accepted));
        return response;
    }

    private static object Shape(JsonElement row, string key)
        => !row.TryGetProperty(key, out var value) ? new Dictionary<string, string> { ["(absent)"] = "Absent" }
            : value.ValueKind != JsonValueKind.Object ? new Dictionary<string, string> { ["(value)"] = value.ValueKind.ToString() }
            : value.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.ValueKind.ToString());

    private void Record(WireRow row)
    {
        lock (_sync)
        {
            _rows.Add(row);
            // The scenario request list contains only method and path, never headers, query strings, or credentials.
            File.AppendAllText(Path.Combine(_evidence, "requests-" + row.Scenario + ".txt"), row.Method + " " + row.Path + "\n", Encoding.UTF8);
            File.AppendAllText(Path.Combine(_evidence, "answers.jsonl"), JsonSerializer.Serialize(row) + "\n", Encoding.UTF8);
        }
    }
    internal void Flush() => File.WriteAllText(Path.Combine(_evidence, "requests.json"), JsonSerializer.Serialize(
        Rows.Select(row => new { row.Index, row.Scenario, row.Method, row.Path }), new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
}
