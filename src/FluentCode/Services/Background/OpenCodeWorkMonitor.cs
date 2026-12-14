using System;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;
using static FluentCode.Services.OpenCode.OpenCodeRuntimeLog;

namespace FluentCode.Services.Background;

// One per App source generation. SSE only wakes the reader: events never grant or prolong a hold.
internal sealed class OpenCodeWorkMonitor : IOpenCodeGlobalEventSink, IDisposable, IAsyncDisposable
{
    internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);
    internal static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan HoldGracePeriod = TimeSpan.FromSeconds(60);
    internal static readonly TimeSpan EventCoalesce = TimeSpan.FromMilliseconds(250);
    internal static readonly TimeSpan UnsupportedRetryInterval = TimeSpan.FromMinutes(5);

    private readonly object _sync = new();
    private readonly OpenCodeClient _client;
    private readonly ISystemSleepGuard _guard;
    private readonly TimeProvider _clock;
    private readonly OpenCodeRuntimeLog _log;
    private readonly ITimer _poll;
    private readonly ITimer _expiry;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Channel<byte> _wake = Channel.CreateBounded<byte>(new BoundedChannelOptions(1)
    { SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite, AllowSynchronousContinuations = false });
    private readonly Task _worker;
    private Task? _shutdown;
    private bool _enabled, _connected, _pollFailing, _disposed;
    private long _revision;
    private long? _jobsUnsupportedAt, _ptysUnsupportedAt;
    private long? _lastConfirmedWorkAt;
    private SleepReleaseReason _expiryReason;

    internal OpenCodeWorkMonitor(OpenCodeClient client, ISystemSleepGuard guard, bool enabled, TimeProvider? clock = null,
        OpenCodeRuntimeLog? log = null)
    {
        _client = client;
        _guard = guard;
        _enabled = enabled;
        _clock = clock ?? TimeProvider.System;
        _log = log ?? Shared;
        _poll = _clock.CreateTimer(_ => Wake(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _expiry = _clock.CreateTimer(_ => Expire(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        if (enabled) StartPollingLocked();
        _worker = Task.Run(RunAsync);
    }

    internal void SetEnabled(bool enabled)
    {
        lock (_sync)
        {
            if (_disposed || _enabled == enabled) return;
            _enabled = enabled;
            _revision++; // Pending reads from before a toggle cannot re-arm the guard.
            if (enabled) StartPollingLocked();
            else
            {
                _poll.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                ReleaseLocked(SleepReleaseReason.Disabled);
            }
        }
    }

    public void SetConnected(bool connected)
    {
        lock (_sync)
        {
            if (_disposed) return;
            if (connected)
            {
                _jobsUnsupportedAt = _ptysUnsupportedAt = null;
                _revision++; // An in-flight pre-reconnect 404 must not restore the old capability backoff.
            }
            else if (!_connected) return;
            _connected = connected;
            if (connected && _enabled) Wake();
        }
    }

    public void Observe(string type)
    {
        if (!ChangesWork(type)) return;
        lock (_sync)
            if (!_disposed && _enabled) Wake();
    }

    internal static bool ChangesWork(string type) => type is
        "session.execution.started" or "session.execution.succeeded" or "session.execution.failed"
        or "session.execution.interrupted" or "session.idle" or "session.status" or "experimental.job.updated"
        or "persistent-pty.added" or "persistent-pty.updated" or "persistent-pty.removed";

    private void StartPollingLocked()
    {
        _poll.Change(PollInterval, PollInterval);
        Wake();
    }

    private void Wake() => _wake.Writer.TryWrite(0);

    private async Task RunAsync()
    {
        var token = _lifetime.Token;
        long? previous = null;
        try
        {
            while (await _wake.Reader.WaitToReadAsync(token).ConfigureAwait(false))
            {
                if (previous is { } last)
                {
                    var delay = EventCoalesce - _clock.GetElapsedTime(last);
                    if (delay > TimeSpan.Zero) await Task.Delay(delay, _clock, token).ConfigureAwait(false);
                }
                while (_wake.Reader.TryRead(out _)) { }
                long revision, started;
                bool jobsUnsupported, ptysUnsupported;
                lock (_sync)
                {
                    if (_disposed || !_enabled) continue;
                    revision = _revision;
                    jobsUnsupported = IsUnsupported(_jobsUnsupportedAt);
                    ptysUnsupported = IsUnsupported(_ptysUnsupportedAt);
                    previous = started = _clock.GetTimestamp();
                }
                await ReconcileAsync(revision, started, jobsUnsupported, ptysUnsupported, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            lock (_sync)
                if (!_disposed) ReleaseLocked(SleepReleaseReason.PollFailed);
        }
    }

    private bool IsUnsupported(long? at) => at is { } timestamp && _clock.GetElapsedTime(timestamp) < UnsupportedRetryInterval;

    private async Task ReconcileAsync(long revision, long started, bool jobsUnsupported, bool ptysUnsupported, CancellationToken token)
    {
        using var deadline = new CancellationTokenSource(ReadTimeout, _clock);
        using var read = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
        bool? running = null;
        long? jobsUnsupportedAt = null, ptysUnsupportedAt = null;
        try
        {
            var active = (await _client.GetActiveSessionsAsync(read.Token).ConfigureAwait(false)).Data!;
            if (active.Values.Any(state => state.Type != "running"))
                throw new OpenCodeProtocolException("Active 响应含未知状态（GET api/session/active）。");
            if (active.Count != 0) running = true;
            else
            {
                var jobs = jobsUnsupported ? false : await _client.HasRunningJobsAsync(read.Token).ConfigureAwait(false);
                if (jobs is null) jobsUnsupportedAt = _clock.GetTimestamp();
                if (jobs == true) running = true;
                else
                {
                    var ptys = ptysUnsupported ? false : await _client.HasRunningToolPtysAsync(read.Token).ConfigureAwait(false);
                    if (ptys is null) ptysUnsupportedAt = _clock.GetTimestamp();
                    running = ptys == true;
                }
            }
        }
        catch (Exception error) when (error is OpenCodeException or OperationCanceledException or HttpRequestException)
        { /* Indeterminate; allow recent evidence to expire on its original schedule. */ }

        lock (_sync)
        {
            if (_disposed) return;
            if (revision != _revision) return;
            var elapsed = _clock.GetElapsedTime(started);
            if (read.IsCancellationRequested || elapsed >= ReadTimeout) running = null;
            if (jobsUnsupportedAt is not null) _jobsUnsupportedAt = jobsUnsupportedAt;
            if (ptysUnsupportedAt is not null) _ptysUnsupportedAt = ptysUnsupportedAt;
            if (running is null && !_pollFailing) _log.Write(Source.SleepGuard, Event.PollFailed);
            _pollFailing = running is null;
            if (running == true)
            {
                _lastConfirmedWorkAt = started;
                _expiryReason = SleepReleaseReason.PollFailed; // No newer result, e.g. a stalled refresh.
                _expiry.Change(HoldGracePeriod - elapsed, Timeout.InfiniteTimeSpan);
                _guard.SetRequired(true);
                _guard.ResetSystemIdleTimer();
                return;
            }

            _expiryReason = running == false ? SleepReleaseReason.Idle : SleepReleaseReason.PollFailed;
            if (_lastConfirmedWorkAt is { } last && _clock.GetElapsedTime(last) >= HoldGracePeriod)
                ReleaseLocked(_expiryReason);
        }
    }

    private void Expire()
    {
        lock (_sync)
            if (!_disposed && _lastConfirmedWorkAt is { } started && _clock.GetElapsedTime(started) >= HoldGracePeriod)
                ReleaseLocked(_expiryReason);
    }

    private void ReleaseLocked(SleepReleaseReason reason)
    {
        _lastConfirmedWorkAt = null;
        _expiry.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _guard.SetRequired(false, reason);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseLocked(SleepReleaseReason.Disposed); // Release before waiting for network or timer callbacks.
            _guard.Dispose();
            _poll.Dispose();
            _expiry.Dispose();
            _shutdown = DrainAsync(_lifetime.CancelAsync());
        }
    }

    private async Task DrainAsync(Task cancellation)
    {
        try { await Task.WhenAll(cancellation, _worker).ConfigureAwait(false); }
        finally { _lifetime.Dispose(); }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return new ValueTask(_shutdown!);
    }
}
