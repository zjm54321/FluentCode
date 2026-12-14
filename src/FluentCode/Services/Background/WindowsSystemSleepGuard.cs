using System;
using System.Runtime.InteropServices;
using FluentCode.Services.OpenCode;
using Microsoft.Win32.SafeHandles;
using static FluentCode.Services.OpenCode.OpenCodeRuntimeLog;

namespace FluentCode.Services.Background;

internal interface ISystemSleepGuard : IDisposable
{
    void SetRequired(bool required, SleepReleaseReason reason = SleepReleaseReason.Idle);
    void ResetSystemIdleTimer();
}

// A handle belongs to one continuous hold. All calls are serialized by the work monitor.
internal sealed class WindowsSystemSleepGuard(
    Func<(ISystemPowerRequest? Request, int? Error)> createRequest,
    Func<int?> resetSystemIdleTimer,
    OpenCodeRuntimeLog log) : ISystemSleepGuard
{
    private ISystemPowerRequest? _held;
    private int? _createError, _setError, _resetError;
    private bool _disposed;

    internal WindowsSystemSleepGuard() : this(WindowsSystemPowerRequest.Create, WindowsSystemPowerRequest.ResetSystemIdleTimer, Shared) { }

    public void SetRequired(bool required, SleepReleaseReason reason = SleepReleaseReason.Idle)
    {
        if (_disposed) return;
        if (!required) { Release(reason); return; }
        if (_held is not null) return;

        var (request, createError) = createRequest();
        ReportFailureChange(Event.PowerCreateRequestFailed, createError, ref _createError);
        if (request is null) return;
        try
        {
            var setError = request.SetSystemRequired();
            ReportFailureChange(Event.PowerSetRequestFailed, setError, ref _setError);
            if (setError is null)
            {
                _held = request;
                log.Write(Source.SleepGuard, Event.HoldAcquired);
            }
        }
        finally
        {
            if (_held is null) request.Dispose();
        }
    }

    public void ResetSystemIdleTimer()
    {
        if (!_disposed)
            ReportFailureChange(Event.ResetIdleFailed, resetSystemIdleTimer(), ref _resetError);
    }

    private void ReportFailureChange(Event kind, int? error, ref int? previous)
    {
        if (error is { } code && error != previous)
            log.Write(Source.SleepGuard, kind, error: true, win32: code);
        previous = error;
    }

    private void Release(SleepReleaseReason reason)
    {
        if (_held is not { } request) return;
        _held = null;
        try
        {
            if (request.ClearSystemRequired() is { } code)
                log.Write(Source.SleepGuard, Event.PowerClearRequestFailed, error: true, win32: code);
        }
        finally
        {
            try { request.Dispose(); } // Close even if Windows reports a failed clear.
            finally
            {
                // Clearing the hold exposes the accumulated idle age; start a fresh system-only idle interval.
                if (reason == SleepReleaseReason.Idle) ResetSystemIdleTimer();
            }
        }
        log.Write(Source.SleepGuard, Event.HoldReleased, reason: reason);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Release(SleepReleaseReason.Disposed);
    }
}

internal interface ISystemPowerRequest : IDisposable
{
    int? SetSystemRequired();
    int? ClearSystemRequired();
}

internal sealed class WindowsSystemPowerRequest(SafeFileHandle handle) : ISystemPowerRequest
{
    private const uint ContextVersion = 0;
    private const uint SimpleString = 1;
    private const uint EsSystemRequired = 0x00000001u;
    private const string Reason = "FluentCode：OpenCode 还有任务在运行";

    private enum PowerRequestType { SystemRequired = 1 }

    [StructLayout(LayoutKind.Sequential)]
    private struct ReasonContext
    {
        internal uint Version;
        internal uint Flags;
        internal IntPtr SimpleReasonString;
        // Size the union for its larger Detailed member, even when passing SimpleReasonString.
        internal ushort DetailedReasonId;
        internal uint ReasonStringCount;
        internal IntPtr ReasonStrings;
    }

    internal static (ISystemPowerRequest? Request, int? Error) Create()
    {
        var reason = Marshal.StringToHGlobalUni(Reason);
        try
        {
            var context = new ReasonContext { Version = ContextVersion, Flags = SimpleString, SimpleReasonString = reason };
            var request = PowerCreateRequest(ref context);
            if (!request.IsInvalid) return (new WindowsSystemPowerRequest(request), null);
            var error = Marshal.GetLastWin32Error();
            request.Dispose();
            return (null, error);
        }
        finally { Marshal.FreeHGlobal(reason); }
    }

    public int? SetSystemRequired() => PowerSetRequest(handle, PowerRequestType.SystemRequired) ? null : Marshal.GetLastWin32Error();
    public int? ClearSystemRequired() => PowerClearRequest(handle, PowerRequestType.SystemRequired) ? null : Marshal.GetLastWin32Error();
    public void Dispose() => handle.Dispose();

    // A one-shot system reset preserves normal display timeout and does not set a persistent thread state.
    internal static int? ResetSystemIdleTimer() => SetThreadExecutionState(EsSystemRequired) != 0 ? null : Marshal.GetLastWin32Error();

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
