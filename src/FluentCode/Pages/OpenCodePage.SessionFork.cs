using System;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode.Pages;

public sealed partial class OpenCodePage
{
    private bool _sessionForkPending;
    private const string ForkUnknownMessage = "分叉结果未知，保护已保留；请先检查会话列表，避免重复创建。不会自动重试。";

    /// <summary>Shared message-menu/command-palette entry point. Null before forks the entire session.
    /// The source draft stays in its own slot; optional text seeds only the newly bound empty fork draft.</summary>
    internal async Task ForkCurrentSessionAsync(string? beforeMessageId = null, string? seedDraftText = null)
    {
        if (!DispatcherQueue.HasThreadAccess || !_pageActive || !SourceReady || _homeActive || _newSessionDraftActive
            || _sessionForkPending || _sessionMissing || IsChildComposerSession || HasPendingNativeAction()
            || _selectedSessionId is not { } sessionId || !IsForkSessionId(sessionId)
            || !TryGetSessionInfo(sessionId, out var sourceInfo) || sourceInfo.ParentId is not null
            || _source is not { IsRevoked: false } source || _client is not { } client
            || beforeMessageId is not null && !OpenCodeConversationView.IsForkMessageId(beforeMessageId))
            return;

        var pageGeneration = _pageGeneration;
        var sourceGeneration = _sourceGeneration;
        var revision = _sourceRevision;
        var sessionGeneration = _sessionGeneration;
        bool OwnsSource() => _pageActive && ReferenceEquals(_source, source) && ReferenceEquals(_client, client)
            && _pageGeneration == pageGeneration && _sourceGeneration == sourceGeneration && _sourceRevision == revision;
        bool OwnsOrigin() => OwnsSource() && !_homeActive && _selectedSessionId == sessionId
            && _sessionGeneration == sessionGeneration;

        // Fork creates a different root. Ordinary tab navigation must not turn its known acceptance
        // into an unknown result; source revocation and page unload still cancel this request.
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(source.RevocationToken,
            _pageCts?.Token ?? CancellationToken.None);
        var operationId = Guid.NewGuid();
        var started = false;
        var accepted = false;
        _sessionForkPending = true;
        try
        {
            OpenCodeSessionInfo forked;
            using (var lease = await OpenCodeInteractionGate.Shared.EnterAsync(source.Identity, sessionId, lifetime.Token))
            {
                if (!OwnsOrigin() || !SourceReady || !lease.CanControlSession())
                {
                    if (OwnsOrigin() && !source.IsRevoked)
                    {
                        if (lease.GetSessionControlProtection()?.Kind == SessionControlKind.ForkSession)
                            ShowForkUnknownNotice(source, client, sessionId, pageGeneration, sourceGeneration, revision);
                        else ShowMessage(InfoBarSeverity.Warning, "暂时无法分叉", "请先处理当前会话的待确认操作。");
                    }
                    return;
                }
                bool TryStart(Action send)
                {
                    var invoked = false;
                    source.TryExecute(lifetime.Token, () =>
                    {
                        if (!OwnsOrigin() || !SourceReady || !lease.CanControlSession()) return;
                        lease.BeginSessionControl(operationId, SessionControlKind.ForkSession,
                            OpenCodeOperationRecovery.ForkFingerprint(sessionId, beforeMessageId));
                        started = true;
                        invoked = true;
                        send();
                    });
                    return invoked;
                }
                try
                {
                    forked = await client.ForkSessionGuardedAsync(sessionId, beforeMessageId, TryStart, lifetime.Token);
                    // Revocation or unload after the POST leaves protection retained, even with a late reply.
                    if (!source.TryExecute(lifetime.Token, () =>
                    {
                        if (!OwnsSource()) return;
                        lease.CompleteSessionControl(operationId, NotificationInteractionStatus.Succeeded);
                        accepted = true;
                    }) || !accepted) return;
                }
                catch (Exception error)
                {
                    if (started)
                        source.TryExecute(lifetime.Token, () =>
                        {
                            if (OwnsSource())
                                lease.CompleteSessionControl(operationId,
                                    error is OpenCodeSessionControlException { VerifiedPreEffect: true }
                                        ? NotificationInteractionStatus.Failed : NotificationInteractionStatus.OutcomeUnknown);
                        });
                    if (OwnsOrigin() && !source.IsRevoked)
                    {
                        if (error is OpenCodeSessionControlException { VerifiedPreEffect: true } rejection)
                            ShowMessage(InfoBarSeverity.Warning, "未能分叉", ForkRejectionMessage(rejection));
                        else if (started) ShowForkUnknownNotice(source, client, sessionId, pageGeneration, sourceGeneration, revision);
                    }
                    return;
                }
            } // Release the source lease before navigation/refresh can request another one.

            if (!OwnsSource() || source.IsRevoked) return;
            InsertSessionItemFirst(forked);
            RefreshSessionStateUi();
            RaiseSessionTracked(forked.Id!, OpenCodeSessionTrackReason.Created);
            if (!OwnsOrigin()) return; // A late success registers metadata without stealing the user's new tab.
            await SwitchToSessionAsync(forked.Id!, onBound: () =>
            {
                if (!OwnsSource() || source.IsRevoked || _selectedSessionId != forked.Id) return;
                MirrorSessionSelection(forked.Id!, userInitiated: true);
                if (!string.IsNullOrWhiteSpace(seedDraftText))
                    TryRestoreWithdrawnText(seedDraftText);
            }, directory: forked.Location?.Directory);
            if (OwnsOrigin() && !source.IsRevoked && _selectedSessionId != forked.Id)
                ShowMessage(InfoBarSeverity.Informational, "会话已分叉",
                    "新会话已创建，请从会话列表打开；当前输入尚未完成同步，原会话草稿保持不变。");
        }
        catch (Exception)
        {
            if (OwnsOrigin() && !source.IsRevoked)
                ShowMessage(InfoBarSeverity.Warning, accepted ? "会话已分叉" : started ? "分叉结果未知" : "未开始分叉",
                    accepted ? "新会话已创建，请从会话列表打开；原会话草稿保持不变。"
                        : started ? ForkUnknownMessage : "当前来源或操作状态不允许分叉，请检查连接与待确认操作。");
        }
        finally
        {
            _sessionForkPending = false;
            if (OwnsSource() && !source.IsRevoked) { UpdateComposerButtons(); RefreshComposerView(); }
        }
    }

    private static bool IsForkSessionId(string id)
        => id.Length > 3 && id.StartsWith("ses", StringComparison.Ordinal) && NotificationArgumentCodec.IsValidRequestId(id);

    private static string ForkRejectionMessage(OpenCodeSessionControlException error)
        => error.IsEmptySession ? "当前会话还没有可分叉的消息。" : error.Kind switch
        {
            SessionControlErrorKind.SessionNotFound => "原会话已不存在，请刷新会话列表。",
            SessionControlErrorKind.MessageNotFound => "所选消息已不存在，请刷新会话后重新选择。",
            SessionControlErrorKind.Unauthorized => "连接认证未通过，请检查 OpenCode 连接设置。",
            _ => "服务器拒绝了此次分叉；原会话与草稿保持不变。",
        };

    private void ShowForkUnknownNotice(OpenCodePageSource source, OpenCodeClient client, string sessionId,
        int pageGeneration, int sourceGeneration, long revision)
    {
        bool Current() => _pageActive && !source.IsRevoked && ReferenceEquals(_source, source) && ReferenceEquals(_client, client)
            && _pageGeneration == pageGeneration && _sourceGeneration == sourceGeneration && _sourceRevision == revision
            && _selectedSessionId == sessionId;
        async Task Review(bool release)
        {
            if (!Current()) return;
            using var lifetime = CreateOperationToken(source);
            using var lease = await OpenCodeInteractionGate.Shared.EnterAsync(source.Identity, sessionId, lifetime.Token);
            if (!Current() || lease.GetRetainedOperation() is not { Control.Kind: SessionControlKind.ForkSession } operation) return;
            var review = await OpenCodeOperationRecovery.ReadForExplicitReleaseAsync(lease, client, source.Identity,
                sessionId, operation, lifetime.Token);
            if (!Current()) return;
            if (!release || review.Read is not { } read)
            {
                ShowUnknownOperationRecoveryNotice("分叉结果未知", review.Read is null
                    ? "未能读取会话状态，保护已保留。请检查连接与会话列表，不会自动重试。"
                    : ForkUnknownMessage, () => Review(false), () => Review(true));
                return;
            }
            if (!await ConfirmOperationReleaseAsync("分叉可能已经创建，请先检查会话列表。解除保护不代表分叉失败；再次分叉可能创建重复会话。", lifetime.Token)
                || !Current()) return;
            var released = false;
            source.TryExecute(lifetime.Token, () =>
            {
                if (Current()) released = OpenCodeOperationRecovery.TryReleaseUnknown(lease, read);
            });
            if (released)
            {
                DismissOperationRecoveryNotice();
                ShowMessage(InfoBarSeverity.Informational, "已解除分叉保护", "分叉结果仍未知；请检查会话列表，不会自动重试。");
            }
        }
        ShowUnknownOperationRecoveryNotice("分叉结果未知", ForkUnknownMessage, () => Review(false), () => Review(true));
    }
}
