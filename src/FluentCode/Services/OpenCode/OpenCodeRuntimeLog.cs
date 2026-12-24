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
    internal enum Source { App, Ui, Http, Sse, Reconcile, Bridge, SleepGuard, Browser, Cua }
    internal enum Event
    {
        Diagnostic, HandledException, Status, Timeout, TransportFailed, InvalidResponse, Disconnected, RefreshFailed, HelloFailed,
        HoldAcquired, HoldReleased, PollFailed, PowerCreateRequestFailed, PowerSetRequestFailed, PowerClearRequestFailed, ResetIdleFailed,
        UiFreeze, UiRecovered,
        WakeTimerArmed, WakeTimerFired, WakeTimerCancelled, WakeTimerFailed,
    }
    internal enum SleepReleaseReason { Idle, PollFailed, Disabled, Disposed }

    internal const int MaxBytes = 256 * 1024;
    internal static OpenCodeRuntimeLog Shared { get; } = new();

    internal static void Peer(Source source, string reason, int? status = null)
        => Shared.Write(source, Event.Diagnostic, diagnostic: reason, status: status);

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
        SleepReleaseReason? reason = null, int? win32 = null, string? endpoint = null,
        int? durationMs = null, int? queueDepth = null)
    {
        lock (_sync)
        {
            if (_resolve is null) return;
            var label = kind == Event.Diagnostic ? SafeDiagnostic(diagnostic) : kind.ToString();
            var level = error ? "ERROR" : kind is Event.HoldAcquired or Event.HoldReleased or Event.UiRecovered
                or Event.WakeTimerArmed or Event.WakeTimerFired or Event.WakeTimerCancelled ? "INFO" : "WARN";
            var line = string.Create(CultureInfo.InvariantCulture, $"{DateTimeOffset.UtcNow:O} level={level} source={source} message={label}");
            if (hresult is { } hr) line += FormattableString.Invariant($" hresult=0x{hr:X8}");
            if (status is >= 100 and <= 599) line += FormattableString.Invariant($" status={status}");
            if (source == Source.Http && kind == Event.Status) line += " endpoint=" + SafeEndpoint(endpoint);
            if (reason is { } releaseReason) line += " reason=" + (releaseReason switch
            {
                SleepReleaseReason.Idle => "idle",
                SleepReleaseReason.PollFailed => "poll-failed",
                SleepReleaseReason.Disabled => "disabled",
                SleepReleaseReason.Disposed => "disposed",
                _ => "unknown",
            });
            if (win32 is { } code) line += FormattableString.Invariant($" win32={code}");
            if (durationMs is >= 0) line += FormattableString.Invariant($" durationMs={durationMs}");
            if (queueDepth is >= 0) line += FormattableString.Invariant($" queueDepth={queueDepth}");
            if (_pending.Count == 4096) _pending.Dequeue();
            _pending.Enqueue(line);
            _writer ??= Task.Run(Drain);
        }
    }

    // Only exact static routes/templates survive. IDs, queries and even token-shaped unknown labels are discarded.
    private static string SafeEndpoint(string? endpoint) => endpoint switch
    {
        "api/location" or "api/session" or "api/session/active" or "api/experimental/job"
            or "api/experimental/automation" or "api/experimental/automation/{automationID}"
            or "api/experimental/automation/{automationID}/pause" or "api/experimental/automation/{automationID}/resume"
            or "api/experimental/automation/{automationID}/run"
            or "api/experimental/persistent-pty" or "api/agent" or "api/command" or "api/skill"
            or "api/model" or "api/model/default" or "api/config" or "api/mcp" or "api/plugin"
            or "api/info" or "api/event" or "api/project" or "api/fs/list" or "api/fs/find" or "api/pair"
            or "api/session/{sessionID}" or "api/session/{sessionID}/prompt" or "api/session/{sessionID}/interrupt"
            or "api/session/{sessionID}/message" or "api/session/{sessionID}/inbox" or "api/session/{sessionID}/fork"
            or "api/session/{sessionID}/permission" or "api/session/{sessionID}/form"
            or "api/session/{sessionID}/agent" or "api/session/{sessionID}/view" or "api/session/{sessionID}/generate"
            or "api/session/{sessionID}/command" or "api/session/{sessionID}/shell"
            or "api/session/{sessionID}/permission/{requestID}" or "api/session/{sessionID}/permission/{requestID}/reply"
            or "api/session/{sessionID}/form/{formID}" or "api/session/{sessionID}/form/{formID}/reply"
            or "api/session/{sessionID}/inbox/{inboxID}" => endpoint!,
        _ => "other",
    };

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
            or "tray-callback-failed" or "tray-unavailable" or "window-close-dispatch-unavailable"
            or "attaching" or "attached" or "sse-down" or "heartbeat-failed" or "http-503" or "http-5xx"
            or "unavailable" or "replaced" or "server-detached" or "tab-closed" or "source-closed" or "unsupported"
            or "attach-failed" or "connection-lost" or "protocol-failed" or "command-failed"
            or "fg-changed:invoke:locked" or "fg-changed:invoke:unlocked"
            or "fg-changed:setValue:locked" or "fg-changed:setValue:unlocked"
            or "fg-changed:performAction:locked" or "fg-changed:performAction:unlocked"
            or "fg-changed:selectText:locked" or "fg-changed:selectText:unlocked"
            or "fg-changed:click:locked" or "fg-changed:click:unlocked"
            or "fg-changed:toggleMouse:locked" or "fg-changed:toggleMouse:unlocked"
            or "fg-changed:drag:locked" or "fg-changed:drag:unlocked"
            or "fg-changed:mouseMove:locked" or "fg-changed:mouseMove:unlocked"
            or "disabled" or "tab-or-policy-changed" or "emergency-stop" or "local-grant-revoked" => code!,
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
