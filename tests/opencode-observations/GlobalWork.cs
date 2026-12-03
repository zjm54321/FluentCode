using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using FluentCode.Services.Background;
using FluentCode.Services.Notifications;

static partial class Checks
{
    private sealed class SleepObservation : ISystemSleepGuard
    {
        private int _updates;
        private volatile bool _required;
        internal int Updates => Volatile.Read(ref _updates);
        internal bool Required => _required;
        public void SetRequired(bool required) { _required = required; Interlocked.Increment(ref _updates); }
        public void Dispose() => SetRequired(false);
    }

    private sealed class TestPowerRequest(List<string> calls, bool canSet) : ISystemPowerRequest
    {
        public bool SetSystemRequired() { calls.Add("set"); return canSet; }
        public void ClearSystemRequired() => calls.Add("clear");
        public void Dispose() => calls.Add("close");
    }

    private static Task SystemSleepGuard()
    {
        var calls = new List<string>();
        using var guard = new WindowsSystemSleepGuard(() =>
        {
            calls.Add("create");
            return new TestPowerRequest(calls, calls.Count != 1);
        });
        guard.SetRequired(false);
        guard.SetRequired(true); // Failed Set: close without Clear.
        guard.SetRequired(true);
        guard.SetRequired(true); // Multiple observations do not add a refcount.
        guard.SetRequired(false);
        guard.SetRequired(false);
        guard.SetRequired(true);
        guard.Dispose();
        guard.Dispose();
        guard.SetRequired(true);
        Check(calls.SequenceEqual(new[] { "create", "set", "close", "create", "set", "clear", "close", "create", "set", "clear", "close" }),
            "the native owner pairs each successful Set with one Clear and Close, including on disposal");
        using var unarmed = WindowsSystemPowerRequest.Create();
        Check(unarmed is not null, "Windows accepts the real Unicode REASON_CONTEXT and returns an owned handle");
        return Task.CompletedTask;
    }

    private static HttpResponseMessage ActiveWork(bool running, string type = "running") => Json(new
    {
        data = running ? new Dictionary<string, object> { ["ses_unopened_child"] = new { type } } : new()
    });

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
                return Task.FromResult(ActiveWork(oldServer));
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
            source.SetConnected(true);
            await Eventually(() => guard.Required, "older server still holds for an unopened foreground drain");
            Check(activeReads == 1 && jobReads == 1, "only the jobs route returning 404 falls back to active sessions");
            source.SetConnected(false);
            Check(!guard.Required, "disconnect releases immediately");
            clock.Advance(OpenCodeWorkMonitor.EventCoalesce);
            source.SetConnected(true);
            await Eventually(() => guard.Required, "reconnected old source reconciles");
            Check(activeReads == 2 && jobReads == 1, "same-generation reconnection does not retry a missing jobs route");
        }
        Check(!guard.Required && clock.Empty, "retired source released its guard and timers before source replacement");

        oldServer = false;
        var replacementGuard = new SleepObservation();
        await using var replacement = new OpenCodeWorkMonitor(client, replacementGuard, enabled: true, clock);
        replacement.SetConnected(true);
        await Eventually(() => replacementGuard.Required, "new source probes jobs and holds on background work alone");
        Check(activeReads == 3 && jobReads == 2, "replacement probes its own capability");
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
        var sse = await streams.Reader.ReadAsync();
        Check(!guard.Required && activeReads == 0, "HTTP alone cannot grant a request before SSE handshake");
        await sse.SendAsync(ObservationSse.Wire("server.connected", new { stream = "stream_test" }));
        await Eventually(() => guard.Required, "global baseline finds an unopened child with no tracked tabs");

        Volatile.Write(ref foreground, 0);
        Volatile.Write(ref background, 1);
        var update = ObservationSse.Wire("experimental.job.updated", new { info = new { id = "job_test", sessionID = "ses_other",
            kind = "shell", status = "running", shellID = "shell_test", command = "synthetic", time = new { started = 123 } } });
        await sse.SendAsync(ObservationSse.Wire("session.idle", new { sessionID = "ses_unopened_child" })
            + string.Concat(Enumerable.Repeat(update, 45)));
        await Eventually(() => clock.At(OpenCodeWorkMonitor.EventCoalesce), "event burst scheduled for a coalesced read");
        Check(activeReads == 1, "a burst does not issue unbounded concurrent reads");
        var prior = guard.Updates;
        clock.Advance(OpenCodeWorkMonitor.EventCoalesce);
        await Eventually(() => guard.Updates > prior, "job event contains no top-level session ID but still refreshes");
        Check(activeReads == 2 && guard.Required && subscriptions == 1, "background shell keeps the hold after parent idle; SSE is shared");

        Volatile.Write(ref background, 0); // Deliberately miss the final push.
        await sse.SendAsync(ObservationSse.Wire("permission.asked", new { sessionID = "ses_other" })
            + ObservationSse.Wire("session.text.delta", new { sessionID = "ses_other" }));
        Check(activeReads == 2 && guard.Required, "waiting/renderer events cannot establish or refresh active work");
        clock.Advance(OpenCodeWorkMonitor.PollInterval - OpenCodeWorkMonitor.EventCoalesce);
        await Eventually(() => !guard.Required, "periodic reconciliation clears without a terminal event");
        Check(activeReads == 3 && jobReads == 3, "periodic reconciliation fetches both global routes");

        Volatile.Write(ref foreground, 1);
        clock.Advance(OpenCodeWorkMonitor.EventCoalesce);
        await sse.SendAsync(ObservationSse.Wire("session.status", new { sessionID = "ses_other", status = new { type = "busy" } }));
        await Eventually(() => guard.Required, "session status triggers immediate global reconciliation");
        sse.End();
        await Eventually(() => !guard.Required && sse.IsDisposed, "SSE EOF clears immediately even if HTTP still reports activity");
        Check(activeReads == 4 && subscriptions == 1, "a disconnected SSE does not authorize new power requests");
    }

    private static async Task GlobalWorkFences()
    {
        var clock = new ObservationClock();
        var guard = new SleepObservation();
        var stalls = Channel.CreateUnbounded<TaskCompletionSource<HttpResponseMessage>>();
        var shutdownRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int snapshot = 0, activeReads = 0;
        using var http = new HttpClient(new Handler((request, cancellation) =>
        {
            var mode = Volatile.Read(ref snapshot);
            if (request.RequestUri!.AbsolutePath == "/api/session/active")
            {
                Interlocked.Increment(ref activeReads);
                return Task.FromResult(ActiveWork(true, mode == 4 ? "unknown" : "running"));
            }
            if (mode == 3)
            {
                var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
                stalls.Writer.TryWrite(response);
                // Deliberately ignore the read deadline until the test finishes this response.
                return response.Task;
            }
            if (mode == 6) return WaitForShutdownAsync(cancellation);
            if (mode == 7) throw new HttpRequestException("synthetic transport failure");
            return Task.FromResult(mode switch
            {
                1 => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                2 => Json(new { data = new[] { new { status = "running" }, new { status = "unrecognized" } } }),
                5 => new HttpResponseMessage(HttpStatusCode.Forbidden),
                _ => Json(new { data = new[] { new { status = "cancelled" }, new { status = "error" } } }),
            });
        }));
        async Task<HttpResponseMessage> WaitForShutdownAsync(CancellationToken cancellation)
        {
            shutdownRead.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
            throw new InvalidOperationException("Read must be cancelled.");
        }

        using var client = Client(http);
        await using var work = new OpenCodeWorkMonitor(client, guard, enabled: false, clock);
        work.SetConnected(true);
        work.Observe("session.execution.started");
        Check(activeReads == 0 && clock.Empty && !guard.Required, "disabled does not poll or acquire");
        work.SetEnabled(true);
        await Eventually(() => guard.Required, "enabling while connected reconciles without restarting");
        async Task Notify(int mode, bool wanted)
        {
            var observed = guard.Updates;
            Volatile.Write(ref snapshot, mode);
            clock.Advance(OpenCodeWorkMonitor.EventCoalesce);
            work.Observe("session.execution.started");
            await Eventually(() => guard.Updates > observed, "reconciled mode " + mode);
            Check(guard.Required == wanted, "snapshot mode " + mode + " grants only complete, known work");
        }
        foreach (int failure in new[] { 1, 2, 4, 5, 7 })
        {
            await Notify(failure, false);
            await Notify(0, true);
        }

        work.SetEnabled(false);
        Check(!guard.Required && clock.Empty, "disabling clears immediately and stops periodic work");
        clock.Advance(OpenCodeWorkMonitor.EventCoalesce);
        work.SetEnabled(true);
        await Eventually(() => guard.Required, "fresh snapshot reacquires after enabling");
        Volatile.Write(ref snapshot, 3);
        clock.Advance(OpenCodeWorkMonitor.PollInterval);
        var stalled = await stalls.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        try
        {
            clock.Advance(OpenCodeWorkMonitor.ReadTimeout - TimeSpan.FromTicks(1));
            Check(guard.Required, "recent observation remains usable during a bounded refresh");
            clock.Advance(TimeSpan.FromTicks(1));
            Check(!guard.Required, "independent staleness timer releases even while a response hangs");
            var observed = guard.Updates;
            stalled.SetResult(Json(new { data = new[] { new { status = "running" } } }));
            await Eventually(() => guard.Updates > observed, "stale response drained");
            Check(!guard.Required, "timed-out response cannot reacquire");
        }
        finally { stalled.TrySetResult(Json(new { data = Array.Empty<object>() })); }

        await Notify(0, true);
        Volatile.Write(ref snapshot, 3);
        clock.Advance(OpenCodeWorkMonitor.EventCoalesce);
        work.Observe("session.execution.interrupted");
        stalled = await stalls.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        try
        {
            work.SetConnected(false);
            Check(!guard.Required, "obsolete snapshot cannot prolong a hold during disconnect");
            work.SetConnected(true);
            Volatile.Write(ref snapshot, 1);
            clock.Advance(OpenCodeWorkMonitor.EventCoalesce);
            var observed = guard.Updates;
            stalled.SetResult(Json(new { data = new[] { new { status = "running" } } }));
            await Eventually(() => guard.Updates > observed, "replacement SSE epoch reconciled");
            Check(guard.Updates == observed + 1 && !guard.Required, "late prior-epoch success is discarded before the new read");
        }
        finally { stalled.TrySetResult(Json(new { data = Array.Empty<object>() })); }

        await Notify(0, true);
        Volatile.Write(ref snapshot, 6);
        clock.Advance(OpenCodeWorkMonitor.EventCoalesce);
        work.Observe("session.execution.succeeded");
        await shutdownRead.Task.WaitAsync(TimeSpan.FromSeconds(3));
        work.Dispose();
        Check(!guard.Required, "shutdown releases synchronously while awaiting a read");
        await work.DisposeAsync();
        Check(clock.Empty, "shutdown drains work and disposes timers");
    }
}
