using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using FluentCode.Services.OpenCode;

namespace FluentCode.Services.Background;

/// <summary>One tiny UI probe in flight; only fixed event labels and numeric diagnostics leave this core.</summary>
internal sealed class UiThreadFreezeWatchdog : IDisposable
{
    internal const int CheckIntervalMs = 1000;
    internal const int FreezeThresholdMs = 2000;
    internal const int SuspendJumpThresholdMs = 10_000;
    private readonly object _sync = new();
    private readonly Func<long> _clock;
    private readonly Func<Action, bool> _post;
    private readonly Func<bool> _isWindowVisible;
    private readonly Func<int> _queueDepth;
    private readonly Action<OpenCodeRuntimeLog.Event, int, int> _log;
    private readonly Timer? _timer;
    private bool _disposed, _paused = true, _inFlight, _logged;
    private long _started, _lastCheck, _probe;
    private int _nextEscalationMs = 5000;

    internal UiThreadFreezeWatchdog(Func<Action, bool> post, Func<bool> isWindowVisible,
        Func<int> queueDepth, Action<OpenCodeRuntimeLog.Event, int, int> log,
        Func<long>? clock = null, bool useTimer = true)
    {
        _post = post;
        _isWindowVisible = isWindowVisible;
        _queueDepth = queueDepth;
        _log = log;
        _clock = clock ?? GetDefaultClockMilliseconds;
        if (useTimer) _timer = new(_ => Check(), null, Timeout.Infinite, Timeout.Infinite);
    }

    // Called by the UI visibility lifecycle. A hidden window has no timer ticks at all.
    internal void SetPaused(bool paused)
    {
        lock (_sync)
        {
            if (_disposed || _paused == paused) return;
            _paused = paused;
            if (paused) ResetProbe();
            _timer?.Change(paused ? Timeout.Infinite : CheckIntervalMs,
                paused ? Timeout.Infinite : CheckIntervalMs);
        }
    }

    internal void Check()
    {
        lock (_sync)
        {
            if (_disposed || _paused || !_isWindowVisible()) return;
            var now = _clock();
            var timerGap = now - _lastCheck;
            _lastCheck = now;
            if (_inFlight && timerGap >= SuspendJumpThresholdMs)
            {
                // The background timer stalled too; this was not an isolated UI stall.
                ResetProbe();
                return;
            }
            if (!_inFlight)
            {
                _inFlight = true;
                _started = now;
                var probe = ++_probe;
                if (!_post(() => MarkResponded(probe))) ResetProbe();
                return;
            }
            var duration = Duration(now);
            if (!_logged && duration >= FreezeThresholdMs || _logged && duration >= _nextEscalationMs)
            {
                _logged = true;
                _log(OpenCodeRuntimeLog.Event.UiFreeze, duration, Math.Max(0, _queueDepth()));
                _nextEscalationMs = duration < 5000 ? 5000 : duration < 15000 ? 15000
                    : duration < 30000 ? 30000 : int.MaxValue;
            }
        }
    }

    private void MarkResponded(long probe)
    {
        lock (_sync)
        {
            if (_disposed || _paused || !_inFlight || probe != _probe) return;
            var now = _clock();
            // A queued UI callback can win the race with the first background tick after waking.
            if (_logged && now - _lastCheck < SuspendJumpThresholdMs)
                _log(OpenCodeRuntimeLog.Event.UiRecovered, Duration(now), Math.Max(0, _queueDepth()));
            ResetProbe();
        }
    }

    private int Duration(long now) => (int)Math.Clamp(now - _started, 0, int.MaxValue);

    private static long GetDefaultClockMilliseconds()
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                // Unlike the elapsed Stopwatch clock, this excludes sleep and hibernation.
                if (QueryUnbiasedInterruptTime(out var unbiasedTime)) return (long)(unbiasedTime / 10_000);
            }
            catch (EntryPointNotFoundException) { }
            catch (DllNotFoundException) { }
        }
        return (long)Stopwatch.GetElapsedTime(0).TotalMilliseconds;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryUnbiasedInterruptTime(out ulong unbiasedTime);

    private void ResetProbe()
    {
        _inFlight = _logged = false;
        _nextEscalationMs = 5000;
        _probe++;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            ResetProbe();
            _timer?.Dispose();
        }
    }
}
