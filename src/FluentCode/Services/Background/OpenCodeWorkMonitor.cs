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
    internal static readonly TimeSpan WakeGracePeriod = TimeSpan.FromSeconds(120);

    private readonly object _sync = new();
    private readonly OpenCodeClient _client;
    private readonly ISystemSleepGuard _guard;
    private readonly TimeProvider _clock;
    private readonly OpenCodeRuntimeLog _log;
    private readonly ITimer _poll;
    private readonly ITimer _expiry;
    private readonly IWakeTimerScheduler _wakeTimer;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Channel<byte> _wake = Channel.CreateBounded<byte>(new BoundedChannelOptions(1)
    { SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite, AllowSynchronousContinuations = false });
    private readonly Task _worker;
    private Task? _shutdown;
    private bool _enabled, _connected, _pollFailing, _disposed;
    private long _revision;
    private long? _jobsUnsupportedAt, _ptysUnsupportedAt, _automationsUnsupportedAt;
    private long? _lastConfirmedWorkAt;
    private long? _wakeGraceAt, _shortConfirmedAt;
    private DateTimeOffset? _lastGraceDueAt;
    private bool _coreWorkActive;
    private bool _automationWakeEnabled = true;
    private TimeSpan _shortKeepAwake = TimeSpan.FromMinutes(3), _preWakeLead = TimeSpan.FromSeconds(45);
    private DateTimeOffset? _armedAt;
    private long _armGeneration;
    private AutomationWakeStatus _automationWakeStatus = new(AutomationWakeMode.Disabled);
    private SleepReleaseReason _expiryReason;

    internal OpenCodeWorkMonitor(OpenCodeClient client, ISystemSleepGuard guard, bool enabled, TimeProvider? clock = null,
        OpenCodeRuntimeLog? log = null, IWakeTimerScheduler? wakeTimer = null)
    {
        _client = client;
        _guard = guard;
        _enabled = enabled;
        _automationWakeStatus = new(enabled ? AutomationWakeMode.Idle : AutomationWakeMode.Disabled);
        _clock = clock ?? TimeProvider.System;
        _log = log ?? Shared;
        _wakeTimer = wakeTimer ?? new WindowsWakeTimerScheduler();
        _poll = _clock.CreateTimer(_ => Wake(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _expiry = _clock.CreateTimer(_ => Expire(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        if (enabled) StartPollingLocked();
        _worker = Task.Run(RunAsync);
    }

    internal AutomationWakeStatus AutomationWakeStatus { get { lock (_sync) return _automationWakeStatus; } }
    internal event EventHandler? StatusChanged;

    internal void UpdateAutomationWakePolicy(bool enabled, TimeSpan shortKeepAwake, TimeSpan preWakeLead)
    {
        lock (_sync)
        {
            if (_disposed) return;
            shortKeepAwake = TimeSpan.FromMinutes(Math.Clamp(shortKeepAwake.TotalMinutes, 0, 30));
            preWakeLead = TimeSpan.FromSeconds(Math.Clamp(preWakeLead.TotalSeconds, 15, 180));
            if (_automationWakeEnabled == enabled && _shortKeepAwake == shortKeepAwake && _preWakeLead == preWakeLead) return;
            _automationWakeEnabled = enabled;
            _shortKeepAwake = shortKeepAwake;
            _preWakeLead = preWakeLead;
            _revision++;
            CancelWakeTimerLocked();
            _shortConfirmedAt = _wakeGraceAt = null;
            _lastGraceDueAt = null;
            SetStatusLocked(new(enabled && _enabled ? AutomationWakeMode.Idle : AutomationWakeMode.Disabled));
            RefreshHoldLocked();
            if (_enabled) Wake();
        }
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
                CancelAutomationWakeLocked(AutomationWakeMode.Disabled);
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
                _jobsUnsupportedAt = _ptysUnsupportedAt = _automationsUnsupportedAt = null;
                _revision++; // An in-flight pre-reconnect 404 must not restore the old capability backoff.
            }
            else if (!_connected) return;
            _connected = connected;
            if (!connected) CancelAutomationWakeLocked(AutomationWakeMode.Unavailable);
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
        or "persistent-pty.added" or "persistent-pty.updated" or "persistent-pty.removed"
        or "automation.updated";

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
                bool jobsUnsupported, ptysUnsupported, automationsUnsupported;
                lock (_sync)
                {
                    if (_disposed || !_enabled) continue;
                    revision = _revision;
                    jobsUnsupported = IsUnsupported(_jobsUnsupportedAt);
                    ptysUnsupported = IsUnsupported(_ptysUnsupportedAt);
                    automationsUnsupported = IsUnsupported(_automationsUnsupportedAt);
                    previous = started = _clock.GetTimestamp();
                }
                await ReconcileAsync(revision, started, jobsUnsupported, ptysUnsupported, token).ConfigureAwait(false);
                await ReconcileAutomationsAsync(revision, automationsUnsupported, token).ConfigureAwait(false);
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
            if (running is { } confirmed) _coreWorkActive = confirmed;
            if (running == true)
            {
                _lastConfirmedWorkAt = started;
                _wakeGraceAt = null; // Confirmed active work takes over the wake grace.
                _expiryReason = SleepReleaseReason.PollFailed; // No newer result, e.g. a stalled refresh.
                _expiry.Change(HoldGracePeriod - elapsed, Timeout.InfiniteTimeSpan);
                _guard.SetRequired(true);
                _guard.ResetSystemIdleTimer();
                return;
            }

            _expiryReason = running == false ? SleepReleaseReason.Idle : SleepReleaseReason.PollFailed;
            if (_lastConfirmedWorkAt is { } last && _clock.GetElapsedTime(last) >= HoldGracePeriod)
                RefreshHoldLocked();
        }
    }

    private async Task ReconcileAutomationsAsync(long revision, bool unsupported, CancellationToken token)
    {
        lock (_sync)
        {
            if (_disposed || !_enabled || !_connected || revision != _revision) return;
            if (unsupported)
            {
                CancelWakeTimerLocked();
                SetStatusLocked(new(_wakeGraceAt is null ? AutomationWakeMode.Unavailable : AutomationWakeMode.WakeGrace));
                RefreshHoldLocked();
                return;
            }
        }
        using var deadline = new CancellationTokenSource(ReadTimeout, _clock);
        using var read = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
        System.Collections.Generic.IReadOnlyList<OpenCodeAutomationInfo>? items = null;
        bool notSupported = false;
        long started = _clock.GetTimestamp();
        try { items = await _client.ListAutomationsAsync(ct: read.Token).ConfigureAwait(false); }
        catch (OpenCodeApiException error) when (error.StatusCode is 404 or 403) { notSupported = true; }
        catch (Exception error) when (error is OpenCodeException or OperationCanceledException or HttpRequestException) { }
        lock (_sync)
        {
            if (_disposed || !_enabled || !_connected || revision != _revision) return;
            if (notSupported) _automationsUnsupportedAt = _clock.GetTimestamp();
            if (items is null || read.IsCancellationRequested || _clock.GetElapsedTime(started) >= ReadTimeout)
            {
                CancelWakeTimerLocked();
                SetStatusLocked(new(_wakeGraceAt is null ? AutomationWakeMode.Unavailable : AutomationWakeMode.WakeGrace));
                RefreshHoldLocked();
                return; // Optional capability never erases confirmed session/job/PTY evidence.
            }
            bool automationRunning = items.Any(item => item.Running);
            bool active = automationRunning || _coreWorkActive;
            if (automationRunning)
            {
                _lastConfirmedWorkAt = started;
                _wakeGraceAt = null;
                _expiryReason = SleepReleaseReason.PollFailed;
                _guard.ResetSystemIdleTimer();
            }
            var next = _automationWakeEnabled ? items.Where(item => item.Status == "active"
                && item.NextDueAt is not null && item.Trigger.Type is "at" or "every" or "cron")
                .Select(item => item.NextDueAt).Min() : null;
            if (next is null)
            {
                CancelWakeTimerLocked();
                _shortConfirmedAt = null;
                SetStatusLocked(new(active ? AutomationWakeMode.ActiveWork :
                    _wakeGraceAt is not null ? AutomationWakeMode.WakeGrace :
                    _automationWakeEnabled ? AutomationWakeMode.Idle : AutomationWakeMode.Disabled));
            }
            else if (next - _clock.GetUtcNow() <= _shortKeepAwake)
            {
                CancelWakeTimerLocked();
                _shortConfirmedAt = started;
                SetStatusLocked(new(_wakeGraceAt is not null ? AutomationWakeMode.WakeGrace
                    : active ? AutomationWakeMode.ActiveWork : AutomationWakeMode.ShortKeepAwake, next));
                _guard.ResetSystemIdleTimer();
            }
            else
            {
                _shortConfirmedAt = null;
                var wakeAt = next.Value - _preWakeLead;
                if (wakeAt <= _clock.GetUtcNow())
                {
                    CancelWakeTimerLocked();
                    if (_lastGraceDueAt != next)
                    {
                        _wakeGraceAt = _clock.GetTimestamp();
                        _lastGraceDueAt = next;
                    }
                    SetStatusLocked(new(_wakeGraceAt is null ? AutomationWakeMode.Idle : AutomationWakeMode.WakeGrace, next));
                }
                else if (_armedAt != wakeAt)
                {
                    CancelWakeTimerLocked();
                    long generation = ++_armGeneration;
                    var error = _wakeTimer.Arm(wakeAt, () => OnWakeTimerFired(generation));
                    if (error is null)
                    {
                        _armedAt = wakeAt;
                        _log.Write(Source.SleepGuard, Event.WakeTimerArmed);
                        SetStatusLocked(new(_wakeGraceAt is not null ? AutomationWakeMode.WakeGrace
                            : active ? AutomationWakeMode.ActiveWork : AutomationWakeMode.WakeTimerArmed, next, wakeAt));
                    }
                    else
                    {
                        _log.Write(Source.SleepGuard, Event.WakeTimerFailed, error: true, win32: error);
                        SetStatusLocked(new(AutomationWakeMode.WakeTimerFailed, next, null, error));
                    }
                }
                else SetStatusLocked(new(_wakeGraceAt is not null ? AutomationWakeMode.WakeGrace
                    : active ? AutomationWakeMode.ActiveWork : AutomationWakeMode.WakeTimerArmed, next, wakeAt));
            }
            RefreshHoldLocked();
        }
    }

    private void OnWakeTimerFired(long generation)
    {
        lock (_sync)
        {
            if (_disposed || !_enabled || !_automationWakeEnabled || !_connected || generation != _armGeneration) return;
            _armedAt = null;
            _wakeTimer.Cancel();
            ++_armGeneration;
            _wakeGraceAt = _clock.GetTimestamp();
            _lastGraceDueAt = _automationWakeStatus.NextDueAt;
            _log.Write(Source.SleepGuard, Event.WakeTimerFired);
            SetStatusLocked(new(AutomationWakeMode.WakeGrace, _automationWakeStatus.NextDueAt));
            RefreshHoldLocked();
            Wake();
        }
    }

    private void CancelWakeTimerLocked()
    {
        ++_armGeneration;
        _wakeTimer.Cancel();
        if (_armedAt is not null) _log.Write(Source.SleepGuard, Event.WakeTimerCancelled);
        _armedAt = null;
    }

    private void CancelAutomationWakeLocked(AutomationWakeMode mode)
    {
        CancelWakeTimerLocked();
        _shortConfirmedAt = _wakeGraceAt = null;
        _lastGraceDueAt = null;
        SetStatusLocked(new(mode));
    }

    private void SetStatusLocked(AutomationWakeStatus status)
    {
        if (_automationWakeStatus == status) return;
        _automationWakeStatus = status;
        // Subscribers read the latest snapshot, on their own dispatcher; never call App under the monitor lock.
        ThreadPool.QueueUserWorkItem(_ => StatusChanged?.Invoke(this, EventArgs.Empty));
    }

    private void RefreshHoldLocked()
    {
        TimeSpan remaining = TimeSpan.Zero;
        if (_lastConfirmedWorkAt is { } work)
            remaining = HoldGracePeriod - _clock.GetElapsedTime(work);
        if (_shortConfirmedAt is { } shortAt)
            remaining = Max(remaining, HoldGracePeriod - _clock.GetElapsedTime(shortAt));
        if (_wakeGraceAt is { } wake)
            remaining = Max(remaining, WakeGracePeriod - _clock.GetElapsedTime(wake));
        if (remaining > TimeSpan.Zero)
        {
            _guard.SetRequired(true);
            _expiry.Change(remaining, Timeout.InfiniteTimeSpan);
        }
        else
        {
            _wakeGraceAt = _shortConfirmedAt = null;
            ReleaseLocked(_expiryReason);
            if (_automationWakeStatus.Mode == AutomationWakeMode.WakeGrace)
                SetStatusLocked(new(_armedAt is null ? AutomationWakeMode.Idle : AutomationWakeMode.WakeTimerArmed,
                    _automationWakeStatus.NextDueAt, _armedAt));
        }
        static TimeSpan Max(TimeSpan left, TimeSpan right) => left > right ? left : right;
    }

    private void Expire()
    {
        lock (_sync)
            if (!_disposed) RefreshHoldLocked();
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
            CancelAutomationWakeLocked(AutomationWakeMode.Disabled);
            _wakeTimer.Dispose();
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
