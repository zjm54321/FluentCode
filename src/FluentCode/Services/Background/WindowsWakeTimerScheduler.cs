using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace FluentCode.Services.Background;

internal interface IWakeTimerScheduler : IDisposable
{
    int? Arm(DateTimeOffset dueAt, Action callback);
    void Cancel();
}

public enum AutomationWakeMode { Disabled, Idle, ActiveWork, ShortKeepAwake, WakeTimerArmed, WakeGrace, WakeTimerFailed, Unavailable }
public sealed record AutomationWakeStatus(AutomationWakeMode Mode, DateTimeOffset? NextDueAt = null,
    DateTimeOffset? WakeAt = null, int? Win32Error = null);

/// <summary>One-shot, absolute UTC wake timer. Cancellation invalidates callbacks before releasing native resources.</summary>
internal sealed class WindowsWakeTimerScheduler : IWakeTimerScheduler
{
    private readonly object _sync = new();
    private Registration? _current;
    private bool _disposed;

    public int? Arm(DateTimeOffset dueAt, Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        long due = dueAt.ToFileTime(); // Positive UTC FILETIME follows wall clock through S3.
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            CancelLocked();
            var handle = CreateWaitableTimerExW(IntPtr.Zero, null, 0x1, 0x1F0003);
            if (handle.IsInvalid)
            {
                var error = Marshal.GetLastWin32Error();
                handle.Dispose();
                return error;
            }
            var reason = Marshal.StringToHGlobalUni("FluentCode：唤醒执行 OpenCode 定时自动化");
            try
            {
                var context = new ReasonContext { Version = 0, Flags = 1, SimpleReasonString = reason };
                if (!SetWaitableTimerEx(handle, ref due, 0, IntPtr.Zero, IntPtr.Zero, ref context, 0))
                {
                    var error = Marshal.GetLastWin32Error();
                    handle.Dispose();
                    return error;
                }
                var registration = new Registration(handle);
                _current = registration;
                try
                {
                    registration.Wait = ThreadPool.RegisterWaitForSingleObject(registration.Signal, (_, _) =>
                    {
                        lock (_sync)
                            if (_disposed || !ReferenceEquals(_current, registration)) return;
                        callback(); // Monitor independently checks its arm generation after cancellation.
                    }, null, Timeout.Infinite, executeOnlyOnce: true);
                }
                catch
                {
                    _current = null;
                    CancelWaitableTimer(handle);
                    registration.Dispose();
                    throw;
                }
                return null;
            }
            finally { Marshal.FreeHGlobal(reason); }
        }
    }

    public void Cancel() { lock (_sync) CancelLocked(); }

    private void CancelLocked()
    {
        if (_current is not { } registration) return;
        _current = null;
        CancelWaitableTimer(registration.Handle);
        // Never block the monitor while a previously dispatched callback is waiting for its lock.
        // Retain the native handle until the registered wait has fully drained.
        var drained = new ManualResetEvent(false);
        if (registration.Wait!.Unregister(drained))
        {
            ThreadPool.RegisterWaitForSingleObject(drained, (_, _) =>
            {
                registration.Dispose();
                drained.Dispose();
            }, null, Timeout.Infinite, executeOnlyOnce: true);
        }
        else
        {
            drained.Dispose(); // One-shot wait has already finished.
            registration.Dispose();
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            CancelLocked();
        }
    }

    private sealed class TimerSignal : WaitHandle
    {
        internal TimerSignal(SafeWaitHandle owner) => SafeWaitHandle = new SafeWaitHandle(owner.DangerousGetHandle(), ownsHandle: false);
    }

    private sealed class Registration(SafeWaitHandle handle) : IDisposable
    {
        internal SafeWaitHandle Handle { get; } = handle;
        internal WaitHandle Signal { get; } = new TimerSignal(handle);
        internal RegisteredWaitHandle? Wait { get; set; }
        public void Dispose() { Signal.Dispose(); Handle.Dispose(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ReasonContext
    {
        internal uint Version;
        internal uint Flags;
        internal IntPtr SimpleReasonString;
        internal ushort DetailedReasonId;
        internal uint ReasonStringCount;
        internal IntPtr ReasonStrings;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeWaitHandle CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimerEx(SafeWaitHandle timer, ref long dueTime, int period,
        IntPtr completionRoutine, IntPtr arg, ref ReasonContext context, uint tolerableDelay);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CancelWaitableTimer(SafeWaitHandle timer);
}

public enum WindowsWakeTimerPolicy { Unknown, Disabled, Enabled, ImportantOnly }

/// <summary>Read-only AC RTCWAKE probe. Never changes a power scheme or asks for elevation.</summary>
public static class WindowsPowerPolicyProbe
{
    public static WindowsWakeTimerPolicy ReadAcWakeTimersEnabled()
    {
        if (!OperatingSystem.IsWindows()) return WindowsWakeTimerPolicy.Unknown;
        if (PowerGetActiveScheme(IntPtr.Zero, out var scheme) != 0) return WindowsWakeTimerPolicy.Unknown;
        try
        {
            var sleep = new Guid("238c9fa8-0aad-41ed-83f4-97be242c8f20");
            var rtc = new Guid("bd3b718a-0680-4d9d-8ab2-e1d2b4ac806d");
            var active = Marshal.PtrToStructure<Guid>(scheme);
            if (PowerReadACValueIndex(IntPtr.Zero, ref active, ref sleep, ref rtc, out var value) != 0)
                return WindowsWakeTimerPolicy.Unknown;
            return value switch { 0 => WindowsWakeTimerPolicy.Disabled, 1 => WindowsWakeTimerPolicy.Enabled,
                2 => WindowsWakeTimerPolicy.ImportantOnly, _ => WindowsWakeTimerPolicy.Unknown };
        }
        finally { LocalFree(scheme); }
    }

    [DllImport("PowrProf.dll", ExactSpelling = true)]
    private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("PowrProf.dll", ExactSpelling = true)]
    private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, out uint value);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr LocalFree(IntPtr memory);
}
