using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;

namespace FluentCode.Pages;

/// <summary>
/// Newest pages fetched for sessions that are not on screen, so that their tab opens from memory:
/// once for every tab without a kept window, and again when a tab or kept session finishes a run.
/// One session at a time, after the first frame of the session on screen. To the server it is a state read
/// and a message read; to the page it is one more kept window (OpenCodePage.MessageBinding.cs). Nothing is
/// published: no reducer, execution state, view acknowledgement, context, notice or connection state.
/// </summary>
public sealed partial class OpenCodePage
{
    private readonly List<(string SessionId, bool Refresh)> _messagePrefetchQueue = new();
    /// <summary>Tab sessions already fetched, or given up, for the current source; a failed read is forgotten.</summary>
    private readonly HashSet<string> _messagePrefetchDone = new(StringComparer.Ordinal);
    /// <summary>Sessions whose finished run was already queued; a running event forgets them.</summary>
    private readonly HashSet<string> _messagePrefetchSettled = new(StringComparer.Ordinal);
    private (OpenCodePageSource? Source, long Revision) _messagePrefetchOwner;
    private bool _messagePrefetchRunning;

    private bool MessagePrefetchReady()
    {
        if (!_pageActive || _source is not { IsRevoked: false } source || _client is null) return false;
        if (!ReferenceEquals(_messagePrefetchOwner.Source, source) || _messagePrefetchOwner.Revision != _sourceRevision)
        {
            _messagePrefetchOwner = (source, _sourceRevision); // Another source: what was queued belongs to the old one.
            _messagePrefetchQueue.Clear();
            _messagePrefetchDone.Clear();
            _messagePrefetchSettled.Clear();
        }
        return true;
    }

    /// <summary>Queues every tab session that has no kept window: the neighbours of the selected tab, then tab order.</summary>
    private void QueueTabPrefetch()
    {
        if (!MessagePrefetchReady()) return;
        var order = SessionTabOrder();
        var selected = order.IndexOf(_selectedSessionId ?? "");
        foreach (var id in order.OrderBy(id => Math.Abs(order.IndexOf(id) - selected) == 1 ? 0 : 1).ToList())
            if (id != _selectedSessionId && !_retainedMessageWindows.Exists(slot => slot.Binding.SessionId == id)
                && _messagePrefetchDone.Add(id)) QueueMessagePrefetch(id, refresh: false);
        if (!_messagePrefetchRunning) _ = RunMessagePrefetchAsync(); // After the whole round is queued: a full window ends it.
    }

    /// <summary>A session that is not on screen stopped running: its kept rows are refreshed once per run.</summary>
    private void QueueSettledSessionRefresh(string sessionId, bool working)
    {
        if (working) { _messagePrefetchSettled.Remove(sessionId); return; }
        if (sessionId == _selectedSessionId || !MessagePrefetchReady() || !_messagePrefetchSettled.Add(sessionId)) return;
        if (!_sessionTabs.ContainsKey(sessionId) && !_retainedMessageWindows.Exists(slot => slot.Binding.SessionId == sessionId)) return;
        QueueMessagePrefetch(sessionId, refresh: true);
        if (!_messagePrefetchRunning) _ = RunMessagePrefetchAsync();
    }

    private void QueueMessagePrefetch(string sessionId, bool refresh)
    {
        var index = _messagePrefetchQueue.FindIndex(entry => entry.SessionId == sessionId);
        if (index < 0) _messagePrefetchQueue.Add((sessionId, refresh));
        else if (refresh) _messagePrefetchQueue[index] = (sessionId, true);
    }

    private async Task RunMessagePrefetchAsync()
    {
        _messagePrefetchRunning = true;
        try
        {
            while (_messagePrefetchQueue.Count > 0)
            {
                await WaitForTranscriptFirstFrameAsync(); // The session on screen goes first, every time.
                if (!MessagePrefetchReady() || _messagePrefetchQueue.Count == 0) break;
                var (sessionId, refresh) = _messagePrefetchQueue[0];
                _messagePrefetchQueue.RemoveAt(0);
                try { await PrefetchMessageWindowAsync(sessionId, refresh); }
                catch (Exception)
                {
                    // Not shown and not retried here: the next trigger may ask again.
                    _messagePrefetchDone.Remove(sessionId);
                    _messagePrefetchSettled.Remove(sessionId);
                }
            }
        }
        finally { _messagePrefetchRunning = false; }
    }

    private async Task PrefetchMessageWindowAsync(string sessionId, bool refresh)
    {
        bool Kept(MessageWindow slot) => slot.Binding.SessionId == sessionId;
        if (sessionId == _selectedSessionId || _source is not { IsRevoked: false } source || _client is not { } client
            || (_retainedMessageWindows.Exists(Kept) ? !refresh : !_sessionTabs.ContainsKey(sessionId))) return;
        var (revision, sourceGeneration, pageGeneration) = (_sourceRevision, _sourceGeneration, _pageGeneration);
        Task<SessionControlState>? stateRead = null;
        Task<OpenCodeSessionMessagesResponse>? pageRead = null;
        source.TryExecute(CancellationToken.None, () =>
        {
            stateRead = client.GetSessionControlStateAsync(sessionId, CancellationToken.None);
            pageRead = client.GetMessagesAsync(sessionId,
                new OpenCodeMessageQuery { Order = OpenCodeSessionOrders.Desc, Limit = FirstMessagePageSize }, CancellationToken.None);
        });
        if (stateRead is null || pageRead is null) return;
        _messagePrefetchSession = sessionId;
        try { await Task.WhenAll(stateRead, pageRead); }
        finally
        {
            // Opening the session meanwhile clears the mark: its own, newer rows must not be overwritten.
            if (_messagePrefetchSession == sessionId) _messagePrefetchSession = null; else stateRead = null;
        }
        if (stateRead is null || sessionId == _selectedSessionId || !_pageActive || source.IsRevoked || !ReferenceEquals(source, _source)
            || revision != _sourceRevision || sourceGeneration != _sourceGeneration || pageGeneration != _pageGeneration
            || !ReferenceEquals(client, _client)) return;

        var taken = Stopwatch.GetTimestamp();
        var state = stateRead.Result;
        var page = OrderMessages(pageRead.Result.Data);
        var index = _retainedMessageWindows.FindIndex(Kept);
        var kept = index < 0 ? null : _retainedMessageWindows[index];
        MessageWindow? window = null;
        // A kept window has no staged revert and a known directory; an empty or invalid page is not a window.
        if (state.Revert?.MessageId is null && !string.IsNullOrWhiteSpace(state.Directory) && page.Count > 0
            && OpenCodeMessageWindowConnection.Connects(Array.Empty<string?>(), page.ConvertAll(message => message.Id), out _))
        {
            var binding = new MessageBinding(source, revision, sourceGeneration, pageGeneration, client, sessionId, state.Directory);
            var bytes = page.Sum(message => _conversationView.EstimateMessageBytes(message));
            var loaded = kept is { Tail: false } && kept.Binding == binding ? kept.Older.Concat(kept.Latest).ToList() : null;
            if (loaded is not null && OpenCodeMessageWindowConnection.Connects(loaded.ConvertAll(message => message.Id),
                    page.ConvertAll(message => message.Id), out var above) && above == 0)
            {
                // The page continues the kept rows: they stay, as when the refresh of a return joins them.
                var incoming = page.Select(message => message.Id).ToHashSet(StringComparer.Ordinal);
                loaded.RemoveAll(message => incoming.Contains(message.Id));
                window = kept! with { Older = loaded, Latest = page, Bytes = loaded.Sum(message => _conversationView.EstimateMessageBytes(message)) + bytes };
                if (window.Bytes > RetainedMessageBytes || loaded.Count + page.Count > RetainedMessageRows) window = TailOfMessageWindow(window);
            }
            else
            {
                window = new(binding, new(), page, null, MessagePaginationChainState.None, new(StringComparer.Ordinal), false, false, bytes);
                // Background refresh follows the same tail policy as a user leaving a large
                // session. Otherwise it removes the tail on every settled-run refresh.
                window = bytes > RetainedMessageBytes || page.Count > RetainedMessageRows
                    ? TailOfMessageWindow(window) : window with { Tail = true };
            }
        }

        if (index >= 0)
        {
            if (window is null) _retainedMessageWindows.RemoveAt(index); else _retainedMessageWindows[index] = window;
            TrimMessageWindows();
        }
        else if (window is not null && _sessionTabs.ContainsKey(sessionId))
        {
            // Never shown, so first to give way. Without room, more would only push out windows that were shown.
            if (_retainedMessageWindows.Sum(slot => slot.Bytes) + window.Bytes <= RetainedTotalBytes) _retainedMessageWindows.Insert(0, window);
            else _messagePrefetchQueue.RemoveAll(entry => !entry.Refresh);
        }
        OpenCodeSessionOpenLog.Shared.WritePage(refresh ? OpenCodeSessionPageKind.BackgroundRefresh : OpenCodeSessionPageKind.Prefetch,
            sessionId, OpenCodeSessionOpenRequest.From(pageRead.Result.Timing, page.Count, taken,
                Stopwatch.GetElapsedTime(taken).TotalMilliseconds), null);
    }
}
