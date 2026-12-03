using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FluentCode.Services.Background;

internal interface ISystemSleepGuard : IDisposable
{
    void SetRequired(bool required);
}

// A handle belongs to one continuous hold. All calls are serialized by the work monitor.
internal sealed class WindowsSystemSleepGuard(Func<ISystemPowerRequest?> createRequest) : ISystemSleepGuard
{
    private ISystemPowerRequest? _held;
    private bool _disposed;

    internal WindowsSystemSleepGuard() : this(WindowsSystemPowerRequest.Create) { }

    public void SetRequired(bool required)
    {
        if (_disposed) return;
        if (!required) { Release(); return; }
        if (_held is not null) return;

        var request = createRequest();
        if (request is null) return;
        try
        {
            if (request.SetSystemRequired()) _held = request;
        }
        finally
        {
            if (_held is null) request.Dispose();
        }
    }

    private void Release()
    {
        if (_held is not { } request) return;
        _held = null;
        try { request.ClearSystemRequired(); }
        finally { request.Dispose(); } // Close even if Windows reports a failed clear.
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Release();
    }
}

internal interface ISystemPowerRequest : IDisposable
{
    bool SetSystemRequired();
    void ClearSystemRequired();
}

internal sealed class WindowsSystemPowerRequest(SafeFileHandle handle) : ISystemPowerRequest
{
    private const uint ContextVersion = 0;
    private const uint SimpleString = 1;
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

    internal static ISystemPowerRequest? Create()
    {
        var reason = Marshal.StringToHGlobalUni(Reason);
        try
        {
            var context = new ReasonContext { Version = ContextVersion, Flags = SimpleString, SimpleReasonString = reason };
            var request = PowerCreateRequest(ref context);
            if (!request.IsInvalid) return new WindowsSystemPowerRequest(request);
            request.Dispose();
            return null;
        }
        finally { Marshal.FreeHGlobal(reason); }
    }

    public bool SetSystemRequired() => PowerSetRequest(handle, PowerRequestType.SystemRequired);
    public void ClearSystemRequired() => PowerClearRequest(handle, PowerRequestType.SystemRequired);
    public void Dispose() => handle.Dispose();

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle PowerCreateRequest(ref ReasonContext context);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PowerSetRequest(SafeFileHandle request, PowerRequestType type);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PowerClearRequest(SafeFileHandle request, PowerRequestType type);
}
