using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using static FluentCode.Services.OpenCode.OpenCodeRuntimeLog;

namespace FluentCode.Services.OpenCode.ComputerUse;

internal interface IDisplayPowerRequest : IDisposable
{
    int? SetDisplayRequired();
    int? ClearDisplayRequired();
}

/// <summary>A CUA-only display hold; inactivity releases it after one bounded cooldown.</summary>
internal sealed class OpenCodeCuaDisplayGuard : IDisposable
{
    internal static readonly TimeSpan DefaultCooldown = TimeSpan.FromSeconds(60);
    private readonly object _sync = new();
    private readonly Func<(IDisplayPowerRequest? Request, int? Error)> _createRequest;
    private readonly Func<int?> _resetDisplayIdleTimer;
    private readonly Func<TimeSpan, Action, IDisposable> _scheduleCooldown;
    private readonly TimeSpan _cooldown;
    private readonly OpenCodeRuntimeLog _log;
    private IDisplayPowerRequest? _held;
    private IDisposable? _pendingCooldown;
    private long _generation;
    private int? _createError, _setError, _clearError, _resetError;
    private bool _active, _disposed;

    internal OpenCodeCuaDisplayGuard() : this(WindowsDisplayPowerRequest.Create, WindowsDisplayPowerRequest.ResetDisplayIdleTimer,
        (delay, callback) => new Timer(_ => callback(), null, delay, Timeout.InfiniteTimeSpan), DefaultCooldown, Shared) { }

    internal OpenCodeCuaDisplayGuard(Func<(IDisplayPowerRequest? Request, int? Error)> createRequest,
        Func<int?> resetDisplayIdleTimer, Func<TimeSpan, Action, IDisposable> scheduleCooldown,
        TimeSpan cooldown, OpenCodeRuntimeLog log)
    {
        _createRequest = createRequest;
        _resetDisplayIdleTimer = resetDisplayIdleTimer;
        _scheduleCooldown = scheduleCooldown;
        _cooldown = cooldown;
        _log = log;
    }

    internal void Update(bool enabled, bool active, bool immediateRelease = false)
    {
        lock (_sync)
        {
            if (_disposed) return;
            _active = enabled && active;
            if (!enabled)
            {
                CancelCooldown();
                Release(SleepReleaseReason.Disabled);
            }
            else if (active)
            {
                CancelCooldown();
                if (_held is null) Acquire();
            }
            else if (_held is null)
            {
                CancelCooldown();
            }
            else if (immediateRelease)
            {
                CancelCooldown();
                Release(SleepReleaseReason.Idle);
            }
            else if (_pendingCooldown is null)
            {
                var generation = ++_generation;
                _pendingCooldown = _scheduleCooldown(_cooldown, () => CooldownElapsed(generation));
            }
        }
    }

    private void Acquire()
    {
        var (request, error) = _createRequest();
        ReportFailureChange(Event.PowerCreateRequestFailed, error, ref _createError);
        if (request is null) return;
        try
        {
            var setError = request.SetDisplayRequired();
            ReportFailureChange(Event.PowerSetRequestFailed, setError, ref _setError);
            if (setError is null)
            {
                _held = request;
                _log.Write(Source.Cua, Event.HoldAcquired);
            }
        }
        finally
        {
            if (_held is null) request.Dispose();
        }
    }

    private void CooldownElapsed(long generation)
    {
        lock (_sync)
        {
            if (_disposed || generation != _generation || _active) return;
            CancelCooldown();
            Release(SleepReleaseReason.Idle);
        }
    }

    private void CancelCooldown()
    {
        _generation++;
        var timer = _pendingCooldown;
        _pendingCooldown = null;
        timer?.Dispose();
    }

    private void Release(SleepReleaseReason reason)
    {
        if (_held is not { } request) return;
        _held = null;
        try
        {
            ReportFailureChange(Event.PowerClearRequestFailed, request.ClearDisplayRequired(), ref _clearError);
        }
        finally
        {
            try { request.Dispose(); }
            finally
            {
                // Closing exposes the old idle age. Start a fresh display-only interval on an idle release.
                if (reason == SleepReleaseReason.Idle)
                    ReportFailureChange(Event.ResetIdleFailed, _resetDisplayIdleTimer(), ref _resetError);
            }
        }
        _log.Write(Source.Cua, Event.HoldReleased, reason: reason);
    }

    private void ReportFailureChange(Event kind, int? error, ref int? previous)
    {
        if (error is { } code && error != previous)
            _log.Write(Source.Cua, kind, error: true, win32: code);
        previous = error;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _active = false;
            CancelCooldown();
            Release(SleepReleaseReason.Disposed);
        }
    }
}

internal sealed class WindowsDisplayPowerRequest(SafeFileHandle handle) : IDisplayPowerRequest
{
    private const uint ContextVersion = 0, SimpleString = 1, EsDisplayRequired = 0x00000002u;
    private const string Reason = "FluentCode：Windows 桌面操控（CUA）正在运行";
    private enum PowerRequestType { DisplayRequired = 0 }

    [StructLayout(LayoutKind.Sequential)]
    private struct ReasonContext
    {
        internal uint Version;
        internal uint Flags;
        internal IntPtr SimpleReasonString;
        // Size the union for the larger Detailed member, even for a simple reason string.
        internal ushort DetailedReasonId;
        internal uint ReasonStringCount;
        internal IntPtr ReasonStrings;
    }

    internal static (IDisplayPowerRequest? Request, int? Error) Create()
    {
        var reason = Marshal.StringToHGlobalUni(Reason);
        try
        {
            var context = new ReasonContext { Version = ContextVersion, Flags = SimpleString, SimpleReasonString = reason };
            var request = PowerCreateRequest(ref context);
            if (!request.IsInvalid) return (new WindowsDisplayPowerRequest(request), null);
            var error = Marshal.GetLastWin32Error();
            request.Dispose();
            return (null, error);
        }
        finally { Marshal.FreeHGlobal(reason); }
    }

    public int? SetDisplayRequired() => PowerSetRequest(handle, PowerRequestType.DisplayRequired) ? null : Marshal.GetLastWin32Error();
    public int? ClearDisplayRequired() => PowerClearRequest(handle, PowerRequestType.DisplayRequired) ? null : Marshal.GetLastWin32Error();
    public void Dispose() => handle.Dispose();

    // One shot only: do not leave an ES_CONTINUOUS thread hold behind.
    internal static int? ResetDisplayIdleTimer() => SetThreadExecutionState(EsDisplayRequired) != 0 ? null : Marshal.GetLastWin32Error();

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle PowerCreateRequest(ref ReasonContext context);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PowerSetRequest(SafeFileHandle request, PowerRequestType type);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PowerClearRequest(SafeFileHandle request, PowerRequestType type);
}
