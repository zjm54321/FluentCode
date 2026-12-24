using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace FluentCode.Services.OpenCode.ComputerUse;

internal interface IOpenCodeCuaForegroundGuard
{
    Task<IDisposable> ProtectAsync(string method, CancellationToken ct);
}

internal sealed class OpenCodeCuaForegroundGuard : IOpenCodeCuaForegroundGuard
{
    internal static readonly IOpenCodeCuaForegroundGuard System = new OpenCodeCuaForegroundGuard();
    internal static readonly IOpenCodeCuaForegroundGuard None = new NoProtection();
    private const uint LockForeground = 1, UnlockForeground = 2;
    private const int QuietMilliseconds = 120, PollMilliseconds = 30, MaxWaitMilliseconds = 600;

    private readonly object _sync = new();
    private int _lockLeases;

    private OpenCodeCuaForegroundGuard() { }

    internal static bool IsMutatingMethod(string method)
        => method is "invoke" or "setValue" or "performAction" or "selectText" or "click" or "toggleMouse" or "drag" or "mouseMove";

    internal static uint IdleMilliseconds(uint nowTick, uint lastInputTick) => unchecked(nowTick - lastInputTick);

    public async Task<IDisposable> ProtectAsync(string method, CancellationToken ct)
    {
        if (!IsMutatingMethod(method) || !OperatingSystem.IsWindows()) return EmptyLease.Instance;
        ct.ThrowIfCancellationRequested();
        var before = GetForegroundWindow();
        if (before == 0) return EmptyLease.Instance;

        // Windows only lets the foreground process lock. For other apps, avoid dispatching in the middle of input.
        if (!IsOwnWindow(before))
        {
            await WaitForQuietInputAsync(ct).ConfigureAwait(false);
            before = GetForegroundWindow();
            if (before == 0) return EmptyLease.Instance;
        }

        ct.ThrowIfCancellationRequested();
        var locked = IsOwnWindow(before) && TryLockForeground();
        return new ForegroundLease(this, before, method, locked);
    }

    private static bool IsOwnWindow(nint window)
        => GetWindowThreadProcessId(window, out var processId) != 0 && processId == (uint)Environment.ProcessId;

    private static async Task WaitForQuietInputAsync(CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        while (GetLastInputInfo(ref info) && IdleMilliseconds(unchecked((uint)Environment.TickCount), info.dwTime) < QuietMilliseconds)
        {
            var remaining = MaxWaitMilliseconds - (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (remaining <= 0) return;
            await Task.Delay(Math.Min(remaining, PollMilliseconds), ct).ConfigureAwait(false);
        }
    }

    private bool TryLockForeground()
    {
        lock (_sync)
        {
            // A second lock request can fail while the existing process lock is still held.
            if (!LockSetForegroundWindow(LockForeground) && _lockLeases == 0) return false;
            _lockLeases++;
            return true;
        }
    }

    private void ReleaseForeground()
    {
        // The lock is process-wide. One root tab finishing must not release protection for another.
        lock (_sync)
            if (--_lockLeases == 0) _ = LockSetForegroundWindow(UnlockForeground);
    }

    private sealed class ForegroundLease(OpenCodeCuaForegroundGuard owner, nint before, string method, bool locked) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            if (locked) owner.ReleaseForeground();
            var after = GetForegroundWindow();
            if (after != 0 && after != before)
                OpenCodeRuntimeLog.Peer(OpenCodeRuntimeLog.Source.Cua, "fg-changed:" + method + (locked ? ":locked" : ":unlocked"));
        }
    }

    private sealed class NoProtection : IOpenCodeCuaForegroundGuard
    {
        public Task<IDisposable> ProtectAsync(string method, CancellationToken ct) => Task.FromResult<IDisposable>(EmptyLease.Instance);
    }

    private sealed class EmptyLease : IDisposable
    {
        internal static readonly EmptyLease Instance = new();
        public void Dispose() { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockSetForegroundWindow(uint code);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
}
