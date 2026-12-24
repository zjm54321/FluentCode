using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace FluentCode.Services.OpenCode.ComputerUse;

internal sealed record OpenCodeCuaTab(string SessionId, string? Directory, string? ParentId);

/// <summary>Owner-context manager. Only verified entries from the open tab inventory can create peers.</summary>
internal sealed class OpenCodeCuaPeerManager(
    OpenCodeClient client,
    OpenCodeCuaEventFeed feed,
    OpenCodeCuaAppGrantStore grants,
    Func<string, OpenCodeCuaAppIdentity, CancellationToken, Task<OpenCodeCuaGrantDecision>>? consent,
    Func<CancellationToken, Task<IOpenCodeCuaNativeRuntime>> startRuntime,
    CancellationToken lifetime,
    Task? predecessor = null,
    IOpenCodeCuaForegroundGuard? foregroundGuard = null) : IAsyncDisposable
{
    private readonly Dictionary<string, OpenCodeCuaPeer> _peers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task<bool>> _retiring = new(StringComparer.Ordinal);
    private readonly HashSet<string> _emergencyStopped = new(StringComparer.Ordinal);
    private readonly OpenCodePeerAttachPacer _attachPacer = new();
    private bool _allowSystemInput, _disposed;

    internal event EventHandler? StatusChanged;
    internal OpenCodeCuaPeer? GetPeer(string sessionId) => _peers.GetValueOrDefault(sessionId);
    internal bool IsEmergencyStopped(string sessionId) => _emergencyStopped.Contains(sessionId);

    internal void SyncTabs(IEnumerable<OpenCodeCuaTab> openTabs, bool enabled, bool allowSystemInput, string? selectedSessionId = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _attachPacer.Select(selectedSessionId);
        var inventory = openTabs.ToArray();
        var desired = enabled
            ? inventory.Where(tab => tab.ParentId is null && !string.IsNullOrWhiteSpace(tab.Directory))
                .ToDictionary(tab => tab.SessionId, StringComparer.Ordinal)
            : new Dictionary<string, OpenCodeCuaTab>(StringComparer.Ordinal);
        _emergencyStopped.RemoveWhere(id => !inventory.Any(tab => tab.SessionId == id));
        foreach (var peer in _peers.Values.ToArray())
        {
            if (!desired.TryGetValue(peer.SessionId, out var tab) || tab.Directory != peer.Directory || allowSystemInput != _allowSystemInput)
                Retire(peer.SessionId, !enabled ? "disabled" : "tab-or-policy-changed");
        }
        _allowSystemInput = allowSystemInput;
        foreach (var tab in desired.Values)
        {
            if (_peers.ContainsKey(tab.SessionId) || _emergencyStopped.Contains(tab.SessionId)) continue;
            var peer = new OpenCodeCuaPeer(client, tab.SessionId, tab.Directory!, feed, grants, consent,
                allowSystemInput, startRuntime, lifetime, ct => _attachPacer.WaitAsync(tab.SessionId, ct), foregroundGuard);
            _peers.Add(tab.SessionId, peer);
            peer.StatusChanged += OnStatusChanged;
            peer.Start(_retiring.GetValueOrDefault(tab.SessionId) ?? predecessor ?? Task.CompletedTask);
        }
    }

    internal Task<bool> EmergencyStopAsync(string sessionId)
    {
        if (!_peers.ContainsKey(sessionId)) return Task.FromResult(false);
        _emergencyStopped.Add(sessionId);
        return Retire(sessionId, "emergency-stop");
    }

    internal void RecallGrants()
    {
        // Cancel any in-flight work before reopening peers. Re-selection checks the remaining grants on disk.
        foreach (var id in _peers.Keys.ToArray()) Retire(id, "local-grant-revoked");
    }

    private Task<bool> Retire(string id, string reason)
    {
        var peer = _peers[id];
        _peers.Remove(id);
        peer.StatusChanged -= OnStatusChanged;
        var stopping = FinishAsync(peer, reason);
        // A replacement may have been stopped before its predecessor completed. The replacement waits
        // for its predecessor, so this task also carries forward that previous retirement.
        _retiring[id] = stopping;
        OnStatusChanged(this, EventArgs.Empty);
        return stopping;
    }

    private static async Task<bool> FinishAsync(OpenCodeCuaPeer peer, string reason)
    {
        try { return await peer.StopAsync(reason).ConfigureAwait(false); }
        finally { await peer.DisposeAsync().ConfigureAwait(false); }
    }

    private void OnStatusChanged(object? sender, EventArgs e) => StatusChanged?.Invoke(this, e);

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var id in _peers.Keys.ToArray()) _ = Retire(id, "source-closed");
        await Task.WhenAll(_retiring.Values).ConfigureAwait(false);
        _retiring.Clear();
    }
}
