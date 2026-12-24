using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Models;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.Configuration;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;
using FluentCode.Services.OpenCode.ComputerUse;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode.Pages;

public sealed partial class OpenCodePage
{
    private readonly OpenCodeCuaEventFeed _cuaEventFeed = new();
    private readonly OpenCodeCuaDisplayGuard _cuaDisplayGuard = new();
    private readonly SemaphoreSlim _cuaConsentGate = new(1, 1);
    private Microsoft.UI.Dispatching.DispatcherQueue? _cuaDispatcher;
    private OpenCodeCuaPeerManager? _cuaPeerManager;
    private OpenCodeClient? _cuaPeerClient;
    private Task _cuaRetiring = Task.CompletedTask;
    private bool _cuaSubscribed, _cuaStopBusy;

    private void InitializeComputerUse()
    {
        _cuaDispatcher = DispatcherQueue;
        _agentTree.ComputerUseStopRequested += () => _ = StopComputerUseAsync();
        _agentTree.ComputerUseRevokeRememberedRequested += RevokeComputerUseGrant;
        _agentTree.ComputerUseSettingsRequested += ShowSettingsTab;
        Loaded += (_, _) =>
        {
            if (_cuaSubscribed) return;
            _cuaSubscribed = true;
            _homeSettings.Changed += OnComputerUseSettingsChanged;
            OpenCodeCuaAppGrantStore.Shared.RememberedRevoked += OnComputerUseGrantRevoked;
            OpenCodeCuaAppGrantStore.Shared.RememberedChanged += OnComputerUseGrantsChanged;
            EnsureComputerUsePeers();
        };
        Unloaded += (_, _) => UnsubscribeComputerUse();
    }

    private void UnsubscribeComputerUse()
    {
        _cuaDisplayGuard.Update(false, false, immediateRelease: true);
        if (!_cuaSubscribed) return;
        _cuaSubscribed = false;
        _homeSettings.Changed -= OnComputerUseSettingsChanged;
        OpenCodeCuaAppGrantStore.Shared.RememberedRevoked -= OnComputerUseGrantRevoked;
        OpenCodeCuaAppGrantStore.Shared.RememberedChanged -= OnComputerUseGrantsChanged;
    }

    private void OnComputerUseSettingsChanged(object? sender, AppSettingsChangedEventArgs args)
        => _cuaDispatcher?.TryEnqueue(EnsureComputerUsePeers);

    private void OnComputerUseGrantRevoked(object? sender, OpenCodeCuaAppIdentity? app)
        => _cuaDispatcher?.TryEnqueue(() =>
        {
            _cuaPeerManager?.RecallGrants();
            EnsureComputerUsePeers();
        });

    private void OnComputerUseGrantsChanged(object? sender, EventArgs args)
        => _cuaDispatcher?.TryEnqueue(() => { if (_cuaSubscribed) RefreshComputerUseStatus(); });

    private void RevokeComputerUseGrant(OpenCodeCuaAppIdentity app)
    {
        try { OpenCodeCuaAppGrantStore.Shared.Revoke(app); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        { ShowMessage(InfoBarSeverity.Error, "未能撤销应用授权", "无法更新本机应用授权文件。"); }
    }

    private void EnsureComputerUsePeers()
    {
        if (!_pageActive || !SourceReady || _client is not { } client || _source is not { } source)
        { SyncComputerUseDisplayGuard(); return; }
        if (_cuaPeerManager is null || !ReferenceEquals(client, _cuaPeerClient))
        {
            RetireComputerUsePeers();
            _cuaPeerClient = client;
            _cuaPeerManager = new(client, _cuaEventFeed, OpenCodeCuaAppGrantStore.Shared, RequestComputerUseConsentAsync,
                ct => OpenCodeCuaNativeRuntime.StartAsync(new(), ct), source.RevocationToken, _cuaRetiring);
            _cuaPeerManager.StatusChanged += OnComputerUseStatusChanged;
        }
        // Only server-verified roots from the OPEN TAB inventory. Selected subagent inspection is irrelevant.
        var tabs = new List<OpenCodeCuaTab>();
        foreach (var id in _sessionTabs.Keys)
            if (TryGetSessionInfo(id, out var info) && info.ParentId is null && info.Id == id
                && info.Location?.Directory is { Length: > 0 } directory
                && (_sessionTabs[id].Identity is null || _sessionTabs[id].Identity == source.Identity))
                tabs.Add(new(id, directory, null));
            else
                tabs.Add(new(id, null, null)); // Keep the tab identity without granting attach eligibility.
        var settings = _homeSettings.Current ?? new AppSettings();
        _cuaPeerManager.SyncTabs(tabs, settings.OpenCodeCuaEnabled, settings.OpenCodeCuaAllowSystemInput,
            _homeActive ? null : _activeTabSessionId);
        RefreshComputerUseStatus();
    }

    private void OnComputerUseStatusChanged(object? sender, EventArgs args)
        => _cuaDispatcher?.TryEnqueue(RefreshComputerUseStatus);

    private void RefreshComputerUseStatus()
    {
        foreach (var entry in _sessionTabs.Values) ApplySessionTabState(entry);
        SyncComputerUseDisplayGuard();
        RefreshComputerUseSidebar();
    }

    private void RefreshComputerUseSidebar()
    {
        SyncComputerUseDisplayGuard();
        OpenCodeCuaSidebarState? sidebarState = null;
        if (!_homeActive && _activeTabSessionId is { } root)
        {
            var peer = _cuaPeerManager?.GetPeer(root);
            var enabled = _homeSettings.Current?.OpenCodeCuaEnabled == true;
            var stopped = _cuaPeerManager?.IsEmergencyStopped(root) == true;
            var sessionWorking = _sessionTabStates.TryGetValue(root, out var tabState)
                && (tabState.Working == true || tabState.BackgroundChildCount > 0);
            IReadOnlyList<OpenCodeCuaAppIdentity> remembered = enabled || peer is not null || stopped
                ? ReadRememberedComputerUseGrants() : [];
            sidebarState = OpenCodeCuaStatusPresentation.BuildSidebarState(
                enabled, peer is not null, stopped, _cuaStopBusy, peer?.Status, remembered, sessionWorking);
        }
        _agentTree.RenderComputerUse(sidebarState);
    }

    private void SyncComputerUseDisplayGuard(bool immediateRelease = false)
    {
        var settings = _homeSettings.Current ?? new AppSettings();
        var enabled = _pageActive && SourceReady && settings.OpenCodeCuaEnabled && settings.OpenCodeCuaKeepDisplayAwake;
        var active = false;
        if (enabled)
            foreach (var id in _sessionTabs.Keys)
            {
                // Track actual CUA execution only; session grants persist for the tab's lifetime and must not keep
                // the display awake during subsequent non-CUA turns or coding subagents. The 60s cooldown bridges
                // model-thinking pauses between consecutive CUA commands.
                if (OpenCodeCuaStatusPresentation.DesktopControlActive(_cuaPeerManager?.GetPeer(id)?.Status))
                {
                    active = true;
                    break;
                }
            }
        _cuaDisplayGuard.Update(enabled, active, immediateRelease);
    }

    private static IReadOnlyList<OpenCodeCuaAppIdentity> ReadRememberedComputerUseGrants()
    {
        try { return OpenCodeCuaAppGrantStore.Shared.Remembered(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        { return []; }
    }

    private bool IsDesktopControlActive(string sessionId)
        => OpenCodeCuaStatusPresentation.DesktopControlActive(_cuaPeerManager?.GetPeer(sessionId)?.Status);

    private async Task<OpenCodeCuaGrantDecision> RequestComputerUseConsentAsync(string sessionId,
        OpenCodeCuaAppIdentity app, CancellationToken ct)
    {
        var completion = new TaskCompletionSource<OpenCodeCuaGrantDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_cuaDispatcher?.TryEnqueue(async () =>
        {
            try
            {
                await _cuaConsentGate.WaitAsync(ct);
                try
                {
                    if (!_pageActive || !_hostWindowVisible || !SourceReady || !_sessionTabs.ContainsKey(sessionId)
                        || XamlRoot is not { } root || ct.IsCancellationRequested)
                    { completion.TrySetResult(OpenCodeCuaGrantDecision.Deny); return; }
                    var choice = await OpenCodeComputerUseOverlay.ConsentAsync(root, sessionId, app, ct);
                    completion.TrySetResult(choice);
                }
                finally { _cuaConsentGate.Release(); }
            }
            catch (OperationCanceledException) { completion.TrySetCanceled(ct); }
            catch (Exception) { completion.TrySetResult(OpenCodeCuaGrantDecision.Deny); }
        }) != true) return OpenCodeCuaGrantDecision.Deny;
        return await completion.Task.WaitAsync(ct).ConfigureAwait(false);
    }

    private async Task StopComputerUseAsync()
    {
        if (_cuaStopBusy || _homeActive || _activeTabSessionId is not { } sessionId
            || _cuaPeerManager is not { } manager || manager.GetPeer(sessionId) is null) return;
        _cuaStopBusy = true;
        var source = _source;
        var client = _client;
        // Start local cancellation immediately. Server arbitration must never delay local input release.
        try
        {
            var stopping = manager.EmergencyStopAsync(sessionId);
            SyncComputerUseDisplayGuard(immediateRelease: true);
            var interrupt = source is not null && client is not null
                ? InterruptComputerUseAsync(source, client, sessionId) : Task.FromResult("未发送服务端中断。");
            RefreshComputerUseStatus();
            var stopped = await stopping;
            var server = await interrupt;
            if (ReferenceEquals(_source, source) && _activeTabSessionId == sessionId)
                ShowMessage(stopped ? InfoBarSeverity.Informational : InfoBarSeverity.Warning, "桌面操控已急停",
                    (stopped ? "已结束本机连接并清除会话授权。" : "清理或分离未获确认，请检查目标应用。") + server
                    + "不会自动重连；关闭并重新打开此标签以重新授权。");
        }
        catch (Exception)
        { ShowMessage(InfoBarSeverity.Warning, "桌面操控已停止接受操作", "清理结果未获确认，请检查目标应用。"); }
        finally { _cuaStopBusy = false; RefreshComputerUseStatus(); }
    }

    private async Task<string> InterruptComputerUseAsync(OpenCodePageSource source, OpenCodeClient client, string sessionId)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(source.RevocationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var ct = deadline.Token;
        var operationId = Guid.NewGuid();
        OpenCodeInteractionGate.Lease? lease = null;
        var began = false;
        try
        {
            lease = await OpenCodeInteractionGate.Shared.EnterAsync(source.Identity, sessionId, ct);
            if (!lease.CanControlSession()) return "服务端中断受未确认的会话操作保护，未发送。";
            Task<bool>? pending = null;
            source.TryExecute(ct, () =>
            {
                if (!_pageActive || !ReferenceEquals(source, _source) || !ReferenceEquals(client, _client)
                    || !_sessionTabs.ContainsKey(sessionId) || !lease.CanControlSession()) return;
                var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("cua-stop:" + operationId)));
                lease.BeginSessionControl(operationId, SessionControlKind.Interrupt, fingerprint);
                began = true;
                pending = client.InterruptGuardedAsync(sessionId, start => { start(); return true; }, ct);
            });
            if (pending is null) return "未发送服务端中断。";
            var interrupted = await pending;
            source.TryExecute(CancellationToken.None, () => lease.CompleteSessionControl(operationId, NotificationInteractionStatus.Succeeded));
            began = false;
            return interrupted ? "服务端确认已中断。" : "服务端报告当前空闲。";
        }
        catch (OpenCodeSessionControlException ex) when (ex.VerifiedPreEffect)
        {
            if (began && lease is not null)
                source.TryExecute(CancellationToken.None, () => lease.CompleteSessionControl(operationId, NotificationInteractionStatus.Failed));
            began = false;
            return "服务端未接受中断请求。";
        }
        catch (Exception ex) when (ex is OpenCodeException or OperationCanceledException)
        { return "服务端中断结果未知（OutcomeUnknown），没有重试。"; }
        finally
        {
            if (began && lease is not null)
                source.TryExecute(CancellationToken.None, () => lease.CompleteSessionControl(operationId, NotificationInteractionStatus.OutcomeUnknown));
            lease?.Dispose();
        }
    }

    private void RetireComputerUsePeers()
    {
        _cuaDisplayGuard.Update(false, false, immediateRelease: true);
        if (_cuaPeerManager is { } manager)
        {
            manager.StatusChanged -= OnComputerUseStatusChanged;
            _cuaRetiring = ObserveComputerUseDisposalAsync(manager, _cuaRetiring);
        }
        _cuaPeerManager = null;
        _cuaPeerClient = null;
    }

    private static async Task ObserveComputerUseDisposalAsync(OpenCodeCuaPeerManager manager, Task previous)
    {
        try { await manager.DisposeAsync(); await previous; }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"CUA disposal: {ex.GetType().Name}"); }
    }

    partial void OnComputerUseTabsChanged() => EnsureComputerUsePeers();
    partial void OnComputerUseEventStarting() { _cuaEventFeed.SetConnected(false); EnsureComputerUsePeers(); }
    partial void OnComputerUseEventHealth(bool connected) { EnsureComputerUsePeers(); _cuaEventFeed.SetConnected(connected); }
    partial void OnComputerUseControl(OpenCodeEvent item) => _cuaEventFeed.Publish(item);
    partial void OnComputerUseEventStopped()
    {
        _cuaDisplayGuard.Update(false, false, immediateRelease: true);
        _cuaEventFeed.SetConnected(false);
        RetireComputerUsePeers();
        RefreshComputerUseStatus();
    }
}
