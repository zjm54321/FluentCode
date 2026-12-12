using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace FluentCode.Services.OpenCode;

/// <summary>A best-effort, bounded runtime record. Only fixed labels and numeric metadata reach disk.</summary>
internal sealed class OpenCodeRuntimeLog
{
    internal enum Source { App, Ui, Http, Sse, Reconcile, Bridge, SleepGuard }
    internal enum Event
    {
        Diagnostic, HandledException, Status, Timeout, TransportFailed, InvalidResponse, Disconnected, RefreshFailed, HelloFailed,
        HoldAcquired, HoldReleased, PowerCreateRequestFailed, PowerSetRequestFailed, PowerClearRequestFailed, ResetIdleFailed,
    }
    internal enum SleepReleaseReason { Idle, PollFailed, Disabled, Disposed }

    internal const int MaxBytes = 256 * 1024;
    internal static OpenCodeRuntimeLog Shared { get; } = new();

    private readonly object _sync = new();
    private readonly Queue<string> _pending = new();
    private Func<string?>? _resolve;
    private Task? _writer;

    internal void Configure(Func<string?> path)
    {
        lock (_sync) _resolve = path;
    }

    // Deliberately no message/exception overload: exception strings and server payloads may contain prompts or secrets.
    internal void Write(Source source, Event kind, bool error = false, int? hresult = null, int? status = null, string? diagnostic = null,
        SleepReleaseReason? reason = null, int? win32 = null)
    {
        lock (_sync)
        {
            if (_resolve is null) return;
            var label = kind == Event.Diagnostic ? SafeDiagnostic(diagnostic) : kind.ToString();
            var level = error ? "ERROR" : kind is Event.HoldAcquired or Event.HoldReleased ? "INFO" : "WARN";
            var line = string.Create(CultureInfo.InvariantCulture, $"{DateTimeOffset.UtcNow:O} level={level} source={source} message={label}");
            if (hresult is { } hr) line += FormattableString.Invariant($" hresult=0x{hr:X8}");
            if (status is >= 100 and <= 599) line += FormattableString.Invariant($" status={status}");
            if (reason is { } releaseReason) line += " reason=" + (releaseReason switch
            {
                SleepReleaseReason.Idle => "idle",
                SleepReleaseReason.PollFailed => "poll-failed",
                SleepReleaseReason.Disabled => "disabled",
                SleepReleaseReason.Disposed => "disposed",
                _ => "unknown",
            });
            if (win32 is { } code) line += FormattableString.Invariant($" win32={code}");
            if (_pending.Count == 4096) _pending.Dequeue();
            _pending.Enqueue(line);
            _writer ??= Task.Run(Drain);
        }
    }

    // App diagnostics are not a free-text field. Unknown codes are discarded in full, including apparently safe
    // tokens: a prompt or a credential need not contain punctuation or whitespace.
    private static string SafeDiagnostic(string? code) => code switch
    {
        "activation-failed" or "activation-ipc-rejected" or "activation-ipc-unavailable"
            or "activation-registration-unavailable" or "activation-secondary-transfer-failed"
            or "app-callback-failed" or "app-fonts-initialize-failed" or "app-launch-failed"
            or "navigation-queue-overflow" or "navigation-stale-endpoint" or "notifications-unavailable"
            or "opencode-basic-credential-required" or "opencode-configuration-failed"
            or "opencode-configuration-invalid" or "opencode-credential-missing" or "opencode-credential-read-failed"
            or "opencode-interaction" or "opencode-monitor-notifications-unavailable" or "opencode-observation"
            or "opencode-session-view-unconfirmed" or "opencode-shutdown-failed" or "opencode-ssh-connect-failed"
            or "opencode-ssh-old-credential-cleanup-failed" or "taskbar-initialize" or "taskbar-observation-updated"
            or "taskbar-session-observed" or "taskbar-shutdown" or "taskbar-task-acknowledged" or "taskbar-task-updated"
            or "tray-callback-failed" or "tray-unavailable" or "window-close-dispatch-unavailable" => code!,
        _ => "redacted-diagnostic",
    };

    internal async Task FlushAsync(TimeSpan wait)
    {
        Task? writer;
        lock (_sync) writer = _writer;
        if (writer is null) return;
        try { await writer.WaitAsync(wait).ConfigureAwait(false); }
        catch (TimeoutException) { }
    }

    private void Drain()
    {
        while (true)
        {
            string[] lines;
            Func<string?>? resolve;
            lock (_sync)
            {
                if (_pending.Count == 0) { _writer = null; return; }
                lines = _pending.ToArray();
                _pending.Clear();
                resolve = _resolve;
            }
            try
            {
                if (resolve?.Invoke() is { Length: > 0 } path) Append(path, lines);
            }
            catch (Exception) { /* Log I/O must not affect app behavior. */ }
        }
    }

    private static void Append(string path, string[] lines)
    {
        if (Path.GetDirectoryName(path) is { Length: > 0 } directory) Directory.CreateDirectory(directory);
        using var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        foreach (var line in lines)
        {
            var bytes = Encoding.UTF8.GetBytes(line + "\n");
            if (file.Length + bytes.Length > MaxBytes)
            {
                // Read at most half the cap, even if somebody has externally replaced the log with a larger file.
                var tail = new byte[(int)Math.Min(file.Length, MaxBytes / 2 + 1)];
                file.Position = file.Length - tail.Length;
                file.ReadExactly(tail);
                var keep = 0;
                if (tail.Length > MaxBytes / 2)
                {
                    var next = tail.AsSpan().IndexOf((byte)'\n');
                    keep = next < 0 ? tail.Length : next + 1;
                }
                file.SetLength(0);
                file.Position = 0;
                file.Write(tail.AsSpan(keep));
            }
            else file.Position = file.Length;
            file.Write(bytes);
        }
    }
}
