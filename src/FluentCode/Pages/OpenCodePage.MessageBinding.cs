using System;
using System.Collections.Generic;
using System.Linq;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;

namespace FluentCode.Pages;

public sealed partial class OpenCodePage
{
    // Page-owned visual windows, not execution/permission/ACK state. Lists change owners, not copies.
    // Kept for every session that has a tab plus the three other sessions shown last. Sizes are in the unit of
    // OpenCodeConversationView.EstimateMessageBytes. Measured (tests/opencode-session-return, KeptWindowMemory):
    // a kept window holds 2.1 to 2.6 times its estimate in managed memory, so the total stays below 150 MB.
    private const int RetainedRecentWindows = 3;
    private const int RetainedMessageRows = 600;
    private const long RetainedMessageBytes = 12 * 1024 * 1024;
    private const long RetainedTotalBytes = 48 * 1024 * 1024;
    private sealed record MessageBinding(OpenCodePageSource Source, long Revision, int SourceGeneration,
        int PageGeneration, OpenCodeClient Client, string SessionId, string? Directory);
    private sealed record MessageWindow(MessageBinding Binding, List<OpenCodeMessage> Older,
        List<OpenCodeMessage> Latest, string? Next, MessagePaginationChainState Chain,
        HashSet<string> Used, bool Warning, bool Gap, long Bytes, bool Tail = false,
        Dictionary<string, double>? Heights = null);
    private readonly List<MessageWindow> _retainedMessageWindows = new();
    // The kept window on screen until the first refresh of this binding answers. While it is set nothing else
    // may change the two buffers, so leaving early can put the same window back.
    private MessageWindow? _messageWindowPreview;
    /// <summary>The session a background read is in flight for (OpenCodePage.MessagePrefetch.cs); opening it clears the mark.</summary>
    private string? _messagePrefetchSession;
    private MessageBinding? _messageBinding;
    partial void ParkConversationView();
    partial void RestoreConversationView(MessageWindow window, ref bool hit);
    partial void DeferWarmSwitchMetadata();
    partial void PruneConversationViews();
    partial void ClearRetainedConversationViews();
    private bool _messageWindowAccepted;
    private bool _firstMessagesLoading;
    private bool _messagesResponseEmpty;
    private string? _messagesLoadError;
    /// <summary>The loading text of a switch waits this long; a load that answers sooner never shows it.</summary>
    private static readonly TimeSpan MessagesLoadingTextDelay = TimeSpan.FromMilliseconds(200);
    private long _messagesLoadingSince;
    private string? MessagesLoadingText()
        => System.Diagnostics.Stopwatch.GetElapsedTime(_messagesLoadingSince) >= MessagesLoadingTextDelay ? "正在加载消息…" : null;
    partial void OnMessagesLoadingStarted();
    internal long MessageWindowSerializationCount { get; private set; }
    private long _messageWindowEstimatedBytes;

    private sealed class MessageRefreshOwner
    {
        internal MessageHistoryRead Read;
        internal MessageRefreshOwner(MessageHistoryRead read) => Read = read;
    }
    private MessageRefreshOwner? _messageRefreshOwner;

    private bool OwnsMessageRefresh(MessageRefreshOwner owner)
        => ReferenceEquals(_messageRefreshOwner, owner) && IsCurrentMessageHistoryRead(owner.Read);

    private void RevokeMessageRefresh()
    {
        _messageRefreshOwner = null;
        _isRefreshing = false;
        _refreshQueued = _refreshQueuedInitial = _refreshQueuedForceFollow = _refreshQueuedExplicit = false;
    }

    private void ResetHistoryWithinRefresh(string? boundary, bool keepChildEvidence = true)
    {
        var owner = _messageRefreshOwner;
        var queued = (_refreshQueued, _refreshQueuedInitial, _refreshQueuedForceFollow, _refreshQueuedExplicit);
        if (!keepChildEvidence) _historyUnresolvedChildren = System.Collections.Immutable.ImmutableArray<string>.Empty;
        ResetAcceptedHistoryProjection(boundary);
        // A synchronous authoritative correction changes this read's epoch, not its refresh owner.
        _messageRefreshOwner = owner;
        _isRefreshing = owner is not null;
        (_refreshQueued, _refreshQueuedInitial, _refreshQueuedForceFollow, _refreshQueuedExplicit) = queued;
    }

    private string? KnownSessionDirectory(string sessionId)
    {
        var directory = TryGetSessionInfo(sessionId, out var info)
            ? info.Location?.Directory : null;
        ProjectLiveSessionDirectory(sessionId, ref directory);
        return string.IsNullOrWhiteSpace(directory) ? null : directory;
    }

    partial void ProjectLiveSessionDirectory(string sessionId, ref string? directory);

    private bool IsSameMessageBinding(string sessionId, string? directory)
        => directory is not null && _messageBinding is { } binding && binding.Directory == directory
        && binding.SessionId == sessionId && ReferenceEquals(binding.Source, _source)
        && binding.Source is { IsRevoked: false } && binding.Revision == _sourceRevision
        && binding.SourceGeneration == _sourceGeneration && binding.PageGeneration == _pageGeneration
        && ReferenceEquals(binding.Client, _client);

    private void BeginSessionMessageBinding(string sessionId, string? directory)
    {
        ProjectLiveSessionDirectory(sessionId, ref directory);
        if (_messagePrefetchSession == sessionId) _messagePrefetchSession = null; // This switch reads newer rows itself.
        RetainMessageWindow();
        ParkConversationView();
        _messageBinding = null; // Reset must not evict the outgoing transferred window.
        _olderMessages = new();
        _latestMessages = new();
        _messageWindowEstimatedBytes = 0;
        _conversationView.ClearMessages();
        ResetMessagePaginationState();
        if (_source is { IsRevoked: false } source && _client is { } client)
            _messageBinding = new(source, _sourceRevision, _sourceGeneration, _pageGeneration, client, sessionId, directory);
        _firstMessagesLoading = true; // Before any observable binding callback / empty-state update.
        _messagesLoadingSince = System.Diagnostics.Stopwatch.GetTimestamp();
        OnMessagesLoadingStarted();
        RestoreMessageWindow();
        UpdateEmptyState();
    }

    private void ResumeMessageBinding()
    {
        // Same source/client only (the caller already ran ApplyCurrentSource). Rebase visual
        // ownership without clearing/reapplying rows or resetting the native ScrollViewer.
        if (_messageBinding is { } binding)
            _messageBinding = binding with { PageGeneration = _pageGeneration };
        for (var i = 0; i < _retainedMessageWindows.Count; i++)
        {
            var window = _retainedMessageWindows[i];
            _retainedMessageWindows[i] = window with { Binding = window.Binding with { PageGeneration = _pageGeneration } };
        }
    }

    private void RetainMessageWindow()
    {
        var preview = _messageWindowPreview;
        _messageWindowPreview = null;
        if (_messageBinding is not { Directory: not null } binding || binding.Source.IsRevoked) return;
        MessageWindow? window;
        if (preview is not null) window = preview with { Binding = binding }; // Left before its refresh answered.
        else
        {
            if (!_messageWindowAccepted || !_messageHistoryBoundaryKnown || _messageHistoryNeedsState
                || _messageRevertBoundary is not null || _messageHistoryWorkflowOwner is not null
                || _latestMessages.Count == 0) return;
            // Acceptance maintains this estimate. Switching transfers buffers without serializing them.
            window = new(binding, _olderMessages, _latestMessages, _messageNextCursor, _messageChainState,
                new(_messageUsedCursors, StringComparer.Ordinal), _messageCursorWarningShown, _messageHistoryGap, _messageWindowEstimatedBytes);
            if (window.Bytes > RetainedMessageBytes || _olderMessages.Count + _latestMessages.Count > RetainedMessageRows)
                window = TailOfMessageWindow(window);
        }
        _retainedMessageWindows.RemoveAll(slot => slot.Binding == binding);
        if (window is not null)
        {
            var keys = window.Older.Concat(window.Latest).Select(message => message.Id).ToHashSet(StringComparer.Ordinal);
            var heights = _conversationView.CaptureMeasuredHeights();
            foreach (var key in heights.Keys.ToArray()) if (!keys.Contains(key)) heights.Remove(key);
            _retainedMessageWindows.Add(window with { Heights = heights });
        }
        TrimMessageWindows();
    }

    /// <summary>A contiguous newest tail within the unchanged per-session budget; never skip an oversized newest row.</summary>
    private MessageWindow? TailOfMessageWindow(MessageWindow window)
    {
        long bytes = 0;
        if (window.Tail) return null; // Total-budget trimming must make progress.
        var start = window.Latest.Count;
        while (start > 0 && window.Latest.Count - start < RetainedMessageRows)
        {
            var message = window.Latest[start - 1];
            if (message?.Id is not { Length: > 0 }) break;
            var size = _conversationView.EstimateMessageBytes(message);
            if (size > RetainedMessageBytes - bytes) break;
            bytes += size;
            start--;
        }
        if (start == window.Latest.Count) return null;
        var latest = start == 0 ? window.Latest : window.Latest.GetRange(start, window.Latest.Count - start);
        return window with { Older = new(), Latest = latest, Next = null, Chain = MessagePaginationChainState.None,
                Used = new(StringComparer.Ordinal), Warning = false, Gap = false, Bytes = bytes, Tail = true };
    }

    /// <summary>
    /// Keeps the windows of tab sessions and of the three other sessions shown last, within the total size.
    /// The list is ordered by last use and the window just left is last, so it is the last one to give way.
    /// </summary>
    private void TrimMessageWindows()
    {
        bool Tab(MessageWindow slot) => _sessionTabs.ContainsKey(slot.Binding.SessionId);
        var recent = 0;
        for (var i = _retainedMessageWindows.Count - 1; i >= 0; i--)
            if (!Tab(_retainedMessageWindows[i]) && ++recent > RetainedRecentWindows) _retainedMessageWindows.RemoveAt(i);
        while (_retainedMessageWindows.Sum(slot => slot.Bytes) > RetainedTotalBytes)
        {
            // Other sessions shrink to their newest page, then go; after them tab sessions shrink, then go.
            var index = _retainedMessageWindows.FindIndex(slot => !Tab(slot) && !slot.Tail);
            if (index < 0) index = _retainedMessageWindows.FindIndex(slot => !Tab(slot));
            if (index < 0) index = Math.Max(0, _retainedMessageWindows.FindIndex(slot => !slot.Tail));
            if (TailOfMessageWindow(_retainedMessageWindows[index]) is { } tail) _retainedMessageWindows[index] = tail;
            else _retainedMessageWindows.RemoveAt(index);
        }
        PruneConversationViews();
    }

    private void UpdateMessageWindowBudget()
    {
        _messageWindowEstimatedBytes = 0;
        if (_olderMessages.Count + _latestMessages.Count > RetainedMessageRows)
        {
            _messageWindowEstimatedBytes = RetainedMessageBytes + 1;
            return;
        }
        foreach (var message in _olderMessages.Concat(_latestMessages))
        {
            if (message?.Id is not { Length: > 0 })
            {
                _messageWindowEstimatedBytes = RetainedMessageBytes + 1;
                return; // Invalid authoritative rows cannot become a retained visual window.
            }
            _messageWindowEstimatedBytes += _conversationView.EstimateMessageBytes(message);
            if (_messageWindowEstimatedBytes > RetainedMessageBytes) return;
        }
    }

    private void UpdateMessageWindowBudget(OpenCodeMessage previous, OpenCodeMessage accepted)
    {
        if (_messageWindowEstimatedBytes > RetainedMessageBytes) UpdateMessageWindowBudget();
        else _messageWindowEstimatedBytes += _conversationView.EstimateMessageBytes(accepted)
            - _conversationView.EstimateMessageBytes(previous);
    }

    private void RestoreMessageWindow()
    {
        _retainedMessageWindows.RemoveAll(slot => slot.Binding.Source.IsRevoked
            || !ReferenceEquals(slot.Binding.Source, _source) || slot.Binding.Revision != _sourceRevision
            || slot.Binding.SourceGeneration != _sourceGeneration || slot.Binding.PageGeneration != _pageGeneration
            || !ReferenceEquals(slot.Binding.Client, _client));
        PruneConversationViews();
        if (_messageBinding is not { Directory: not null } binding) return;
        var index = _retainedMessageWindows.FindIndex(slot => slot.Binding == binding);
        if (index < 0) return;
        var window = _retainedMessageWindows[index];
        var viewHit = false;
        RestoreConversationView(window, ref viewHit);
        if (viewHit) DeferWarmSwitchMetadata();
        _retainedMessageWindows.RemoveAt(index);
        _messageWindowPreview = window;
        _olderMessages = window.Older;
        _latestMessages = window.Latest;
        _messageNextCursor = window.Next;
        _messageChainState = window.Chain;
        _messageUsedCursors.UnionWith(window.Used);
        _messageCursorWarningShown = window.Warning;
        _messageHistoryGap = window.Gap;
        _messageWindowEstimatedBytes = window.Bytes;
        _messageHistoryBoundaryKnown = true; // Saved windows have no rollback boundary.
        // Visual only: no reducer, execution observation, context publication or ACK. The refresh that
        // follows either joins these rows or replaces them (ApplyRefreshedMessages).
        EnsureConversationImages();
        var visibleHistory = MergeMessageHistory();
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        _conversationView.PrepareFollowToBottom(MessageScroll, () => IsSameMessageBinding(binding.SessionId, binding.Directory));
        if (!viewHit)
        {
            _conversationView.RestoreMeasuredHeights(window.Heights);
            _conversationView.ApplyMessages(visibleHistory);
        }
        // A warm tree already has its realized rows. FollowToBottom schedules one frame
        // below; don't synchronously realize/measure it at the previous tab's offset first.
        ScrollToBottom(animated: false); // A return opens at the newest row, in the frame that shows the rows.
        RecordRetainedSwitchApply(started, visibleHistory.Count, DescribeKeptWindows(), window.Tail, viewHit);
        NotifyViewAcknowledgementRendered(visibleHistory, HostAttentionVisible);
        UpdateLoadOlderMessagesUi();
        UpdateEmptyState();
    }

    /// <summary>Counts for the timing record: open tabs, kept windows and their estimated size. No identity.</summary>
    private OpenCodeSessionOpenKept DescribeKeptWindows()
        => new(_sessionTabs.Count, _retainedMessageWindows.Count, _retainedMessageWindows.Sum(slot => slot.Bytes));

    private void ResetMessageBindingState()
    {
        RevokeMessageRefresh();
        _messageWindowPreview = null;
        if (!_pageActive || _source is null || _source.IsRevoked)
        {
            _retainedMessageWindows.Clear();
            ClearRetainedConversationViews();
            _messageBinding = null;
        }
        else if (_messageBinding is { } binding)
            _retainedMessageWindows.RemoveAll(slot => slot.Binding == binding);
        PruneConversationViews();
        _messageWindowAccepted = false;
        _messageWindowEstimatedBytes = 0;
        _firstMessagesLoading = _selectedSessionId is not null;
        _messagesResponseEmpty = false;
        _messagesLoadError = null;
    }

    /// <summary>
    /// Kept rows wait for their refresh before live events are shown over them. If that refresh failed while the
    /// event stream stayed up, nothing else would ask again (polling is off then), so the session's own events
    /// do, at most every two seconds, until a refresh answers.
    /// </summary>
    private bool KeptRowsNeedRefresh()
        => _messageWindowPreview is not null && !_isRefreshing && _messagesLoadError is not null
            && System.Diagnostics.Stopwatch.GetElapsedTime(_messagesLoadFailedAt) >= TimeSpan.FromSeconds(2);
    private long _messagesLoadFailedAt;

    private void SetMessageLoadFailure(MessageRefreshOwner owner)
    {
        if (!OwnsMessageRefresh(owner)) return;
        _messagesLoadFailedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        _firstMessagesLoading = false;
        _messagesLoadError = "消息加载未完成，本页会自动重试。";
        UpdateEmptyState();
    }
}
