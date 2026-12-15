using System;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.Notifications;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace FluentCode.Pages;

public sealed partial class OpenCodePage
{
    private string? SessionTabRenameUnavailableReason(SessionTabEntry entry)
    {
        if (entry.RenameDetached || !_sessionTabs.TryGetValue(entry.SessionId, out var current) || !ReferenceEquals(current, entry)
            || !_pageActive || !SourceReady || _source is not { IsRevoked: false } source
            || entry.Identity is { } identity && identity != source.Identity)
            return "当前会话暂不可重命名";
        if (!TryGetSessionInfo(entry.SessionId, out var info) || info.Id != entry.SessionId)
            return "会话元数据尚未加载，暂不可重命名";
        if (info.ParentId is not null) return "子会话暂不支持重命名";
        if (string.IsNullOrWhiteSpace(info.Location?.Directory)) return "当前会话暂不可重命名";
        if (_homeActionOwner is not null || _homeDialog is not null || HasPendingNativeAction()
            || _selectedSessionId == entry.SessionId && _isSending) return "请等待当前操作结束后再重命名";
        if (!OpenCodeInteractionGate.Shared.TryPeekRetainedOperation(source.Identity, entry.SessionId, out var retained))
            return "请等待当前操作结束后再重命名";
        if (retained is not null) return "操作结果尚未确认，请先重新读取会话状态";
        return null;
    }

    private void RequestSessionTabRename(SessionTabEntry entry)
    {
        if (SessionTabRenameUnavailableReason(entry) is not null) return;
        if (!TryGetSessionInfo(entry.SessionId, out var info)) return;
        _ = RunHomeSessionActionAsync(_homeRevision, new(new(_homeRuntimeSource, info.Location!.Directory!), info),
            OpenCodeHomeSessionAction.Rename, entry);
    }

    private void RequestSessionTabArchive(SessionTabEntry entry)
    {
        if (SessionTabRenameUnavailableReason(entry) is not null || !TryGetSessionInfo(entry.SessionId, out var info)) return;
        _ = RunHomeSessionActionAsync(_homeRevision, new(new(_homeRuntimeSource, info.Location!.Directory!), info),
            info.IsArchived ? OpenCodeHomeSessionAction.Unarchive : OpenCodeHomeSessionAction.Archive, entry);
    }

    private void SessionTab_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Tab-header focus only: never consume Terminal, Browser, Composer or tab-content F2.
        if (e.Handled || e.Key != VirtualKey.F2 || sender is not TabViewItem { Tag: string id } item
            || item.XamlRoot is not { } root || !ReferenceEquals(FocusManager.GetFocusedElement(root), item)
            || !_sessionTabs.TryGetValue(id, out var entry) || !ReferenceEquals(entry.Item, item)
            || SessionTabRenameUnavailableReason(entry) is not null) return;
        e.Handled = true;
        RequestSessionTabRename(entry);
    }
}
