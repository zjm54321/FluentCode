using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.Appearance;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode.Pages;

public sealed partial class OpenCodePage
{
    private sealed record HomeActionOwner(SessionControlOrigin Origin, OpenCodeClient Client, string Runtime, int SourceGeneration, int PageGeneration, OpenCodeHomeProjectKey Project, string? Title, Guid OperationId)
    {
        public string SessionId => Origin.SessionId;
        public SessionTabEntry? Tab { get; init; }
        public bool IsArchived { get; init; }
    }
    private volatile HomeActionOwner? _homeActionOwner;
    private Task? _homeOperationRecoveryRead;
    private sealed record HomeActionRoot(string Directory, string? Title, bool IsArchived);
    private volatile ImmutableDictionary<string, HomeActionRoot> _homeActionRoots = ImmutableDictionary<string, HomeActionRoot>.Empty;

    internal bool IsSessionPinned(string? sessionId)
        => OpenCodePinnedSessions.IsPinned(_homeSettings.Current, _source?.Identity, sessionId);

    /// <summary>Shared Home/tab/palette action. Local atomic settings update only; no server mutation or gate.</summary>
    internal async Task TogglePinSessionAsync(string sessionId)
    {
        if (!_pageActive || !SourceReady || _source is not { } source
            || !OpenCodePinnedSessions.ValidSessionId(sessionId)
            || !TryGetSessionInfo(sessionId, out var info) || info.Id != sessionId || info.ParentId is not null) return;
        var endpoint = source.Identity; // Same stable endpoint key as saved tabs, not the volatile Home runtime.
        var generation = _pageGeneration;
        try
        {
            await _homeSettings.UpdateAsync(settings => OpenCodePinnedSessions.Toggle(settings, endpoint, sessionId));
        }
        catch (FluentCode.Services.Configuration.SettingsChangeNotificationException)
        {
            // The settings write succeeded; a failed observer must not turn it into a retry/toggle.
        }
        catch (Exception)
        {
            if (_pageActive && ReferenceEquals(_source, source) && generation == _pageGeneration)
            {
                _homeMessage = "固定状态未能保存，请检查本地设置后重试。";
                if (!_homeActive) ShowMessage(InfoBarSeverity.Warning, "固定状态未能保存", _homeMessage);
                QueueHomeProjection();
            }
            return;
        }
        if (!_pageActive || !ReferenceEquals(_source, source) || generation != _pageGeneration) return;
        if (_homeMessage == "固定状态未能保存，请检查本地设置后重试。") _homeMessage = null;
        foreach (var tab in _sessionTabs.Values) ApplySessionTabState(tab);
        RefreshHomeProjection();
    }

    private void CaptureHomeActionRoots()
    {
        var roots = ImmutableDictionary.CreateBuilder<string, HomeActionRoot>(StringComparer.Ordinal);
        foreach (var pair in _sessionItems.Concat(_archivedSessionItems))
            if (pair.Value is { } info && info.Id == pair.Key && info.ParentId is null
                && info.Location?.Directory is { } directory) roots[pair.Key] = new(directory, info.Title, info.IsArchived);
        _homeActionRoots = roots.ToImmutable();
    }

    private bool CanRequestHomeSessionAction(long revision, OpenCodeHomeSession session, OpenCodeHomeSessionAction action)
        => HomeSessionActionTargetCurrent(revision, session.Project, session.Info.Id)
        && (action is OpenCodeHomeSessionAction.CopyId or OpenCodeHomeSessionAction.CopyLink or OpenCodeHomeSessionAction.TogglePin
            || action is OpenCodeHomeSessionAction.Delete or OpenCodeHomeSessionAction.Rename or OpenCodeHomeSessionAction.Archive or OpenCodeHomeSessionAction.Unarchive
            && (action != OpenCodeHomeSessionAction.Archive || !session.Info.IsArchived)
            && (action != OpenCodeHomeSessionAction.Unarchive || session.Info.IsArchived)
            && _homeActionOwner is null && _homeDialog is null && !HasPendingNativeAction());

    // Used under Source.TryExecute/on coordinator workers: immutable identity and page fields only.
    // Does not depend on native selection, a composer ticket, or cosmetic Home projection revisions.
    private bool OwnsHomeAction(HomeActionOwner owner, SessionControlOrigin origin)
        => ReferenceEquals(_homeActionOwner, owner) && ReferenceEquals(owner.Origin, origin)
        && (owner.Tab is null || !owner.Tab.RenameDetached)
        && _pageActive && ReferenceEquals(_source, origin.Source) && ReferenceEquals(_client, owner.Client)
        && _sourceRevision == origin.Revision && _sourceGeneration == owner.SourceGeneration
        && _pageGeneration == owner.PageGeneration && _homeRuntimeSource == owner.Runtime;

    // UI-thread check against the latest accepted actual root metadata after the dialog await.
    private bool HomeActionRootCurrent(HomeActionOwner owner)
        => OwnsHomeAction(owner, owner.Origin)
        && (owner.Tab is null ? HomeSessionActionTargetCurrent(_homeRevision, owner.Project, owner.SessionId)
            : SourceReady && _sessionTabs.TryGetValue(owner.SessionId, out var tab) && ReferenceEquals(tab, owner.Tab))
        && TryGetSessionInfo(owner.SessionId, out var info)
        && info.Id == owner.SessionId && info.ParentId is null && info.Location?.Directory == owner.Project.Directory
        && info.IsArchived == owner.IsArchived && info.Title == owner.Title;

    private bool CanStartHomeAction(HomeActionOwner owner, SessionControlOrigin origin)
        => OwnsHomeAction(owner, origin) && (owner.Tab is not null || _homeActive) && !(_selectedSessionId == owner.SessionId && _isSending)
        && _homeActionRoots.TryGetValue(owner.SessionId, out var root) && root.Directory == owner.Project.Directory
        && root.Title == owner.Title && root.IsArchived == owner.IsArchived;

    private async Task RunHomeSessionActionAsync(long revision, OpenCodeHomeSession session, OpenCodeHomeSessionAction action, SessionTabEntry? tab = null)
    {
        if (action == OpenCodeHomeSessionAction.TogglePin)
        {
            if (CanRequestHomeSessionAction(revision, session, action) && session.Info.Id is { } pinId)
                await TogglePinSessionAsync(pinId);
            return;
        }
        if (action is OpenCodeHomeSessionAction.CopyId or OpenCodeHomeSessionAction.CopyLink)
        {
            CopyHomeSessionId(revision, session.Project, session.Info.Id, action);
            return;
        }
        if ((tab is null ? !CanRequestHomeSessionAction(revision, session, action)
            : action is not (OpenCodeHomeSessionAction.Rename or OpenCodeHomeSessionAction.Archive or OpenCodeHomeSessionAction.Unarchive or OpenCodeHomeSessionAction.Delete)
                || SessionTabRenameUnavailableReason(tab) is not null)
            || session.Info.Id is not { } id
            || _source is not { } source || _client is not { } client || _homeCancellation is null) return;
        // Capture current accepted metadata, not an old flyout DTO.
        if (!TryGetSessionInfo(id, out var root)) return;
        var origin = new SessionControlOrigin(source, _sourceRevision, id, 0)
        {
            LocalSubmissionInProgress = _selectedSessionId == id && _isSending,
            PreviouslyKnownUnresolvedChildSessionIds = _selectedSessionId == id ? _historyUnresolvedChildren : ImmutableArray<string>.Empty,
        };
        var owner = new HomeActionOwner(origin, client, _homeRuntimeSource, _sourceGeneration, _pageGeneration,
            session.Project, root.Title, Guid.NewGuid()) { Tab = tab, IsArchived = root.IsArchived };
        _homeActionOwner = owner;
        UpdateArchivedSessionBanner();
        CaptureHomeActionRoots();
        var ct = _homeCancellation.Token;
        try
        {
            var title = await ConfirmHomeSessionActionAsync(owner, action);
            if (title is null || !HomeActionRootCurrent(owner)) return;
            var kind = action switch
            {
                OpenCodeHomeSessionAction.Delete => SessionControlKind.DeleteRoot,
                OpenCodeHomeSessionAction.Archive => SessionControlKind.ArchiveRoot,
                OpenCodeHomeSessionAction.Unarchive => SessionControlKind.UnarchiveRoot,
                _ => SessionControlKind.RenameRoot,
            };
            var request = new SessionControlRequest(kind, Directory: owner.Project.Directory, ExpectedTitle: owner.Title,
                NewTitle: kind == SessionControlKind.RenameRoot ? title : null);
            // Root management neither reads nor restores the composer draft. This is the exact action
            // capability fingerprint, not a fabricated selected-session/composer ticket.
            var draft = new SessionControlDraft(SessionControlJson.Hash(new { owner.OperationId, id, request }), true);
            bool CanStart(SessionControlOrigin o) => CanStartHomeAction(owner, o);
            var preview = await _sessionControls.PreviewAsync(origin, request, draft, CanStart, ct);
            if (!HomeActionRootCurrent(owner)) return;
            if (preview.Preview is not { } ready)
            {
                SetHomeActionStatus(owner, preview.Status);
                return;
            }
            var result = await _sessionControls.ConfirmAsync(ready, owner.OperationId, draft, CanStart,
                o => OwnsHomeAction(owner, o), ct);
            if (!OwnsHomeAction(owner, origin) || source.IsRevoked) return;
            if (result.AcceptanceKnown) ApplyHomeAcceptedOperation(owner, kind, title);
            if (result.Recovery is { } recovery) ShowHomeOperationRecovery(owner, recovery);
            else SetHomeActionStatus(owner, result.Status, result.Error);
            if (result.AcceptanceKnown || result.MutationStarted && result.Status is SessionControlStatus.OutcomeUnknown or SessionControlStatus.NotObserved)
                await RefreshHomeActionMetadataAsync(owner, ct, result.ProtectionRetained); // Presentation read only; never replay or settle a protection.
            if (result.AcceptanceKnown && kind == SessionControlKind.RenameRoot && _homeActive && OwnsHomeAction(owner, origin))
                _homeView.ShowRenameSuccess(owner.SessionId);
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (OwnsHomeAction(owner, origin) && !source.IsRevoked)
            {
                _homeMessage = "操作未完成；未自动重试，草稿与已有保护保持不变。请刷新会话列表。";
                if (!_homeActive) ShowMessage(InfoBarSeverity.Warning, "会话操作未完成", owner.SessionId + Environment.NewLine + _homeMessage);
                QueueHomeProjection();
            }
        }
        finally
        {
            if (ReferenceEquals(_homeActionOwner, owner))
            {
                _homeActionOwner = null;
                UpdateArchivedSessionBanner();
                QueueHomeProjection();
                UpdateComposerButtons();
                RefreshComposerView();
            }
        }
    }

    private bool OwnsHomeOperationRecovery(HomeActionOwner owner)
        => _pageActive && !owner.Origin.Source.IsRevoked && ReferenceEquals(_source, owner.Origin.Source)
        && ReferenceEquals(_client, owner.Client) && _sourceRevision == owner.Origin.Revision && _sourceGeneration == owner.SourceGeneration
        && _pageGeneration == owner.PageGeneration && _homeRuntimeSource == owner.Runtime;

    private void ApplyHomeAcceptedOperation(HomeActionOwner owner, SessionControlKind kind, string? title = null)
    {
        if (kind == SessionControlKind.DeleteRoot) InvalidateDeletedHomeSession(owner);
        if (kind is SessionControlKind.ArchiveRoot or SessionControlKind.UnarchiveRoot)
        {
            var archived = kind == SessionControlKind.ArchiveRoot;
            if (archived) _homeArchivedSessions.Add(owner.SessionId);
            else _homeArchivedSessions.Remove(owner.SessionId);
            ApplySessionArchiveEvent(owner.SessionId, archived);
            MarkHomeMetadataDirty(owner.SessionId);
            if (archived && _sessionTabs.TryGetValue(owner.SessionId, out var open))
            {
                var active = _activeTabSessionId == owner.SessionId;
                RemoveSessionTab(open);
                if (active) { DeselectSessionForNewTab(); ShowHomePage(); }
            }
            QueueHomeProjection();
        }
        if (kind == SessionControlKind.RenameRoot && title is not null)
        {
            ApplySessionTitleChange(owner.SessionId, title, fromLocalMutation: true);
        }
    }

    private void ShowHomeOperationRecovery(HomeActionOwner owner, OpenCodeOperationRecoveryResult result)
    {
        if (!OwnsHomeAction(owner, owner.Origin) || result.Status == OpenCodeOperationRecoveryStatus.NotApplicable) return;
        var (title, body) = OpenCodeOperationRecoveryCopy.Notice(result);
        body = owner.SessionId + Environment.NewLine + body; // A background tab's notice must identify its target.
        _homeMessage = title + Environment.NewLine + body;
        if (result.ProtectionRetained)
            ShowOperationRecoveryNotice(title, body, () => _homeOperationRecoveryRead is { IsCompleted: false } running
                ? running : _homeOperationRecoveryRead = RereadHomeSessionOperationAsync(owner, result.Operation));
        else
        {
            DismissOperationRecoveryNotice();
            ShowMessage(result.Status == OpenCodeOperationRecoveryStatus.Matched ? InfoBarSeverity.Success : InfoBarSeverity.Warning, title, body);
        }
        QueueHomeProjection();
    }

    private async Task RereadHomeSessionOperationAsync(HomeActionOwner owner, RetainedSessionOperation operation)
    {
        if (!OwnsHomeOperationRecovery(owner) || _homeActionOwner is not null || HasPendingNativeAction()) return;
        _homeActionOwner = owner; // Read-only ownership, never initiation of the old mutation.
        try
        {
            var result = await _sessionControls.SettleRetainedControlAsync(owner.Origin, operation, _ => OwnsHomeAction(owner, owner.Origin));
            if (result is null || !OwnsHomeAction(owner, owner.Origin)) return;
            if (result.Status == OpenCodeOperationRecoveryStatus.Matched) ApplyHomeAcceptedOperation(owner, operation.Control!.Kind, result.State?.Title);
            ShowHomeOperationRecovery(owner, result);
            if (!result.ProtectionRetained)
            {
                await RefreshHomeActionMetadataAsync(owner, owner.Origin.Source.RevocationToken);
                if (result.Status == OpenCodeOperationRecoveryStatus.Matched && operation.Control!.Kind == SessionControlKind.RenameRoot
                    && _homeActive && OwnsHomeAction(owner, owner.Origin)) _homeView.ShowRenameSuccess(owner.SessionId);
            }
        }
        finally
        {
            if (ReferenceEquals(_homeActionOwner, owner))
            {
                _homeActionOwner = null;
                UpdateArchivedSessionBanner();
                QueueHomeProjection();
                UpdateComposerButtons();
                RefreshComposerView();
            }
        }
    }

    private async Task<string?> ConfirmHomeSessionActionAsync(HomeActionOwner owner, OpenCodeHomeSessionAction action)
    {
        if (XamlRoot is null || _homeDialog is not null || !HomeActionRootCurrent(owner)) return null;
        var rename = action == OpenCodeHomeSessionAction.Rename;
        var archive = action == OpenCodeHomeSessionAction.Archive;
        var unarchive = action == OpenCodeHomeSessionAction.Unarchive;
        var input = new TextBox { Text = owner.Title ?? "", AcceptsReturn = false };
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(new TextBlock { Text = (owner.Title ?? "（未命名会话）") + Environment.NewLine + owner.SessionId,
            TextWrapping = TextWrapping.Wrap });
        if (rename) body.Children.Add(input);
        else body.Children.Add(new TextBlock { Text = unarchive ? "取消归档后此会话回到活动会话列表；会话内容保持不变。"
            : archive ? "归档后此会话移到主页的“已归档”中，打开的标签将关闭；会话内容不会被删除。"
            : "这将永久删除此会话及其所有子会话，无法撤销。", TextWrapping = TextWrapping.Wrap });
        var dialog = ThemeResources.CreateDialog(XamlRoot);
        dialog.Title = rename ? "修改会话名称" : unarchive ? "取消归档此会话？" : archive ? "归档此会话？" : "删除此会话及子会话？";
        dialog.Content = body;
        dialog.PrimaryButtonText = rename ? "保存名称" : unarchive ? "取消归档" : archive ? "归档" : "永久删除";
        dialog.CloseButtonText = "取消";
        dialog.DefaultButton = rename ? ContentDialogButton.Primary : ContentDialogButton.None;
        dialog.Style = OpenCodeInteractionUi.TryStyle("DefaultContentDialogStyle");
        dialog.IsPrimaryButtonEnabled = !rename || !string.IsNullOrWhiteSpace(input.Text);
        input.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(input.Text);
        if (rename) dialog.Opened += (_, _) => { input.Focus(FocusState.Programmatic); input.SelectAll(); };
        _homeDialog = dialog;
        try
        {
            using var airspace = NativeUiAirspace.Begin(XamlRoot?.Content);
            return await dialog.ShowAsync() == ContentDialogResult.Primary && HomeActionRootCurrent(owner)
                ? rename ? input.Text : owner.SessionId : null;
        }
        finally { if (ReferenceEquals(_homeDialog, dialog)) _homeDialog = null; }
    }

    private void SetHomeActionStatus(HomeActionOwner owner, SessionControlStatus status, SessionControlErrorKind? error = null)
    {
        if (!OwnsHomeAction(owner, owner.Origin) || owner.Origin.Source.IsRevoked) return;
        _homeMessage = status switch
        {
            SessionControlStatus.Accepted => null, // Row exit or name/check feedback owns successful actions.
            SessionControlStatus.OutcomeUnknown => "操作结果未知，保护已保留；不会自动重试。仅刷新会话元数据，请先核对服务端状态。",
            SessionControlStatus.DefinitivelyRejected => error switch
            {
                SessionControlErrorKind.Unauthorized => "服务器拒绝认证；请检查 OpenCode 连接凭据后重新操作。",
                SessionControlErrorKind.SessionNotFound => "会话已不存在；请重新打开主页以刷新列表。",
                SessionControlErrorKind.LocationNotFound => "服务端会话目录不可用；请恢复该目录后重新操作。",
                SessionControlErrorKind.InvalidRequest => "服务器拒绝了请求参数；请检查会话目标或新名称后重新确认。",
                _ => "服务器明确拒绝了操作；未更改草稿。",
            },
            SessionControlStatus.ConfirmationRequired => "会话目标或状态已变化；未执行，请重新打开菜单并确认。",
            _ => "当前执行、排队、权限或保护状态不允许操作；未执行。",
        };
        if (!_homeActive && _homeMessage is { } message)
            ShowMessage(InfoBarSeverity.Warning, "会话操作未完成", owner.SessionId + Environment.NewLine + message);
        QueueHomeProjection();
    }

    private void InvalidateDeletedHomeSession(HomeActionOwner owner)
    {
        if (!OwnsHomeAction(owner, owner.Origin)) return;
        // Reuse normal tab removal and binding/history/ACK invalidation. Never select another row,
        // discard the sole composer draft, or open user history as a context-action side effect.
        if (_sessionTabs.TryGetValue(owner.SessionId, out var tab)) RemoveSessionTab(tab);
        _sessionTitles.Remove(owner.SessionId);
        _lastIdleBySession.Remove(owner.SessionId);
        _workingSessions.Remove(owner.SessionId);
        if (_activeTabSessionId == owner.SessionId) _activeTabSessionId = null;
        if (_selectedSessionId == owner.SessionId || _sessionReturnContext is { } context
            && context.TargetSessionId == owner.SessionId && IsSessionReturnContextCurrent(context))
        {
            DeselectSessionForNewTab();
            BindComposer(); // Normal null binding retains the existing controller-owned draft.
        }
    }

    private async Task RefreshHomeActionMetadataAsync(HomeActionOwner owner, CancellationToken ct, bool retainRecoveryNotice = false)
    {
        var epoch = _sessionListEpoch;
        Task<OpenCodeSessionsResponse>? pending = null;
        try
        {
            using var flight = await EnterSessionCatalogReadAsync(owner.Client, ct);
            if (flight is null || !OwnsHomeAction(owner, owner.Origin)) return;
            epoch = BeginSessionRefresh();
            owner.Origin.Source.TryExecute(ct, () =>
            {
                if (OwnsHomeAction(owner, owner.Origin)) pending = ReadLoadedSessionDepthAsync(owner.Client, ct);
            });
            if (pending is null) return;
            var response = await pending;
            if (!OwnsHomeAction(owner, owner.Origin) || owner.Origin.Source.IsRevoked || epoch != _sessionListEpoch) return;
            _ = RebuildSessionList(response.Data ?? new List<OpenCodeSessionInfo>()); // Metadata only; deliberately never SwitchToSessionAsync.
            AcceptHomeCatalogRefresh();
            RestartSessionPagination((response.Data?.Count ?? 0) > 0 ? response.Cursor?.Next : null);
            _homeSessionsMessage = null;
            RefreshSessionStateUi();
            QueueHomeProjection();
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (OwnsHomeAction(owner, owner.Origin) && !owner.Origin.Source.IsRevoked && epoch == _sessionListEpoch)
            {
                // A secondary metadata failure must not replace the retained operation's visible reread action.
                if (!retainRecoveryNotice)
                {
                    _homeSessionsMessage = "操作后的列表暂未更新；稍后自动读取。不会重试写操作，已有保护保持不变。";
                    if (!_homeActive) ShowMessage(InfoBarSeverity.Warning, "会话列表暂未更新", owner.SessionId + Environment.NewLine + _homeSessionsMessage);
                }
                RequestHomeCatchUp(); // Only metadata is retried; the accepted/unknown mutation is never replayed.
                QueueHomeProjection();
            }
        }
    }
}
