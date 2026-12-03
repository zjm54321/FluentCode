using System;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;

namespace FluentCode.Services.Background;

// One per App source generation. SSE only wakes the reader: events never grant or prolong a hold.
internal sealed class OpenCodeWorkMonitor : IOpenCodeGlobalEventSink, IDisposable, IAsyncDisposable
{
    internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);
    internal static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan EvidenceLifetime = PollInterval + ReadTimeout;
    internal static readonly TimeSpan EventCoalesce = TimeSpan.FromMilliseconds(250);

    private readonly object _sync = new();
    private readonly OpenCodeClient _client;
    private readonly ISystemSleepGuard _guard;
    private readonly TimeProvider _clock;
    private readonly ITimer _poll;
    private readonly ITimer _expiry;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Channel<byte> _wake = Channel.CreateBounded<byte>(new BoundedChannelOptions(1)
    { SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite, AllowSynchronousContinuations = false });
    private readonly Task _worker;
    private Task? _shutdown;
    private bool _enabled, _connected, _jobsUnsupported, _disposed;
    private long _revision;
    private long? _evidenceStartedAt;

    internal OpenCodeWorkMonitor(OpenCodeClient client, ISystemSleepGuard guard, bool enabled, TimeProvider? clock = null)
    {
        _client = client;
        _guard = guard;
        _enabled = enabled;
        _clock = clock ?? TimeProvider.System;
        _poll = _clock.CreateTimer(_ => Wake(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _expiry = _clock.CreateTimer(_ => Expire(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _worker = Task.Run(RunAsync);
    }

    internal void SetEnabled(bool enabled)
    {
        lock (_sync)
        {
            if (_disposed || _enabled == enabled) return;
            _enabled = enabled;
            ResetLocked();
        }
    }

    public void SetConnected(bool connected)
    {
        lock (_sync)
        {
            if (_disposed || _connected == connected) return;
            _connected = connected;
            ResetLocked();
        }
    }

    public void Observe(string type)
    {
        if (!ChangesWork(type)) return;
        lock (_sync)
            if (!_disposed && _connected && _enabled) Wake();
    }

    internal static bool ChangesWork(string type) => type is
        "session.execution.started" or "session.execution.succeeded" or "session.execution.failed"
        or "session.execution.interrupted" or "session.idle" or "session.status" or "experimental.job.updated";

    private void ResetLocked()
    {
        _revision++; // A pending read from before disable/disconnect cannot re-arm after reconnect.
        ReleaseLocked();
        var cadence = _enabled && _connected ? PollInterval : Timeout.InfiniteTimeSpan;
        _poll.Change(cadence, cadence);
        if (_enabled && _connected) Wake();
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
                bool jobsUnsupported;
                lock (_sync)
                {
                    if (_disposed || !_enabled || !_connected) continue;
                    revision = _revision;
                    jobsUnsupported = _jobsUnsupported;
                    previous = started = _clock.GetTimestamp();
                }
                await ReconcileAsync(revision, started, jobsUnsupported, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            lock (_sync)
                if (!_disposed) ReleaseLocked();
        }
    }

    private async Task ReconcileAsync(long revision, long started, bool jobsUnsupported, CancellationToken token)
    {
        using var deadline = new CancellationTokenSource(ReadTimeout, _clock);
        using var read = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
        bool running = false, unsupported = false;
        try
        {
            var active = (await _client.GetActiveSessionsAsync(read.Token).ConfigureAwait(false)).Data!;
            if (active.Values.Any(state => state.Type != "running"))
                throw new OpenCodeProtocolException("Active 响应含未知状态（GET api/session/active）。");
            if (!jobsUnsupported)
            {
                var jobs = await _client.HasRunningJobsAsync(read.Token).ConfigureAwait(false);
                unsupported = jobs is null; // Capability belongs to the source, not to an SSE reconnect or toggle.
                running = jobs == true;
            }
            running |= active.Count != 0;
        }
        catch (Exception error) when (error is OpenCodeException or OperationCanceledException)
        { running = false; }

        lock (_sync)
        {
            if (_disposed) return;
            _jobsUnsupported |= unsupported;
            if (revision != _revision) return;
            var elapsed = _clock.GetElapsedTime(started);
            if (!running || read.IsCancellationRequested || elapsed >= ReadTimeout)
            {
                ReleaseLocked();
                return;
            }
            _evidenceStartedAt = started;
            _expiry.Change(EvidenceLifetime - elapsed, Timeout.InfiniteTimeSpan);
            _guard.SetRequired(true);
        }
    }

    private void Expire()
    {
        lock (_sync)
            if (!_disposed && _evidenceStartedAt is { } started && _clock.GetElapsedTime(started) >= EvidenceLifetime)
                ReleaseLocked();
    }

    private void ReleaseLocked()
    {
        _evidenceStartedAt = null;
        _expiry.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _guard.SetRequired(false);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _guard.Dispose(); // Release synchronously, before waiting for network or timer callbacks.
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
