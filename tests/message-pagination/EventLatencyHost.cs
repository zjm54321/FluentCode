// Transport readiness and the dispatcher entry are controllable boundaries. The production
// RefreshMessagesAsync, PrepareEventSnapshot, OnEventStreamConnected, DrainEventQueue and
// active-session REST publisher execute verbatim; there is no CompletedTask readiness stub.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.OpenCode;

namespace FluentCode.Pages;
public sealed partial class OpenCodePage
{
    // Agent-tree UI is outside this source-extracted pagination fixture. Preserve optional hooks.
    partial void OnAgentTreeEvent(OpenCodeEvent item);
    partial void OnSessionInsightsEvent(OpenCodeEvent item);
    partial void OnAgentTreeReset();
    partial void OnAgentTreeConnected();
    partial void OnAgentTreeActivityChanged();
    private CancellationTokenSource? _eventCts;
    private TaskCompletionSource? _eventReady;
    private bool _eventSnapshotBeforeReady, _eventReconciliationPending, _statusRefreshRunning;
    private readonly CancellationTokenSource _pageCts = new();
    private readonly ConcurrentQueue<(CancellationTokenSource Owner, OpenCodeEvent Event)> _eventQueue = new();
    private readonly ConcurrentQueue<(CancellationTokenSource Owner, OpenCodeEvent Event)> _workflowEventQueue = new();
    private const int MaxEventsPerDrain = 64, MaxDrainElapsedMs = 16;
    private bool _drainContinuationScheduled;
    private void ResetSessionMetadataProjection() { }
    private bool ApplySessionMetadataEvent(OpenCodeEvent item) => false; // Metadata projection executes in opencode-tabs.
    private OpenCodeSessionInfo ProjectSessionMetadata(OpenCodeSessionInfo info) => info;
    private void ApplySessionTitleChange(string id, string title, bool fromLocalMutation)
    {
        if (_sessionItems.TryGetValue(id, out var info)) _sessionItems[id] = info with { Title = title };
        if (_archivedSessionItems.TryGetValue(id, out var archived)) _archivedSessionItems[id] = archived with { Title = title };
        _sessionTitles[id] = title;
        QueueHomeProjection();
        OnTabCatalogChanged();
    }
    private readonly Dictionary<string, (bool Working, long Version)> _liveSessionStatuses = new();
    private readonly Dictionary<string, OpenCodeSessionRetryMark> _liveSessionRetries = new();
    private long _liveStatusVersion;
    private readonly Dictionary<string, OpenCodeSessionInfo> _sessionItems = new();
    internal int ActivityRefreshes;
    internal int SelectionRefreshes;
    private void RefreshAgentSelectorDisplay() => SelectionRefreshes++;
    private void RefreshComposerSessionActivity() => ActivityRefreshes++;
    internal int SessionStateRefreshes;
    private void RefreshSessionStateUi() => SessionStateRefreshes++;
    // Server-scoped PTY inventory is outside pagination; its real event/transport lifecycle is
    // exercised in tests/opencode-persistent-pty. Do not emulate its server behavior here.
    private void OnPersistentPtyEvent(OpenCodeEvent item) { }
    // Permission widgets/owner-scoped transport run source-linked in opencode-event-sync, not this transcript fixture.
    private void ResetChildInteractions() { }
    private void QueueChildInteractionDiscovery() { }
    private void OnChildInteractionEvent(OpenCodeEvent item) { }

    internal sealed record StreamBoundary(CancellationTokenSource Owner, TaskCompletionSource Ready);
    internal StreamBoundary TestBeginEvents()
    {
        _eventCts?.Cancel();
        _eventCts = new();
        _eventReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _eventReducer = new(_selectedSessionId!);
        _eventReducer.MergeSnapshot(_latestMessages, 0);
        _eventSnapshotBeforeReady = _eventReconciliationPending = false;
        _sessionItems[_selectedSessionId!] = new();
        return new(_eventCts, _eventReady);
    }
    /// <summary>As after a real switch: a new, empty reducer for the selected session.</summary>
    internal StreamBoundary TestBeginLiveEvents()
    {
        _eventCts?.Cancel();
        _eventCts = new();
        _eventReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _eventReducer = new(_selectedSessionId!);
        _sessionItems[_selectedSessionId!] = new();
        return new(_eventCts, _eventReady);
    }
    internal void TestReady(StreamBoundary stream, bool reconnect = false)
    {
        OnEventStreamConnected(stream.Owner, reconnect);
    }
    internal void TestDisconnected(StreamBoundary stream) => OnEventStreamDisconnected(stream.Owner);
    internal Task? TestCaptureCoverage() => CaptureHealthyEventStream();
    internal bool TestCoverage(Task? coverage) => HasContinuousEventCoverage(coverage);
    internal void TestPoll() => PollTimer_Tick(new(), new());
    internal bool? TestSessionWorking(string id) => _liveSessionStatuses.TryGetValue(id, out var s) ? s.Working : null;
    internal OpenCodeSessionRetryMark? TestSessionRetry(string id) => _liveSessionRetries.GetValueOrDefault(id);
    internal void TestReceive(StreamBoundary stream, OpenCodeEvent item)
    {
        _eventQueue.Enqueue((stream.Owner, item));
        DrainEventQueue();
    }
    internal void TestBuffer(StreamBoundary stream, OpenCodeEvent item) => _eventQueue.Enqueue((stream.Owner, item));
    internal void TestDrain() => DrainEventQueue();
    internal Task TestActiveAsync() => RefreshListedSessionStatusesAsync();
    internal bool? TestForeground => _selectedSessionId is { } id && _liveSessionStatuses.TryGetValue(id, out var s) ? s.Working : null;
    internal bool TestRefreshBusy => _isRefreshing;
    internal bool TestReadyRepairPending => _eventReconciliationPending;
    internal bool? TestTurnActivity => _conversationView.TurnActivity;
    internal int TestTurnPublications => _conversationView.ActivityPublications;
    internal void TestUnlistSelected() => _sessionItems.Remove(_selectedSessionId!);
    internal void TestRequireBoundary() => _messageHistoryNeedsState = true;
    internal void TestSetStreamBoundary(string? boundary) => _messageRevertBoundary = boundary;
}
