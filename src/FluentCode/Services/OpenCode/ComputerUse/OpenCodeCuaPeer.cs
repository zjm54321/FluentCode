using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace FluentCode.Services.OpenCode.ComputerUse;

/// <summary>One root tab. The SSE epoch, server binding and native connection are separately fenced.</summary>
internal sealed class OpenCodeCuaPeer : IAsyncDisposable
{
    private sealed class Attempt(long generation, CancellationToken lifetime) : IDisposable
    {
        internal long Generation { get; } = generation;
        internal OpenCodeCuaBinding? Binding { get; set; }
        internal string? EndReason;
        internal volatile bool Retry;
        internal CancellationTokenSource Stop { get; } = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        internal Channel<OpenCodeCuaControl> Controls { get; } = Channel.CreateBounded<OpenCodeCuaControl>(128);
        public void Dispose() => Stop.Dispose();
    }

    private static readonly string ClientInstanceId = Guid.NewGuid().ToString("N");
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromSeconds(30);
    private readonly object _sync = new();
    private readonly OpenCodeCuaRpc _rpc;
    private readonly OpenCodeCuaEventFeed _feed;
    private readonly OpenCodeCuaAppGrantStore _grants;
    private readonly Func<string, OpenCodeCuaAppIdentity, CancellationToken, Task<OpenCodeCuaGrantDecision>>? _consent;
    private readonly bool _allowSystemInput;
    private readonly Func<CancellationToken, Task<IOpenCodeCuaNativeRuntime>> _startRuntime;
    private readonly IOpenCodeCuaForegroundGuard? _foregroundGuard;
    private readonly CancellationTokenSource _stop;
    private readonly Func<CancellationToken, Task>? _waitForAttach;
    private readonly Channel<long> _epochs = Channel.CreateBounded<long>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });
    private Attempt? _attempt;
    private Task _run = Task.CompletedTask;
    private long _epoch = -1;
    private string? _previousConnectionId;
    private string _stopReason = "tab-closed";
    private bool _disposed, _cleanupFailed;
    private OpenCodeCuaPeerStatus _status = new();

    internal OpenCodeCuaPeer(OpenCodeClient client, string sessionId, string directory, OpenCodeCuaEventFeed feed,
        OpenCodeCuaAppGrantStore grants,
        Func<string, OpenCodeCuaAppIdentity, CancellationToken, Task<OpenCodeCuaGrantDecision>>? consent,
        bool allowSystemInput, Func<CancellationToken, Task<IOpenCodeCuaNativeRuntime>> startRuntime, CancellationToken lifetime,
        Func<CancellationToken, Task>? waitForAttach = null, IOpenCodeCuaForegroundGuard? foregroundGuard = null)
    {
        SessionId = sessionId;
        Directory = directory;
        _rpc = new(client, directory);
        _feed = feed;
        _grants = grants;
        _consent = consent;
        _allowSystemInput = allowSystemInput;
        _startRuntime = startRuntime;
        _foregroundGuard = foregroundGuard;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _waitForAttach = waitForAttach;
    }

    internal string SessionId { get; }
    internal string Directory { get; }
    internal OpenCodeCuaPeerStatus Status => Volatile.Read(ref _status);
    internal event EventHandler? StatusChanged;

    internal void Start(Task predecessor)
    {
        // Subscribe before any request; the server can issue a wake before attach's response reaches us.
        _feed.Control += OnControl;
        _feed.ConnectionChanged += OnConnectionChanged;
        OnConnectionChanged(_feed.Generation);
        _run = Task.Run(async () =>
        {
            await predecessor.ConfigureAwait(false);
            if (predecessor is Task<bool> cleanup && !cleanup.Result) return;
            await RunAsync().ConfigureAwait(false);
        });
    }

    private void OnConnectionChanged(long generation)
    {
        lock (_sync)
        {
            if (_disposed || generation <= _epoch) return;
            _epoch = generation;
            if (_attempt is { } attempt) Interlocked.CompareExchange(ref attempt.EndReason, "sse-down", null);
            _ = _attempt?.Stop.CancelAsync();
            _epochs.Writer.TryWrite(generation);
        }
    }

    private void OnControl(long generation, OpenCodeCuaControl control)
    {
        if (control.Binding.SessionId != SessionId) return;
        lock (_sync)
        {
            if (_attempt is not { } attempt || attempt.Generation != generation || attempt.Stop.IsCancellationRequested
                || attempt.Binding is { } binding && binding != control.Binding) return;
            if (!attempt.Controls.Writer.TryWrite(control))
            {
                Interlocked.CompareExchange(ref attempt.EndReason, "connection-lost", null);
                attempt.Retry = true;
                _ = attempt.Stop.CancelAsync();
            }
        }
    }

    private async Task RunAsync()
    {
        try
        {
            await foreach (var generation in _epochs.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
            {
                if (_cleanupFailed) return;
                if (!OpenCodeCuaEventFeed.IsConnected(generation)) continue;
                for (var delay = 0; ; delay = delay == 0 ? 1 : Math.Min(delay * 2, 15))
                {
                    Attempt attempt;
                    lock (_sync)
                    {
                        if (_disposed || _epoch != generation || _stop.IsCancellationRequested) break;
                        _attempt = attempt = new(generation, _stop.Token);
                    }
                    try
                    {
                        if (delay != 0) await Task.Delay(TimeSpan.FromSeconds(delay), attempt.Stop.Token).ConfigureAwait(false);
                        await RunAttemptAsync(attempt).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (attempt.Stop.IsCancellationRequested) { }
                    catch (Exception ex)
                    {
                        attempt.Retry = IsTransient(ex) || ex is OpenCodeCuaRpcException { Unavailable: true };
                        OpenCodeRuntimeLog.Peer(OpenCodeRuntimeLog.Source.Cua, FailureReason(ex, "attach-failed"),
                            (ex as OpenCodeCuaRpcException)?.Status);
                    }
                    finally
                    {
                        lock (_sync)
                        {
                            _attempt = null;
                            attempt.Dispose();
                        }
                    }
                    if (!attempt.Retry || _cleanupFailed) break;
                    if (attempt.Binding is not null) delay = 0;
                }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
    }

    private async Task RunAttemptAsync(Attempt attempt)
    {
        var ct = attempt.Stop.Token;
        if (_waitForAttach is not null) await _waitForAttach(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        OpenCodeRuntimeLog.Peer(OpenCodeRuntimeLog.Source.Cua, "attaching");
        var leaseStart = Stopwatch.GetTimestamp();
        var attachment = await _rpc.AttachAsync(SessionId, ct, ClientInstanceId, _previousConnectionId).ConfigureAwait(false);
        var binding = attachment.Binding;
        _previousConnectionId = binding.ConnectionId;
        lock (_sync) attempt.Binding = binding;
        OpenCodeRuntimeLog.Peer(OpenCodeRuntimeLog.Source.Cua, "attached");
        var session = new OpenCodeCuaSession(SessionId, attachment.AcceptedMethods,
            _grants, _consent, _allowSystemInput, _startRuntime, SetStatus, _foregroundGuard);
        var heartbeat = HeartbeatAsync(binding, attempt, leaseStart);
        var queued = new Queue<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var cancelled = new HashSet<string>(StringComparer.Ordinal);
        Task<bool>? working = null;
        string? active = null;
        CancellationTokenSource? request = null;
        var release = false;
        var detached = false;
        try
        {
            var next = attempt.Controls.Reader.WaitToReadAsync(ct).AsTask();
            while (!ct.IsCancellationRequested)
            {
                while (attempt.Controls.Reader.TryRead(out var control))
                {
                    if (control.Binding != binding) continue; // Includes pre-attach events from other bindings.
                    if (control.Kind == OpenCodeCuaControlKind.Detached)
                    {
                        detached = true;
                        Interlocked.CompareExchange(ref attempt.EndReason, "server-detached", null);
                        return;
                    }
                    var id = control.CommandId!;
                    if (control.Kind == OpenCodeCuaControlKind.Cancel)
                    {
                        if (!cancelled.Add(id)) continue;
                        release = true;
                        if (id == active) request?.Cancel();
                    }
                    else if (seen.Add(id)) queued.Enqueue(id);
                    if (seen.Count + cancelled.Count > 65536)
                    {
                        Interlocked.CompareExchange(ref attempt.EndReason, "protocol-failed", null);
                        return;
                    }
                }
                if (working?.IsCompleted == true)
                {
                    if (!await working.ConfigureAwait(false)) return;
                    release |= request!.IsCancellationRequested;
                    working = null;
                    active = null;
                    request!.Dispose();
                    request = null;
                }
                if (working is null)
                {
                    if (release)
                    {
                        // Also close the native pipe: window-message holds are released by native disconnect.
                        release = false;
                        if (!await ResetAsync(session, clearGrants: false).ConfigureAwait(false)) return;
                    }
                    while (queued.TryDequeue(out var id))
                    {
                        if (cancelled.Contains(id)) continue;
                        active = id;
                        request = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        request.CancelAfter(TimeSpan.FromSeconds(56));
                        working = ExecuteAsync(session, binding, id, request.Token, attempt);
                        break;
                    }
                }
                if (next.IsCompleted) next = attempt.Controls.Reader.WaitToReadAsync(ct).AsTask();
                if (working is null) await next.ConfigureAwait(false);
                else await Task.WhenAny(next, working).ConfigureAwait(false);
            }
        }
        finally
        {
            await attempt.Stop.CancelAsync().ConfigureAwait(false);
            if (working is not null) await working.ConfigureAwait(false);
            request?.Dispose();
            // Detach concurrently with local release; an offline server must not delay local safety.
            var reason = Volatile.Read(ref attempt.EndReason) ?? (_stop.IsCancellationRequested
                ? Volatile.Read(ref _stopReason) : "command-failed");
            OpenCodeRuntimeLog.Peer(OpenCodeRuntimeLog.Source.Cua, reason);
            var detach = detached ? Task.CompletedTask : DetachAsync(binding, reason);
            await ResetAsync(session, clearGrants: true).ConfigureAwait(false);
            await detach.ConfigureAwait(false);
            await heartbeat.ConfigureAwait(false);
        }
    }

    private async Task<bool> ExecuteAsync(OpenCodeCuaSession session, OpenCodeCuaBinding binding, string id,
        CancellationToken command, Attempt attempt)
    {
        OpenCodeCuaCommand pulled;
        try { pulled = await _rpc.PullAsync(binding, id, command).ConfigureAwait(false); }
        catch (OpenCodeCuaRpcException ex) when (ex.Unavailable) { return true; }
        catch (OperationCanceledException) when (command.IsCancellationRequested) { return true; }
        catch (Exception ex) { return EndForCommandError(attempt, ex); }

        System.Text.Json.Nodes.JsonNode? result = null;
        string? error = null;
        var stillUsable = true;
        try { result = await session.ExecuteAsync(pulled, command).ConfigureAwait(false); }
        catch (OpenCodeCuaRefusal ex) { error = ex.Message; }
        catch (OperationCanceledException) when (command.IsCancellationRequested)
        {
            if (attempt.Stop.IsCancellationRequested) return false;
            // An SSE cancel already closes the tool. Do not send a success or replay a possibly dispatched action.
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"CUA execution: {ex.GetType().Name}");
            error = "Windows CUA 操作未能确认（OutcomeUnknown）。请检查应用状态，不要自动重试。";
            stillUsable = false;
        }
        if (command.IsCancellationRequested) return stillUsable;
        try { await _rpc.RespondAsync(binding, id, result, error, command).ConfigureAwait(false); }
        catch (OpenCodeCuaRpcException ex) when (ex.Unavailable) { } // Late result: never resend.
        catch (OperationCanceledException) when (command.IsCancellationRequested) { }
        catch (Exception ex) { return EndForCommandError(attempt, ex); }
        return stillUsable;
    }

    private static bool EndForCommandError(Attempt attempt, Exception error)
    {
        Interlocked.CompareExchange(ref attempt.EndReason, FailureReason(error, "command-failed"), null);
        if (IsTransient(error)) attempt.Retry = true;
        return false; // A fresh binding must never replay a pull or an uncertain action/result.
    }

    private async Task HeartbeatAsync(OpenCodeCuaBinding binding, Attempt attempt, long leaseStart)
    {
        var ct = attempt.Stop.Token;
        try
        {
            while (true)
            {
                var delay = HeartbeatInterval - Stopwatch.GetElapsedTime(leaseStart);
                if (delay > TimeSpan.Zero) await Task.Delay(delay, ct).ConfigureAwait(false);
                for (var retry = 0; ; retry++)
                {
                    var sent = Stopwatch.GetTimestamp();
                    var remaining = LeaseDuration - Stopwatch.GetElapsedTime(leaseStart, sent);
                    if (remaining <= TimeSpan.Zero) throw new OpenCodeTimeoutException("CUA 心跳租约已过期。");
                    using var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    request.CancelAfter(remaining < TimeSpan.FromSeconds(4) ? remaining : TimeSpan.FromSeconds(4));
                    try
                    {
                        await _rpc.HeartbeatAsync(binding, request.Token).ConfigureAwait(false);
                        leaseStart = sent; // The server may have accepted this heartbeat before we observed its response.
                        break;
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested
                        && (IsTransient(ex) || ex is OperationCanceledException && request.IsCancellationRequested))
                    {
                        var backoff = TimeSpan.FromSeconds(retry == 0 ? 2 : 4);
                        if (retry == 3 || backoff >= LeaseDuration - Stopwatch.GetElapsedTime(leaseStart)) throw;
                        await Task.Delay(backoff, ct).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Interlocked.CompareExchange(ref attempt.EndReason, FailureReason(ex, "heartbeat-failed"), null);
            OpenCodeRuntimeLog.Peer(OpenCodeRuntimeLog.Source.Cua, "heartbeat-failed",
                (ex as OpenCodeCuaRpcException)?.Status);
            if (IsTransient(ex) || ex is OperationCanceledException or OpenCodeCuaRpcException { Unavailable: true })
                attempt.Retry = true;
            await attempt.Stop.CancelAsync().ConfigureAwait(false);
        }
    }

    private static bool IsTransient(Exception error) => error is OpenCodeTransportException or OpenCodeTimeoutException
        or OpenCodeCuaRpcException { Transient: true };

    private static string FailureReason(Exception error, string fallback) => error switch
    {
        OpenCodeCuaRpcException { Unsupported: true } => "unsupported",
        OpenCodeCuaRpcException { Unavailable: true } => "unavailable",
        OpenCodeCuaRpcException { Status: 503 } => "http-503",
        OpenCodeCuaRpcException { Transient: true } => "http-5xx",
        OpenCodeProtocolException => "protocol-failed",
        _ => fallback,
    };

    private async Task DetachAsync(OpenCodeCuaBinding binding, string reason)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try { await _rpc.DetachAsync(binding, reason, deadline.Token).ConfigureAwait(false); }
        catch (OpenCodeCuaRpcException ex) when (ex.Unavailable) { } // The binding is already gone.
        catch (Exception ex)
        {
            if (_stop.IsCancellationRequested) _cleanupFailed = true; // Explicit stop must report an unconfirmed remote detach.
            Debug.WriteLine($"CUA detach: {ex.GetType().Name}");
        }
    }

    private async Task<bool> ResetAsync(OpenCodeCuaSession session, bool clearGrants)
    {
        try { await session.ResetAsync(clearGrants).ConfigureAwait(false); return true; }
        catch (Exception ex)
        {
            _cleanupFailed = true;
            Debug.WriteLine($"CUA native cleanup: {ex.GetType().Name}");
            return false;
        }
    }

    private void SetStatus(OpenCodeCuaPeerStatus status)
    {
        if (Interlocked.Exchange(ref _status, status) != status) StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    internal async Task<bool> StopAsync(string reason)
    {
        lock (_sync)
        {
            if (!_disposed)
            {
                _disposed = true;
                Volatile.Write(ref _stopReason, reason);
                _feed.Control -= OnControl;
                _feed.ConnectionChanged -= OnConnectionChanged;
                _ = _stop.CancelAsync();
            }
        }
        await _run.ConfigureAwait(false);
        return !_cleanupFailed;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync("tab-closed").ConfigureAwait(false);
        _stop.Dispose();
    }
}
