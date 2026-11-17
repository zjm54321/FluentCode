using System;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode.Pages;

/// <summary>
/// Sessions named in text: what a session chip asks this page (a title, whether the server has the session) and the
/// one way such a session is opened. A link or a chip only navigates: nothing here creates a session, sends or fills
/// in text, changes the server, or writes to the session list.
/// </summary>
public sealed partial class OpenCodePage
{
    private OpenCodeSessionLinkHost? _sessionLinks;
    private bool _sessionLinkOpening;

    private void InitializeSessionLinks()
    {
        _sessionLinks = new OpenCodeSessionLinkHost(
            () => _pageActive && _source is { IsRevoked: false } ? _client : null,
            KnownSessionTitle, ReadSessionTitleAsync, id => _ = OpenSessionLinkAsync(id));
        _conversationView.SessionLinks = _sessionLinks;
        _queuedPromptsView.SessionLinks = _sessionLinks;
        InitializeSessionLinkMenus();
    }

    /// <summary>The title this page already has for a session ("" when it is untitled); null when it has none.</summary>
    private string? KnownSessionTitle(string sessionId)
    {
        if (_sessionItems.TryGetValue(sessionId, out var listed)) return listed.Title ?? string.Empty;
        if (_treeBinding is { } binding && IsTreeCurrent(binding) && _treeChildren.TryGetValue(sessionId, out var child))
            return child.Title ?? string.Empty;
        // A tab keeps the name it last showed; the placeholder of an untitled session is not a name.
        return _sessionTabs.TryGetValue(sessionId, out var tab) && tab.LastTitle is { Length: > 0 } shown && shown != "未命名会话" ? shown : null;
    }

    /// <summary>
    /// One session by id, for a chip or for opening: null when the server has no such session. The answer goes to the
    /// caller and nowhere else. It is read outside the session list's gate because it never becomes part of that list.
    /// </summary>
    private async Task<OpenCodeSessionInfo?> ReadLinkedSessionAsync(string sessionId)
    {
        if (!_pageActive || _source is not { IsRevoked: false } source || _client is not { } client) throw new OperationCanceledException();
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(source.RevocationToken, _pageCts?.Token ?? CancellationToken.None);
        var ct = operation.Token;
        Task<OpenCodeSessionInfo>? pending = null;
        if (!source.TryExecute(ct, () => pending = client.GetSessionInfoAsync(sessionId, ct)) || pending is null) throw new OperationCanceledException();
        try
        {
            var info = await pending;
            if (!_pageActive || !ReferenceEquals(source, _source) || !ReferenceEquals(client, _client)) throw new OperationCanceledException();
            return info;
        }
        catch (OpenCodeApiException error) when (error.StatusCode == 404) { return null; }
    }

    private async Task<string?> ReadSessionTitleAsync(string sessionId)
        => await ReadLinkedSessionAsync(sessionId) is { } info ? info.Title ?? string.Empty : null;

    /// <summary>
    /// A session link opened through Windows. With the connection ready it opens now; else it waits, as a
    /// notification's session does, until this page is connected, and then opens ahead of the tab saved as selected.
    /// </summary>
    internal void OpenSessionLinkFromWindows(string sessionId)
    {
        if (!OpenCodeSessionLink.IsId(sessionId)) return;
        _sessionLinks?.Hold(sessionId);
        OpenHeldSessionLink();
    }

    private void OpenHeldSessionLink()
    {
        if (_sessionLinks?.TakeHeld() is not { } sessionId) return;
        CancelSavedTabSelection(); // Like a notification's session, the link outranks the saved selection.
        _ = OpenSessionLinkAsync(sessionId);
    }

    /// <summary>
    /// Opens a session named by a chip or by a link from Windows. A root session opens like a click on its row on Home
    /// or on its tab. A subagent's session opens in its root session's tab, with the way back to its parent. A session
    /// this server does not have opens nothing and says so.
    /// </summary>
    private async Task OpenSessionLinkAsync(string sessionId)
    {
        if (!OpenCodeSessionLink.IsId(sessionId) || _sessionLinkOpening || _subagentNavigationBusy || !_pageActive || _draftRecoveryPending) return;
        if (_source is not { IsRevoked: false } source || _client is not { } client)
        {
            ShowMessage(InfoBarSeverity.Informational, "暂时无法打开该会话", "连接尚未就绪。连接恢复后再试一次。");
            return;
        }
        var onScreen = !_homeActive && !_newSessionDraftActive;
        if (onScreen && !_sessionMissing && string.Equals(_selectedSessionId, sessionId, StringComparison.Ordinal)) return;
        var revision = _sourceRevision;
        var generation = _sourceGeneration;
        var page = _pageGeneration;
        var viewed = _sessionGeneration;
        // The connection is the one that was asked, and the user has not gone anywhere else meanwhile: a newer choice
        // of theirs stands.
        bool Current() => _pageActive && page == _pageGeneration && ReferenceEquals(source, _source) && !source.IsRevoked
            && ReferenceEquals(client, _client) && revision == _sourceRevision && generation == _sourceGeneration
            && viewed == _sessionGeneration;
        _sessionLinkOpening = true;
        try
        {
            var root = sessionId;
            OpenCodeSessionInfo? child = null;
            if (!_sessionItems.ContainsKey(sessionId))
            {
                var info = await ReadLinkedSessionAsync(sessionId);
                if (!Current()) return;
                if (info is null)
                {
                    ShowMessage(InfoBarSeverity.Informational, "无法打开会话", OpenCodeSessionLinkHost.MissingText + "。");
                    return;
                }
                if (info.ParentId is not null)
                {
                    child = info;
                    var above = await OpenCodeSessionLinkHost.RootOfAsync(info, ReadLinkedSessionAsync);
                    if (!Current()) return;
                    if (above is null)
                    {
                        ShowMessage(InfoBarSeverity.Warning, "无法打开子会话", "没能确认它属于哪个会话；已保留当前会话。");
                        return;
                    }
                    root = above;
                }
                else if (info.Time?.Archived is not null)
                {
                    ShowMessage(InfoBarSeverity.Informational, "无法打开会话", "这个会话已归档。");
                    return;
                }
            }
            if (!_sessionItems.ContainsKey(root))
            {
                // Outside the loaded page of the list: it enters the list the way a tab's session does.
                var lookup = await LookupTabSessionAsync(root);
                if (!Current()) return;
                if (lookup != OpenCodeSavedSessionLookup.Found || !_sessionItems.ContainsKey(root))
                {
                    if (lookup == OpenCodeSavedSessionLookup.Gone) ShowMessage(InfoBarSeverity.Informational, "无法打开会话", "这个会话已在服务端删除或归档。");
                    else ShowMessage(InfoBarSeverity.Informational, "暂时无法打开该会话", "连接尚未就绪，或请求没有成功。请稍后再试。");
                    return;
                }
            }
            var mirrored = false;
            void MirrorRootTab()
            {
                // Only after the switch has installed the real binding: the tab never names a session that is not shown.
                if (mirrored || !string.Equals(_selectedSessionId, sessionId, StringComparison.Ordinal)) return;
                mirrored = true;
                MirrorSessionSelection(root, userInitiated: true);
            }
            _sessionLinkOpening = false; // From here on it is an ordinary switch, which the user may overtake.
            await SwitchToSessionAsync(sessionId, child is null ? null : CreateVerifiedParentTarget(child, sessionId), MirrorRootTab);
            // A session that was already bound returns before the callback.
            if (!mirrored && _sessionCts is not null && _pageActive && ReferenceEquals(source, _source) && ReferenceEquals(client, _client)) MirrorRootTab();
        }
        catch (OperationCanceledException) { /* The page or the connection went away. */ }
        catch (OpenCodeException)
        {
            if (Current()) ShowMessage(InfoBarSeverity.Informational, "暂时无法打开该会话", "连接尚未就绪，或请求没有成功。请稍后再试。");
        }
        catch (Exception)
        {
            if (Current()) ShowMessage(InfoBarSeverity.Warning, "无法打开会话", "打开时出了问题；已保留当前会话。");
        }
        finally { _sessionLinkOpening = false; }
    }
}
