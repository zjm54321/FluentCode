using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using FluentCode.Services.Background;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;
using static FluentCode.Services.OpenCode.OpenCodeRuntimeLog;

static partial class Checks
{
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
            using var http = new HttpClient(new Handler(async (request, token) =>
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
        bool oldServer = true;
        using var http = new HttpClient(new Handler((request, _) =>
        {
            string path = request.RequestUri!.PathAndQuery;
            if (path == "/api/session/active")
            {
                Interlocked.Increment(ref activeReads);
                return Task.FromResult(ActiveWork(false));
            }
            if (path != "/api/experimental/job?status=running") throw new Exception("unexpected global work route: " + path);
            Interlocked.Increment(ref jobReads);
            return Task.FromResult(oldServer
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : Json(new { data = new[] { "shell", "subagent", "image", "video", "codemode" }
                    .Select(kind => new { kind, id = "job_" + kind, sessionID = "ses_other", status = "running", time = new { started = 123 } }) }));
        }));
        using var client = Client(http);
        var guard = new SleepObservation();
        await using (var source = new OpenCodeWorkMonitor(client, guard, enabled: true, clock))
        {
            await Eventually(() => jobReads == 1, "idle sessions trigger the jobs probe");
            await Eventually(() => !clock.At(OpenCodeWorkMonitor.ReadTimeout), "404 poll settles");
            Check(!guard.Required, "older server's idle sessions and unsupported jobs confirm idle");
            source.SetConnected(true);
            clock.Advance(OpenCodeWorkMonitor.EventCoalesce);
            await Eventually(() => activeReads == 2, "SSE connection triggers reconciliation");
            clock.Advance(OpenCodeWorkMonitor.PollInterval);
            await Eventually(() => activeReads == 3, "periodic read with cached capability");
            Check(jobReads == 1, "the same source does not retry a missing jobs route");
        }
        Check(!guard.Required && clock.Empty, "retired source released its guard and timers before source replacement");

        oldServer = false;
        var replacementGuard = new SleepObservation();
        await using var replacement = new OpenCodeWorkMonitor(client, replacementGuard, enabled: true, clock);
        await Eventually(() => replacementGuard.Resets == 1, "new source probes jobs and holds on background work alone");
        Check(activeReads == 4 && jobReads == 2 && replacementGuard.Required, "replacement probes its own capability");
        foreach (string kind in new[] { "shell", "subagent", "image", "video", "codemode", "future-kind" })
        {
            using var kindHttp = new HttpClient(new Handler((_, _) =>
                Task.FromResult(Json(new { data = new[] { new { kind, status = "running" } } }))));
            using var kindClient = Client(kindHttp);
            Check(await kindClient.HasRunningJobsAsync(default) == true, "running status counts independently of kind: " + kind);
        }
    }

    private static async Task GlobalWorkSse()
    {
        var clock = new ObservationClock();
        var streams = Channel.CreateUnbounded<ObservationSse>();
        int subscriptions = 0, activeReads = 0, jobReads = 0;
        int foreground = 1, background = 0;
        using var http = new HttpClient(new Handler((request, _) =>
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
        using var http = new HttpClient(new Handler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/session/active")
                return Task.FromResult(ActiveWork(Volatile.Read(ref running) == 1));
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
        foreach (string failure in new[] { "jobs-http", "jobs-protocol", "active-protocol", "active-transport", "jobs-timeout" })
        {
            var clock = new ObservationClock();
            var guard = new SleepObservation();
            var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var late = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            int running = 1, activeReads = 0;
            using var http = new HttpClient(new Handler((request, _) =>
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
                if (failure == "jobs-timeout" && Volatile.Read(ref activeReads) > 2)
                    return Task.FromResult(Json(new { data = Array.Empty<object>() }));
                failed.TrySetResult();
                return failure switch
                {
                    "jobs-http" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)),
                    "jobs-protocol" => Task.FromResult(Json(new { data = new[] { new { status = "running" }, new { status = "unknown" } } })),
                    // Ignore the read deadline until the expiry test has observed release.
                    "jobs-timeout" => late.Task.WaitAsync(TimeSpan.FromSeconds(10)),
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
                if (failure == "jobs-timeout")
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
            if (failure == "jobs-timeout")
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
        using var http = new HttpClient(new Handler(async (request, token) =>
        {
            var snapshot = Volatile.Read(ref mode);
            if (request.RequestUri!.AbsolutePath == "/api/session/active")
            {
                Interlocked.Increment(ref activeReads);
                return ActiveWork(snapshot == 0);
            }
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
