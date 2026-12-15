using FluentCode.Pages.OpenCode;
using Microsoft.UI.Xaml;

namespace FluentCode.Pages;

public sealed partial class OpenCodePage
{
    partial void UpdateArchivedSessionBanner()
    {
        if (!DispatcherQueue.HasThreadAccess || ArchivedSessionBar is null) return;
        var shown = _pageActive && SourceReady && !_homeActive && !_newSessionDraftActive && !_sessionMissing
            && _selectedSessionId is { } id && TryGetSessionInfo(id, out var info) && info.IsArchived;
        // Hide child HWNDs before revealing the new overlay; the normal layout pass releases
        // leases for terminals that do not overlap its final bounds.
        if (shown && !ArchivedSessionBar.IsOpen)
            foreach (var (terminal, _) in NoticeTerminals())
                if (!_noticeAirspace.ContainsKey(terminal)) _noticeAirspace[terminal] = terminal.SuppressAirspace(snapshot: true);
        ArchivedSessionBar.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        ArchivedSessionBar.IsOpen = shown;
        UnarchiveSessionButton.IsEnabled = shown && _selectedSessionId is { } selected
            && _sessionTabs.TryGetValue(selected, out var tab) && SessionTabRenameUnavailableReason(tab) is null;
    }

    private void UnarchiveSessionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedSessionId is not { } id || !_sessionTabs.TryGetValue(id, out var tab)
            || !TryGetSessionInfo(id, out var info) || !info.IsArchived || SessionTabRenameUnavailableReason(tab) is not null) return;
        _ = RunHomeSessionActionAsync(_homeRevision, new(new(_homeRuntimeSource, info.Location!.Directory!), info),
            OpenCodeHomeSessionAction.Unarchive, tab);
    }
}
