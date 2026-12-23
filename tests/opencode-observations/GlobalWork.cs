using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using FluentCode.Services.Background;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;
using static FluentCode.Services.OpenCode.OpenCodeRuntimeLog;

static partial class Checks
{
    // Older-server fixtures remain isolated from the new optional capability probe.
    private sealed class LegacyWorkHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => request.RequestUri!.AbsolutePath == "/api/experimental/automation"
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)) : send(request, token);
    }

    private sealed class SleepObservation : ISystemSleepGuard
    {
        private int _resets;
        private volatile bool _required;
        internal int Resets => Volatile.Read(ref _resets);
        internal bool Required => _required;
        internal SleepReleaseReason? ReleaseReason { get; private set; }
        public void SetRequired(bool required, SleepReleaseReason reason = SleepReleaseReason.Idle)
        {
            if (!required && _required) ReleaseReason = reason;
            _required = required;
        }
        public void ResetSystemIdleTimer() => Interlocked.Increment(ref _resets);
        public void Dispose() => SetRequired(false, SleepReleaseReason.Disposed);
    }

    private static Task SystemSleepGuardRelease()
    {
        foreach (var reason in new[] { SleepReleaseReason.Idle, SleepReleaseReason.Disabled, SleepReleaseReason.Disposed, SleepReleaseReason.PollFailed })
        foreach (int? clearError in new int?[] { null, 87 })
        {
            var calls = new List<string>();
            using var guard = new WindowsSystemSleepGuard(() =>
            {
                calls.Add("create");
                return (new TestPowerRequest(calls, null, clearError), null);
            }, () => { calls.Add("reset"); return null; }, new OpenCodeRuntimeLog());
            guard.SetRequired(true);
            if (reason == SleepReleaseReason.Disposed) guard.Dispose();
            else guard.SetRequired(false, reason);
            var expected = new List<string> { "create", "set", "clear", "close" };
            if (reason == SleepReleaseReason.Idle) expected.Add("reset");
            Check(calls.SequenceEqual(expected), "system idle resets strictly after Clear + Dispose, only for Idle: " + reason);
            guard.SetRequired(false, reason);
            guard.Dispose();
            Check(calls.SequenceEqual(expected), "already released/disposed guard never resets idle again");
        }
        return Task.CompletedTask;
    }

    private sealed class TestPowerRequest(List<string> calls, int? setError, int? clearError) : ISystemPowerRequest
    {
        public int? SetSystemRequired() { calls.Add("set"); return setError; }
        public int? ClearSystemRequired() { calls.Add("clear"); return clearError; }
        public void Dispose() => calls.Add("close");
    }

    private static async Task SystemSleepGuard()
    {
        var calls = new List<string>();
        var folder = Directory.CreateTempSubdirectory("fluentcode-sleep-");
        var path = Path.Combine(folder.FullName, "runtime.log");
        var log = new OpenCodeRuntimeLog();
        log.Configure(() => path);
        int creates = 0;
        int? resetError = null;
        using var guard = new WindowsSystemSleepGuard(() =>
        {
            calls.Add("create");
            return ++creates switch
            {
                1 or 2 => (null, 5),
                3 or 4 => (new TestPowerRequest(calls, 6, null), null),
                5 => (new TestPowerRequest(calls, null, 87), null),
                _ => (new TestPowerRequest(calls, null, null), null),
            };
        }, () => resetError, log);
        try
        {
            guard.SetRequired(false);
            for (int attempt = 0; attempt < 6; attempt++) guard.SetRequired(true);
            guard.ResetSystemIdleTimer();
            resetError = 50;
            guard.ResetSystemIdleTimer();
            guard.ResetSystemIdleTimer();
            guard.SetRequired(false, SleepReleaseReason.PollFailed);
            guard.SetRequired(false);
            guard.SetRequired(true);
            guard.Dispose();
            guard.Dispose();
            guard.SetRequired(true);
            Check(calls.SequenceEqual(new[] { "create", "create", "create", "set", "close", "create", "set", "close",
                "create", "set", "clear", "close", "create", "set", "clear", "close" }),
                "failed Set closes without Clear; each successful Set has one Clear and Close even on failed Clear");
            await log.FlushAsync(TimeSpan.FromSeconds(5));
            var entries = File.ReadAllLines(path).Select(line => line[(line.IndexOf(' ') + 1)..]);
            Check(entries.SequenceEqual(new[]
            {
                "level=ERROR source=SleepGuard message=PowerCreateRequestFailed win32=5",
                "level=ERROR source=SleepGuard message=PowerSetRequestFailed win32=6",
                "level=INFO source=SleepGuard message=HoldAcquired",
                "level=ERROR source=SleepGuard message=ResetIdleFailed win32=50",
                "level=ERROR source=SleepGuard message=PowerClearRequestFailed win32=87",
                "level=INFO source=SleepGuard message=HoldReleased reason=poll-failed",
                "level=INFO source=SleepGuard message=HoldAcquired",
                "level=INFO source=SleepGuard message=HoldReleased reason=disposed",
            }), "native log contains only transitions and changing failures with fixed labels and numeric codes");

            var (request, error) = WindowsSystemPowerRequest.Create();
            using var unarmed = request;
            Check(unarmed is not null && error is null, "Windows accepts the real Unicode REASON_CONTEXT without arming a request");
            Check(WindowsSystemPowerRequest.ResetSystemIdleTimer() is null, "Windows accepts the one-shot system-only idle reset");
        }
        finally
        {
            await log.FlushAsync(TimeSpan.FromSeconds(5));
            folder.Delete(recursive: true);
        }
    }

    private static HttpResponseMessage ActiveWork(bool running, string type = "running") => Json(new
    {
        data = running ? new Dictionary<string, object> { ["ses_unopened_child"] = new { type } } : new()
    });

    private static async Task GlobalWorkActivePriority()
    {
        foreach (bool jobsWouldTimeOut in new[] { false, true })
        {
            var clock = new ObservationClock();
            var guard = new SleepObservation();
            int jobReads = 0;
            using var http = new HttpClient(new LegacyWorkHandler(async (request, token) =>
            {
                if (request.RequestUri!.AbsolutePath == "/api/session/active") return ActiveWork(true);
                Interlocked.Increment(ref jobReads);
                if (jobsWouldTimeOut) await Task.Delay(Timeout.InfiniteTimeSpan, token);
                throw new HttpRequestException("synthetic jobs failure");
            }));
            using var client = Client(http);
            await using var work = new OpenCodeWorkMonitor(client, guard, enabled: true, clock);
            await Eventually(() => guard.Resets == 1, "active HTTP session acquires before an SSE handshake");
            Check(guard.Required && jobReads == 0, "active session holds without consulting failing or hanging jobs");
            clock.Advance(OpenCodeWorkMonitor.PollInterval);
            await Eventually(() => guard.Resets == 2, "polling refreshes active work without SSE");
            Check(jobReads == 0, "active refresh also skips the jobs route");
        }
    }

    private static async Task GlobalWorkJobs()
    {
        var clock = new ObservationClock();
        int jobReads = 0, activeReads = 0;
        using var http = new HttpClient(new LegacyWorkHandler((request, _) =>
        {
            string path = request.RequestUri!.PathAndQuery;
            if (path == "/api/session/active")
            {
                Interlocked.Increment(ref activeReads);
                return Task.FromResult(ActiveWork(false));
            }
            if (path != "/api/experimental/job?status=running") throw new Exception("unexpected global work route: " + path);
            Interlocked.Increment(ref jobReads);
            return Task.FromResult(Json(new { data = new[] { "shell", "subagent", "image", "video", "codemode" }
                .Select(kind => new { kind, id = "job_" + kind, sessionID = "ses_other", status = "running", time = new { started = 123 } }) }));
        }));
        using var client = Client(http);
        var guard = new SleepObservation();
        await using var work = new OpenCodeWorkMonitor(client, guard, enabled: true, clock);
        await Eventually(() => guard.Resets == 1, "idle sessions trigger jobs and hold on background work alone");
        Check(activeReads == 1 && jobReads == 1 && guard.Required, "running jobs skip the PTY endpoint");
        foreach (string kind in new[] { "shell", "subagent", "image", "video", "codemode", "future-kind" })
        {
            using var kindHttp = new HttpClient(new LegacyWorkHandler((_, _) =>
                Task.FromResult(Json(new { data = new[] { new { kind, status = "running" } } }))));
            using var kindClient = Client(kindHttp);
            Check(await kindClient.HasRunningJobsAsync(default) == true, "running status counts independently of kind: " + kind);
        }
    }

    private static async Task GlobalWorkUnsupportedRetry()
    {
        Check(OpenCodeWorkMonitor.UnsupportedRetryInterval == TimeSpan.FromMinutes(5), "unsupported retry is exactly five minutes");
        foreach (string endpoint in new[] { "/api/experimental/job", "/api/experimental/persistent-pty" })
        foreach (bool reconnect in new[] { false, true })
        {
            var clock = new ObservationClock();
            var guard = new SleepObservation();
            int unsupportedReads = 0, supportedReads = 0, activeReads = 0, available = 0;
            using var http = new HttpClient(new LegacyWorkHandler((request, _) =>
            {
                string path = request.RequestUri!.AbsolutePath;
                if (path == "/api/session/active")
                {
                    Interlocked.Increment(ref activeReads);
                    return Task.FromResult(ActiveWork(false));
                }
                if (path != endpoint)
                {
                    Interlocked.Increment(ref supportedReads);
                    return Task.FromResult(Json(new { data = Array.Empty<object>() }));
                }
                Interlocked.Increment(ref unsupportedReads);
                return Task.FromResult(Volatile.Read(ref available) == 0
                    ? new HttpResponseMessage(HttpStatusCode.NotFound)
                    : Json(new { data = new[] { new { status = "running", tool = new { retainOnExit = true } } } }));
            }));
            using var client = Client(http);
            await using var work = new OpenCodeWorkMonitor(client, guard, enabled: true, clock);
            await Eventually(() => unsupportedReads == 1 && !clock.At(OpenCodeWorkMonitor.ReadTimeout), "initial 404 settles: " + endpoint);
            Check(!guard.Required && guard.Resets == 0, "404 alone confirms no work");
            clock.Advance(OpenCodeWorkMonitor.PollInterval);
            await Eventually(() => activeReads == 2 && !clock.At(OpenCodeWorkMonitor.ReadTimeout), "backoff poll settles");
            Check(unsupportedReads == 1 && supportedReads == 2, "404 backoff is independent; supported endpoint still polled");
            if (!reconnect)
            {
                clock.Advance(OpenCodeWorkMonitor.UnsupportedRetryInterval - OpenCodeWorkMonitor.PollInterval - OpenCodeWorkMonitor.EventCoalesce);
                await Eventually(() => activeReads == 3 && !clock.At(OpenCodeWorkMonitor.ReadTimeout), "poll just before five minutes settles");
                Check(unsupportedReads == 1, "missing endpoint is not re-probed before five minutes");
            }
            Volatile.Write(ref available, 1);
            clock.Advance(OpenCodeWorkMonitor.EventCoalesce);
            if (reconnect) { work.SetConnected(false); work.SetConnected(true); }
            else work.Observe("persistent-pty.updated");
            await Eventually(() => guard.Resets == 1, "upgrade picked up without replacing source: " + endpoint);
            Check(unsupportedReads == 2 && guard.Required, reconnect ? "reconnect clears 404 backoff" : "five-minute expiry re-probes endpoint");
        }

        // Both endpoints can be unsupported together, and one handshake must reset both.
        {
            var clock = new ObservationClock();
            var guard = new SleepObservation();
            int jobs = 0, ptys = 0, available = 0;
            using var http = new HttpClient(new LegacyWorkHandler((request, _) =>
            {
                string path = request.RequestUri!.AbsolutePath;
                if (path == "/api/session/active") return Task.FromResult(ActiveWork(false));
                if (path == "/api/experimental/job")
                {
                    Interlocked.Increment(ref jobs);
                    return Task.FromResult(Volatile.Read(ref available) == 0 ? new HttpResponseMessage(HttpStatusCode.NotFound)
                        : Json(new { data = Array.Empty<object>() }));
                }
                Interlocked.Increment(ref ptys);
                return Task.FromResult(Volatile.Read(ref available) == 0 ? new HttpResponseMessage(HttpStatusCode.NotFound)
                    : Json(new { data = new[] { new { status = "running", tool = new { retainOnExit = true } } } }));
            }));
            using var client = Client(http);
            await using var work = new OpenCodeWorkMonitor(client, guard, enabled: true, clock);
            await Eventually(() => ptys == 1 && !clock.At(OpenCodeWorkMonitor.ReadTimeout), "both unsupported");
            Volatile.Write(ref available, 1);
            clock.Advance(OpenCodeWorkMonitor.EventCoalesce);
            work.SetConnected(true);
            await Eventually(() => guard.Resets == 1, "handshake clears both backoffs");
            Check(jobs == 2 && ptys == 2 && guard.Required, "both endpoints re-probed immediately, PTY supplies work");
        }
    }

    private static async Task GlobalWorkToolPtys()
    {
        foreach (var (payload, expected) in new (string, bool)[]
        {
            ("""{"data":[]}""", false),
            ("""{"data":[{"status":"running","tool":{"retainOnExit":true}}]}""", true),
            ("""{"data":[{"status":"running","killed":false,"tool":{"retainOnExit":true}}]}""", true),
            ("""{"data":[{"status":"running","killed":null,"tool":{"retainOnExit":true}}]}""", true),
            ("""{"data":[{"status":"running","tool":null}]}""", false),
            ("""{"data":[{"status":"running"}]}""", false),
            ("""{"data":[{"status":"exited","tool":{"retainOnExit":true}}]}""", false),
            ("""{"data":[{"status":"running","killed":true,"tool":{"retainOnExit":true}}]}""", false),
            ("""{"data":[{"status":"running","tool":{}}]}""", false),
            ("""{"data":[{"status":"running","tool":{"retainOnExit":false}}]}""", false),
            ("""{"data":[{"status":"running","tool":{"retainOnExit":"true"}}]}""", false),
            ("""{"data":[{"status":"running","tool":{"retainOnExit":null}}]}""", false),
        })
        {
            var clock = new ObservationClock();
            var guard = new SleepObservation();
            int ptyReads = 0;
            using var http = new HttpClient(new LegacyWorkHandler((request, _) =>
            {
                string path = request.RequestUri!.AbsolutePath;
                if (path == "/api/session/active") return Task.FromResult(ActiveWork(false));
                if (path == "/api/experimental/job") return Task.FromResult(Json(new { data = Array.Empty<object>() }));
                Check(request.Method == HttpMethod.Get && request.RequestUri.PathAndQuery == "/api/experimental/persistent-pty"
                    && !request.Headers.Contains("x-opencode-directory") && !request.Headers.Contains("directory"),
                    "tool PTY probe is global GET without queries or directory headers");
                Interlocked.Increment(ref ptyReads);
                return Task.FromResult(Json(JsonSerializer.Deserialize<JsonElement>(payload)));
            }));
            using var client = Client(http);
            Check(await client.HasRunningToolPtysAsync(default) == expected, "tool PTY projection matches work markers: " + payload);
            await using var work = new OpenCodeWorkMonitor(client, guard, enabled: true, clock);
            await Eventually(() => ptyReads == 2 && !clock.At(OpenCodeWorkMonitor.ReadTimeout), "PTY-only poll settles");
            Check(guard.Required == expected && guard.Resets == (expected ? 1 : 0), "only running, unkilled retained tool PTY holds");
        }
    }

    private static async Task GlobalWorkToolPtyFailures()
    {
        foreach (string payload in new[]
        {
            "[]", "null", "{}", """{"data":null}""", """{"data":{}}""",
            """{"data":[null]}""", """{"data":[1]}""", """{"data":[{}]}""",
            """{"data":[{"status":null}]}""", """{"data":[{"status":1}]}""",
            """{"data":[{"status":"unknown"}]}""", """{"data":[{"status":"running","killed":"true"}]}""",
            """{"data":[{"status":"exited","killed":0}]}""", """{"data":[{"status":"running","tool":[]}]}""",
            """{"data":[{"status":"exited","tool":false}]}""",
            """{"data":[{"status":"running","tool":{"retainOnExit":true}},{"status":"unknown","command":"SECRET-COMMAND","sessionID":"ses_secret"}]}""",
        })
        {
            var clock = new ObservationClock();
            var guard = new SleepObservation();
            int active = 1, ptyReads = 0;
            using var http = new HttpClient(new LegacyWorkHandler((request, _) =>
            {
                if (request.RequestUri!.AbsolutePath == "/api/session/active")
                    return Task.FromResult(ActiveWork(Volatile.Read(ref active) == 1));
                if (request.RequestUri.AbsolutePath == "/api/experimental/job")
                    return Task.FromResult(Json(new { data = Array.Empty<object>() }));
                Interlocked.Increment(ref ptyReads);
                return Task.FromResult(Json(JsonSerializer.Deserialize<JsonElement>(payload)));
            }));
            using var client = Client(http);
            bool rejected = false;
            try { await client.HasRunningToolPtysAsync(default); }
            catch (OpenCodeProtocolException error)
            {
                rejected = true;
                Check(!error.Message.Contains("SECRET-COMMAND") && !error.Message.Contains("ses_secret"), "PTY protocol failure has a fixed safe message");
            }
            Check(rejected, "malformed PTY payload throws a protocol error: " + payload);
            await using var work = new OpenCodeWorkMonitor(client, guard, enabled: true, clock);
            await Eventually(() => guard.Resets == 1, "active hold before malformed PTY");
            Volatile.Write(ref active, 0);
            clock.Advance(OpenCodeWorkMonitor.PollInterval);
            await Eventually(() => ptyReads == 2 && !clock.At(OpenCodeWorkMonitor.ReadTimeout), "malformed PTY poll settles");
            Check(guard.Required && guard.Resets == 1, "invalid PTY is indeterminate and cannot drop or refresh recent hold");
            clock.Advance(OpenCodeWorkMonitor.HoldGracePeriod - OpenCodeWorkMonitor.PollInterval);
            Check(!guard.Required && guard.ReleaseReason == SleepReleaseReason.PollFailed, "invalid PTY expires as poll-failed, not idle");
        }
    }

    private static async Task GlobalWorkToolPtySse()
    {
        var clock = new ObservationClock();
        var guard = new SleepObservation();
        var stream = new ObservationSse(() => { });
        int ptyReads = 0, subscriptions = 0;
        using var http = new HttpClient(new LegacyWorkHandler((request, _) =>
        {
            switch (request.RequestUri!.PathAndQuery)
            {
                case "/api/event":
                    Interlocked.Increment(ref subscriptions);
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) });
                case "/api/session/active": return Task.FromResult(ActiveWork(false));
                case "/api/experimental/job?status=running": return Task.FromResult(Json(new { data = Array.Empty<object>() }));
                case "/api/experimental/persistent-pty":
                    Interlocked.Increment(ref ptyReads);
                    return Task.FromResult(Json(new { data = new[] { new { status = "running", tool = new { retainOnExit = true } } } }));
                default: throw new Exception("unexpected PTY wake route");
            }
        }));
        using var client = Client(http);
        await using var work = new OpenCodeWorkMonitor(client, guard, enabled: true, clock);
        await using var notifications = new OpenCodeNotificationMonitor(new PushSink(), new("ep-pty-work", client), timeProvider: clock)
        { GlobalEventSink = work };
        notifications.Start();
        await Eventually(() => guard.Resets == 1, "PTY baseline before SSE");
        await stream.SendAsync(ObservationSse.Wire("server.connected", new { stream = "stream_pty" }));
        clock.Advance(OpenCodeWorkMonitor.EventCoalesce);
        await Eventually(() => guard.Resets == 2, "PTY SSE handshake");
        int expected = 2;
        foreach (string type in new[] { "persistent-pty.added", "persistent-pty.updated", "persistent-pty.removed" })
        {
            Check(OpenCodeWorkMonitor.ChangesWork(type), "PTY event is a work wake hint: " + type);
            clock.Advance(OpenCodeWorkMonitor.EventCoalesce);
            await stream.SendAsync(ObservationSse.Wire(type, new { info = new { id = "pty_other", sessionID = "ses_other" } }));
            expected++;
            await Eventually(() => guard.Resets == expected, "PTY event reaches global reconciliation: " + type);
            Check(ptyReads == expected && subscriptions == 1 && guard.Required, "PTY hint uses shared SSE and fresh HTTP, not event payload");
        }
        Check(OpenCodeWorkMonitor.ChangesWork("automation.updated"), "automation updates wake the sleep guard");
    }

    private static async Task GlobalWorkPollFailureLog()
    {
        var folder = Directory.CreateTempSubdirectory("fluentcode-poll-");
        var path = Path.Combine(folder.FullName, "runtime.log");
        var log = new OpenCodeRuntimeLog();
        log.Configure(() => path);
        try
        {
            var clock = new ObservationClock();
            var guard = new SleepObservation();
            int mode = 0, activeReads = 0;
            using var http = new HttpClient(new LegacyWorkHandler((request, _) =>
            {
                int snapshot = Volatile.Read(ref mode);
                if (request.RequestUri!.AbsolutePath == "/api/session/active")
                {
                    Interlocked.Increment(ref activeReads);
                    return Task.FromResult(ActiveWork(snapshot == 0));
                }
                if (request.RequestUri.AbsolutePath == "/api/experimental/job")
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                return Task.FromResult(snapshot == 1 ? new HttpResponseMessage(HttpStatusCode.BadRequest)
                    : Json(new { data = Array.Empty<object>() }));
            }));
            using var client = Client(http);
            await using var work = new OpenCodeWorkMonitor(client, guard, enabled: true, clock, log);
            await Eventually(() => guard.Resets == 1, "active work before failing streak");
            foreach (var (nextMode, expectedLogs) in new[] { (1, 1), (1, 1), (2, 1), (1, 2) })
            {
                Volatile.Write(ref mode, nextMode);
                int expectedReads = activeReads + 1;
                clock.Advance(OpenCodeWorkMonitor.PollInterval);
                await Eventually(() => activeReads == expectedReads && !clock.At(OpenCodeWorkMonitor.ReadTimeout), "failure/recovery poll settles");
                await log.FlushAsync(TimeSpan.FromSeconds(5));
                var entries = File.ReadAllLines(path);
                Check(entries.Length == expectedLogs && entries.All(line => line.EndsWith("level=WARN source=SleepGuard message=PollFailed")),
                    "PollFailed logs once per streak and re-arms after a clean 404/idle poll");
                Check(guard.Required && guard.Resets == 1, "poll failures do not refresh or immediately release active hold");
            }
        }
        finally
        {
            await log.FlushAsync(TimeSpan.FromSeconds(5));
            folder.Delete(recursive: true);
        }
    }

    private static async Task GlobalWorkSse()
    {
        var clock = new ObservationClock();
        var streams = Channel.CreateUnbounded<ObservationSse>();
        int subscriptions = 0, activeReads = 0, jobReads = 0;
        int foreground = 1, background = 0;
        using var http = new HttpClient(new LegacyWorkHandler((request, _) =>
        {
            switch (request.RequestUri!.PathAndQuery)
            {
                case "/api/event":
                    Interlocked.Increment(ref subscriptions);
                    var stream = new ObservationSse(() => { });
                    streams.Writer.TryWrite(stream);
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) });
                case "/api/session/active":
                    Interlocked.Increment(ref activeReads);
                    return Task.FromResult(ActiveWork(Volatile.Read(ref foreground) == 1));
                case "/api/experimental/job?status=running":
                    Interlocked.Increment(ref jobReads);
                    return Task.FromResult(Json(new { data = new[] { new { status = Volatile.Read(ref background) == 1 ? "running" : "completed" } } }));
                case "/api/experimental/persistent-pty":
                    return Task.FromResult(Json(new { data = Array.Empty<object>() }));
                default: throw new Exception("work observation must never request an individual session or PTY");
            }
        }));
        using var client = Client(http);
        var guard = new SleepObservation();
        await using var work = new OpenCodeWorkMonitor(client, guard, enabled: true, clock);
        await using var notifications = new OpenCodeNotificationMonitor(new PushSink(), new("ep-global-work", client), timeProvider: clock)
        { GlobalEventSink = work };
        notifications.Start();
        var sse = await streams.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        await Eventually(() => guard.Resets == 1, "global baseline finds an unopened child with no tracked tabs before handshake");
        await sse.SendAsync(ObservationSse.Wire("server.connected", new { stream = "stream_test" }));
        clock.Advance(OpenCodeWorkMonitor.EventCoalesce);
        await Eventually(() => guard.Resets == 2, "SSE handshake accelerates polling");

        Volatile.Write(ref foreground, 0);
        Volatile.Write(ref background, 1);
        var update = ObservationSse.Wire("experimental.job.updated", new { info = new { id = "job_test", sessionID = "ses_other",
            kind = "shell", status = "running", shellID = "shell_test", command = "synthetic", time = new { started = 123 } } });
        await sse.SendAsync(ObservationSse.Wire("session.idle", new { sessionID = "ses_unopened_child" })
            + string.Concat(Enumerable.Repeat(update, 45)));
        await Eventually(() => clock.At(OpenCodeWorkMonitor.EventCoalesce), "event burst scheduled for a coalesced read");
        Check(activeReads == 2, "a burst does not issue unbounded concurrent reads");
        clock.Advance(OpenCodeWorkMonitor.EventCoalesce);
        await Eventually(() => guard.Resets == 3, "job event contains no top-level session ID but still refreshes");
        Check(activeReads == 3 && jobReads == 1 && guard.Required && subscriptions == 1,
            "background shell keeps the hold after parent idle; SSE is shared");

        Volatile.Write(ref background, 0); // Deliberately miss the final push.
        await sse.SendAsync(ObservationSse.Wire("permission.asked", new { sessionID = "ses_other" })
            + ObservationSse.Wire("session.text.delta", new { sessionID = "ses_other" }));
        Check(activeReads == 3 && guard.Required, "waiting/renderer events cannot establish or refresh active work");
        clock.Advance(OpenCodeWorkMonitor.PollInterval - 2 * OpenCodeWorkMonitor.EventCoalesce);
        await Eventually(() => jobReads == 2, "periodic reconciliation fetches both global routes without a terminal event");
        await Eventually(() => !clock.At(OpenCodeWorkMonitor.ReadTimeout), "idle poll settles");
        Check(activeReads == 4 && guard.Resets == 3 && guard.Required, "periodic idle uses cooldown without resetting the timer");

        Volatile.Write(ref foreground, 1);
        clock.Advance(OpenCodeWorkMonitor.EventCoalesce);
        await sse.SendAsync(ObservationSse.Wire("session.status", new { sessionID = "ses_other", status = new { type = "busy" } }));
        await Eventually(() => guard.Resets == 4, "session status triggers immediate global reconciliation");
        sse.End();
        await Eventually(() => !notifications.EventStreamConnected && sse.IsDisposed, "SSE disconnect processed");
        Check(guard.Required, "SSE EOF does not clear an HTTP-confirmed hold");
        clock.Advance(OpenCodeWorkMonitor.PollInterval - OpenCodeWorkMonitor.EventCoalesce);
        await Eventually(() => guard.Resets == 5, "periodic HTTP polling continues across SSE EOF");
        Check(activeReads == 6 && guard.Required && !notifications.EventStreamConnected, "disconnected HTTP refresh keeps the guard armed");
    }

    private static async Task GlobalWorkCooldown()
    {
        var clock = new ObservationClock();
        var guard = new SleepObservation();
        int running = 1, idleReads = 0;
        using var http = new HttpClient(new LegacyWorkHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/session/active")
                return Task.FromResult(ActiveWork(Volatile.Read(ref running) == 1));
            if (request.RequestUri.AbsolutePath == "/api/experimental/persistent-pty")
                return Task.FromResult(Json(new { data = Array.Empty<object>() }));
            Interlocked.Increment(ref idleReads);
            return Task.FromResult(Json(new { data = new[] { new { status = "cancelled" }, new { status = "error" } } }));
        }));
        using var client = Client(http);
        await using var work = new OpenCodeWorkMonitor(client, guard, enabled: true, clock);
        await Eventually(() => guard.Resets == 1, "first active sample");
        Volatile.Write(ref running, 0);
        clock.Advance(OpenCodeWorkMonitor.PollInterval);
        await Eventually(() => idleReads == 1, "confirmed idle inside the original window");
        await Eventually(() => !clock.At(OpenCodeWorkMonitor.ReadTimeout), "original idle poll settles");
        Check(guard.Required && guard.Resets == 1, "confirmed idle keeps the hold without resetting system idle");

        var second = OpenCodeWorkMonitor.HoldGracePeriod - TimeSpan.FromSeconds(1);
        Volatile.Write(ref running, 1);
        clock.Advance(second - OpenCodeWorkMonitor.PollInterval);
        await Eventually(() => guard.Resets == 2, "resumed work refreshes during cooldown");
        clock.Advance(OpenCodeWorkMonitor.HoldGracePeriod - second);
        Check(guard.Required, "original expiry cannot clear renewed hold");

        Volatile.Write(ref running, 0);
        clock.Advance(OpenCodeWorkMonitor.PollInterval - (OpenCodeWorkMonitor.HoldGracePeriod - second));
        await Eventually(() => idleReads == 2, "confirmed idle after work resumes");
        await Eventually(() => !clock.At(OpenCodeWorkMonitor.ReadTimeout), "last idle poll settles");
        clock.Advance(OpenCodeWorkMonitor.HoldGracePeriod - OpenCodeWorkMonitor.PollInterval - TimeSpan.FromTicks(1));
        Check(guard.Required, "still held one tick before cooldown expiry");
        clock.Advance(TimeSpan.FromTicks(1));
        Check(!guard.Required && guard.ReleaseReason == SleepReleaseReason.Idle && guard.Resets == 2,
            "cooldown ends exactly 60 seconds after most recent work, with no idle reset");
    }

    private static async Task GlobalWorkFailures()
    {
        foreach (string failure in new[] { "jobs-http", "jobs-400", "jobs-protocol", "active-protocol", "active-transport", "jobs-timeout",
            "pty-400", "pty-500", "pty-transport", "pty-timeout" })
        {
            var clock = new ObservationClock();
            var guard = new SleepObservation();
            var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var late = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            int running = 1, activeReads = 0;
            using var http = new HttpClient(new LegacyWorkHandler((request, _) =>
            {
                if (request.RequestUri!.AbsolutePath == "/api/session/active")
                {
                    Interlocked.Increment(ref activeReads);
                    if (Volatile.Read(ref running) == 1) return Task.FromResult(ActiveWork(true));
                    if (failure == "active-protocol")
                    {
                        failed.TrySetResult();
                        return Task.FromResult(ActiveWork(true, "unknown"));
                    }
                    if (failure == "active-transport")
                    {
                        failed.TrySetResult();
                        throw new HttpRequestException("synthetic transport failure");
                    }
                    return Task.FromResult(ActiveWork(false));
                }
                if (request.RequestUri.AbsolutePath == "/api/experimental/job" && failure.StartsWith("pty-"))
                    return Task.FromResult(Json(new { data = Array.Empty<object>() }));
                if (failure.EndsWith("timeout") && Volatile.Read(ref activeReads) > 2)
                    return Task.FromResult(Json(new { data = Array.Empty<object>() }));
                failed.TrySetResult();
                return failure switch
                {
                    "jobs-http" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)),
                    "jobs-400" or "pty-400" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)),
                    "pty-500" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)),
                    "pty-transport" => throw new HttpRequestException("synthetic PTY transport failure"),
                    "jobs-protocol" => Task.FromResult(Json(new { data = new[] { new { status = "running" }, new { status = "unknown" } } })),
                    // Ignore the read deadline until the expiry test has observed release.
                    "jobs-timeout" or "pty-timeout" => late.Task.WaitAsync(TimeSpan.FromSeconds(10)),
                    _ => throw new InvalidOperationException("unexpected jobs request"),
                };
            }));
            using var client = Client(http);
            await using var work = new OpenCodeWorkMonitor(client, guard, enabled: true, clock);
            await Eventually(() => guard.Resets == 1, "active sample before " + failure);
            Volatile.Write(ref running, 0);
            clock.Advance(OpenCodeWorkMonitor.PollInterval);
            await failed.Task.WaitAsync(TimeSpan.FromSeconds(3));
            try
            {
                var elapsed = OpenCodeWorkMonitor.PollInterval;
                if (failure.EndsWith("timeout"))
                {
                    clock.Advance(OpenCodeWorkMonitor.ReadTimeout);
                    elapsed += OpenCodeWorkMonitor.ReadTimeout;
                }
                else await Eventually(() => !clock.At(OpenCodeWorkMonitor.ReadTimeout), "settled " + failure);
                Check(guard.Required && guard.Resets == 1, "recent work holds without another reset on " + failure);
                clock.Advance(OpenCodeWorkMonitor.HoldGracePeriod - elapsed - TimeSpan.FromTicks(1));
                Check(guard.Required, "still held just before expiry after " + failure);
                clock.Advance(TimeSpan.FromTicks(1));
                Check(!guard.Required && guard.ReleaseReason == SleepReleaseReason.PollFailed && guard.Resets == 1,
                    "60-second limit releases after " + failure);
            }
            finally
            {
                late.TrySetResult(Json(new { data = new[] { new { status = "running" } } }));
            }
            if (failure.EndsWith("timeout"))
            {
                await Eventually(() => activeReads >= 3, "timed-out poll completes before the next read");
                await Eventually(() => !clock.At(OpenCodeWorkMonitor.ReadTimeout), "next idle read settles");
                Check(!guard.Required && guard.Resets == 1, "late job success cannot re-arm or reset");
            }
        }
    }

    private static async Task GlobalWorkFences()
    {
        var clock = new ObservationClock();
        var guard = new SleepObservation();
        var stalled = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockedRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var shutdownRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int mode = 0, activeReads = 0, idleReads = 0;
        using var http = new HttpClient(new LegacyWorkHandler(async (request, token) =>
        {
            var snapshot = Volatile.Read(ref mode);
            if (request.RequestUri!.AbsolutePath == "/api/session/active")
            {
                Interlocked.Increment(ref activeReads);
                return ActiveWork(snapshot == 0);
            }
            if (request.RequestUri.AbsolutePath == "/api/experimental/persistent-pty")
                return Json(new { data = Array.Empty<object>() });
            if (snapshot == 1)
            {
                blockedRead.SetResult();
                return await stalled.Task.WaitAsync(token);
            }
            if (snapshot == 3)
            {
                shutdownRead.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            Interlocked.Increment(ref idleReads);
            return Json(new { data = Array.Empty<object>() });
        }));
        using var client = Client(http);
        await using var work = new OpenCodeWorkMonitor(client, guard, enabled: false, clock);
        work.Observe("session.execution.started");
        Check(activeReads == 0 && clock.Empty && !guard.Required, "disabled does not poll or acquire");
        work.SetEnabled(true);
        await Eventually(() => guard.Resets == 1, "enabling without SSE immediately reconciles");
        Volatile.Write(ref mode, 1);
        clock.Advance(OpenCodeWorkMonitor.PollInterval);
        await blockedRead.Task.WaitAsync(TimeSpan.FromSeconds(3));
        work.SetEnabled(false);
        Check(!guard.Required && guard.ReleaseReason == SleepReleaseReason.Disabled,
            "disabling clears immediately during a read");
        Volatile.Write(ref mode, 2);
        clock.Advance(OpenCodeWorkMonitor.EventCoalesce);
        work.SetEnabled(true);
        stalled.SetResult(Json(new { data = new[] { new { status = "running" } } }));
        await Eventually(() => idleReads == 1, "fresh enabled read after late success");
        await Eventually(() => !clock.At(OpenCodeWorkMonitor.ReadTimeout), "new idle read settles");
        Check(!guard.Required && guard.Resets == 1, "success from before disable cannot re-arm after enabling");

        work.SetEnabled(false);
        Check(clock.Empty, "disabling stops periodic work");
        Volatile.Write(ref mode, 0);
        clock.Advance(OpenCodeWorkMonitor.EventCoalesce);
        work.SetEnabled(true);
        await Eventually(() => guard.Resets == 2, "fresh active snapshot reacquires");
        Volatile.Write(ref mode, 3);
        clock.Advance(OpenCodeWorkMonitor.EventCoalesce);
        work.Observe("session.execution.succeeded");
        await shutdownRead.Task.WaitAsync(TimeSpan.FromSeconds(3));
        work.Dispose();
        Check(!guard.Required && guard.ReleaseReason == SleepReleaseReason.Disposed,
            "shutdown releases synchronously while awaiting a read");
        await work.DisposeAsync();
        Check(clock.Empty, "shutdown drains work and disposes timers");
    }
}
