using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;

namespace FluentCode.Pages;

public sealed partial class OpenCodePage
{
    private OpenCodeRightPanelView? _rightPanelMetadata;
    private OpenCodeInsightsBinding? _rightPanelMetadataOwner;
    private SessionControlState? _rightPanelSessionState;
    private OpenCodeInsightsBinding? _rightPanelDisplayedOwner;

    private void InitializeRightPanelMetadata()
    {
        _rightPanelMetadata = new();
        RightPanelHeaderSlot.Children.Add(_rightPanelMetadata.Header);
        RightPanelDirectorySlot.Children.Add(_rightPanelMetadata.Directory);
        RightPanelFooterSlot.Children.Add(_rightPanelMetadata.Footer);
        // B1 still moves/restores the original button for narrow layouts. In wide
        // mode only its old host is retired; the footer opens the very same Flyout.
        RightConnectionStatusHost.Visibility = Visibility.Collapsed;
        _rightPanelMetadata.Footer.Click += (_, _) => OpenRightPanelConnectionDetails();
        InitializeComposerOverview();
        _rightPanelMetadata.CopyButton.Click += (_, _) => CopyRightPanelSessionId();
        // Reset may publish before the navigation turn installs its next binding.
        // Reconcile after that turn, never start an old-session read inside Reset.
        if (_insights is { } insights) insights.Changed += (_, _) => DispatcherQueue.TryEnqueue(() => RefreshRightPanelMetadata());
        Unloaded += (_, _) =>
        {
            if (IsLoaded) return;
            ClearRightPanelCopyHint();
            RefreshRightPanelMetadata();
        };
        Loaded += (_, _) => RefreshRightPanelMetadata();
        RefreshRightPanelMetadata();
    }

    // Called only after the existing Session.Info boundary read passes its full
    // source/session fence. No extra session requests or subpath-to-cwd guessing.
    partial void OnRightPanelSessionMetadata(SessionControlState state)
    {
        if (!TryCaptureInsightsBinding(out var owner) || owner!.SessionId != state.SessionId) return;
        _rightPanelMetadataOwner = owner;
        _rightPanelSessionState = ProjectSessionControlMetadata(state);
        RefreshRightPanelMetadata();
    }

    private void RefreshRightPanelMetadata()
    {
        WindowContextChanged?.Invoke();
        if (_rightPanelMetadata is not { } view) return;
        var hasSession = _pageActive && SourceReady && !_homeActive && !_newSessionDraftActive && !_sessionMissing
            && SessionLayoutRoot.Visibility == Visibility.Visible && NewSessionHeader.Visibility != Visibility.Visible
            && TryCaptureInsightsBinding(out _);
        OpenCodeInsightsBinding? owner = null;
        if (hasSession) TryCaptureInsightsBinding(out owner);
        if (_rightPanelMetadataOwner != owner)
        {
            _rightPanelMetadataOwner = null;
            _rightPanelSessionState = null;
        }

        OpenCodeSessionInfo? known = null;
        if (owner is not null) _sessionItems.TryGetValue(owner.SessionId, out known);
        var directory = owner is not null && _sessionDirectories.TryGetValue(owner.SessionId, out var liveDirectory)
            ? liveDirectory.Directory : owner is not null && IsSameMessageBinding(owner.SessionId, _messageBinding?.Directory)
            ? _messageBinding!.Directory : known?.Location?.Directory;
        // Attachment ownership must follow the binding immediately, even when a
        // cached transcript gets the first frame before the metadata labels.
        RefreshPersistentPtyScope(owner, directory);
        if (owner is not null && WarmSwitchMetadataPending) return;
        if (_rightPanelDisplayedOwner != owner)
        {
            ClearRightPanelCopyHint();
            _rightPanelDisplayedOwner = owner;
        }
        var session = OpenCodeRightPanelPresentation.Create(hasSession, owner?.SessionId,
            owner is not null && _sessionTitleVersions.ContainsKey(owner.SessionId)
                ? _sessionTitles.GetValueOrDefault(owner.SessionId) : _rightPanelSessionState?.Title ?? known?.Title, directory);
        view.RenderSession(session);
        RightPanelHeaderSlot.Visibility = session is null ? Visibility.Collapsed : Visibility.Visible;
        // Bottom-right card: read-only current directory above the OpenCode version row.
        RightPanelDirectorySlot.Visibility = session is null ? Visibility.Collapsed : Visibility.Visible;
        RefreshRightPanelFooter();
    }

    partial void SetComposerConnectedDot(bool connected);

    private void RefreshRightPanelFooter()
    {
        if (_rightPanelMetadata is not { } view) return;
        var info = CurrentServerInfo();
        var connected = OpenCodeRightPanelPresentation.ShowConnectedDot(_pageActive, SourceReady, _connection == ConnectionState.Connected);
        view.RenderConnection(info.State == OpenCodeInsightState.Loaded ? info.Version : null, connected, info.Product);
        SetComposerConnectedDot(connected);
        RefreshComposerOverviewTip(view.DirectoryText, view.VersionText, connected);
        RightPanelFooterSlot.Visibility = _pageActive && WorkspaceGrid.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
        // Narrow: its contents live in the composer dot's overview flyout, so the drawer card is empty and hidden.
        RightFooterCard.Visibility = _composerOverviewInDot ? Visibility.Collapsed : RightPanelFooterSlot.Visibility;
    }

    private void CopyRightPanelSessionId()
    {
        if (_rightPanelDisplayedOwner is not { } owner || !IsCurrentInsightsBinding(owner)
            || _homeActive || _newSessionDraftActive || _sessionMissing || _rightPanelMetadata is not { } view) return;
        try
        {
            var data = new DataPackage();
            data.SetText(owner.SessionId);
            Clipboard.SetContent(data);
            Motion.ActionFeedback.Success(view.CopyGlyph, view.CopyButton, "已复制会话 ID");
        }
        catch (Exception)
        {
            Motion.ActionFeedback.Failure(view.CopyGlyph, view.CopyButton, "复制失败，请重试");
        }
    }

    private void ClearRightPanelCopyHint()
    {
        if (_rightPanelMetadata is { } view) Motion.ActionFeedback.Reset(view.CopyGlyph);
    }
}
