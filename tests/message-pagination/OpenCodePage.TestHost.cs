// Test host for OpenCodePage.MessagePagination.cs: only the WinUI/XAML surface and unrelated page
// members (normally supplied by OpenCodePage.xaml.cs + XAML codegen) are substituted with minimal
// fakes. The production pagination partial and the real OpenCode transport compile as-is; no
// pagination behavior is re-implemented here except OrderMessages (mirrors xaml.cs verbatim).
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.OpenCode;
using FluentCode.Services.Notifications;
using FluentCode.Pages.OpenCode;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

// Presentation-only feedback is an explicit native boundary; Home mutation transport remains production code.
namespace FluentCode.Motion
{
    internal static class ActionFeedback
    {
        internal static void Announce(object anchor, string text) { }
        internal static bool HoldRowExit;
        internal static void AnimateOut(object anchor, Action completed) { if (!HoldRowExit) completed(); }
    }
}

namespace Windows.ApplicationModel.DataTransfer
{
    public sealed class DataPackage { internal string? Text; public void SetText(string text) => Text = text; }
    public static class Clipboard
    {
        internal static string? Text; internal static int Writes;
        public static void SetContent(DataPackage data) { Text = data.Text; Writes++; }
    }
}

namespace Microsoft.UI.Xaml
{
    public enum Visibility { Visible, Collapsed }

    public class RoutedEventArgs : EventArgs { }
}

namespace Microsoft.UI.Xaml.Controls
{
    public class Button : ContentControl
    {
        public bool IsEnabled { get; set; }
        public event EventHandler? Click;
        internal void RaiseClick() => Click?.Invoke(this, EventArgs.Empty);
    }

    public class TextBlock : Microsoft.UI.Xaml.FrameworkElement
    {
        private string _text = string.Empty;
        /// <summary>Every text this block was given, in order.</summary>
        public List<string> History { get; } = new();
        public string Text { get => _text; set { _text = value; History.Add(value); } }
        public Microsoft.UI.Xaml.TextWrapping TextWrapping { get; set; }
        public Microsoft.UI.Xaml.TextTrimming TextTrimming { get; set; }
    }

    public enum ScrollingInteractionState { Idle, Interaction, Inertia, Animation }
    public partial class ScrollView
    {
        public ScrollingInteractionState State { get; private set; }
        public event Action<ScrollView, object>? StateChanged;
        internal bool HasIdleWaiter => StateChanged is not null;
        internal void SetState(ScrollingInteractionState state)
        {
            State = state;
            StateChanged?.Invoke(this, new());
        }
        public double VerticalOffset { get; set; }

        public double ViewportHeight { get; set; }

        public double ScrollableHeight { get; set; }

        public void UpdateLayout() { }

        public void ChangeView(double? horizontalOffset, double? verticalOffset, double? zoomFactor, bool disableAnimation)
        {
            if (verticalOffset is { } value)
            {
                VerticalOffset = value;
            }
        }
    }

    public enum InfoBarSeverity { Informational, Success, Warning, Error }
}

namespace Microsoft.UI.Dispatching
{
    public enum DispatcherQueuePriority { Normal }
    public sealed class DispatcherQueueTimer
    {
        public bool IsRepeating { get; set; }
        public TimeSpan Interval { get; set; }
        public event Action<DispatcherQueueTimer, object>? Tick;
        private bool _running;
        public void Start() => _running = true;
        public void Stop() => _running = false;
        internal void Fire() { if (_running) Tick?.Invoke(this, new()); }
    }
    public sealed class DispatcherQueue
    {
        public bool HasThreadAccess => true;
        public DispatcherQueueTimer CreateTimer() => new();
        internal bool Deferred;
        private readonly Queue<Action> _pending = new();
        public bool TryEnqueue(DispatcherQueuePriority priority, Action callback) { _pending.Enqueue(callback); return true; }
        internal void Drain() { while (_pending.TryDequeue(out var next)) next(); }
        // 同步执行排队回调：测试中无真实布局，有界复核立即收敛。
        public bool TryEnqueue(Action callback)
        {
            if (Deferred) _pending.Enqueue(callback); else callback();
            return true;
        }
    }
}

namespace FluentCode.Pages
{
    /// <summary>记录每次 ApplyMessages 的应用快照（不渲染）：测试据此断言应用顺序、去重与内容更新。</summary>
    public sealed partial class OpenCodeConversationView
    {
        internal Dictionary<string, double> CaptureMeasuredHeights() => new();
        internal void RestoreMeasuredHeights(IReadOnlyDictionary<string, double>? heights) { }
        internal void RefreshViewport(ScrollView viewport) { }
        internal void PrepareFollowToBottom(ScrollView viewport, Func<bool> owns, bool animated = false)
        { if (owns()) IsFollowingBottom = true; }
        internal int Anchors;
        internal bool IsFollowingBottom { get; set; }
        internal double? AnchorOffset;
        public void PreserveReadingAnchor(Microsoft.UI.Xaml.Controls.ScrollView viewport, Func<bool> ownerCurrent)
        { Anchors++; AnchorOffset = viewport.VerticalOffset; }
        public IReadOnlyList<OpenCodeMessage> Children { get; private set; } = Array.Empty<OpenCodeMessage>();
        public List<IReadOnlyList<OpenCodeMessage>> Applied { get; } = new();
        public bool? TurnActivity { get; private set; }
        public int ActivityPublications { get; private set; }
        public void SetCurrentTurnActivity(bool? active) { TurnActivity = active; ActivityPublications++; }
        internal long FullApplyCount { get; private set; }
        internal long FastApplyCount => 0;
        internal long UnchangedApplyCount => 0;
        internal long UpdateLayoutCount => 0;
        internal void BeginSessionSwitchLayout() { }
        internal void EndSessionSwitchLayout() { }
        internal long EstimateMessageBytes(OpenCodeMessage message)
            => 256 + 2L * System.Text.Json.JsonSerializer.Serialize(message, OpenCodeJson.Options).Length
                + 2L * (message.InstructionBody?.Length ?? 0);

        public void ApplyMessages(IReadOnlyList<OpenCodeMessage> messages) { FullApplyCount++; Applied.Add(messages); Children = messages; InvalidateGeometry(); }
        public bool TryApplyRefreshedMessages(IReadOnlyList<OpenCodeMessage> messages) => false; // No actual entry/fingerprint projection in this native-boundary fake.
        public bool TryApplyMessageChanges(IReadOnlyList<OpenCodeMessage> changed, object owner, long baseline, long version) => false;
        public void BindIncrementalSnapshot(object owner, long version) { }

        public void ClearMessages() { Applied.Clear(); Children = Array.Empty<OpenCodeMessage>(); InvalidateGeometry(); }
    }

    public sealed partial class OpenCodePage
    {
        private OpenCodeEventReducer? _eventReducer = null; // Real reducer is enabled by the controlled readiness cases.
        private bool _eventProjectionDirty;
        // ---- 替代 OpenCodePage.xaml.cs（未参与本测试编译）的最小页面面 ----
        private readonly OpenCodeConversationView _conversationView = new();
        // F3: no "load older" button; the production partial reports its presentation state through this hook.
        private bool _testMoreAvailable, _testCanAutoLoad, _testLoadingShown;
        internal int OlderUiUpdates;
        partial void OnOlderMessagesUiChanged(bool hasMore, bool canLoad, bool loading)
        { _testMoreAvailable = hasMore; _testCanAutoLoad = canLoad; _testLoadingShown = hasMore && loading; OlderUiUpdates++; }
        private readonly ScrollView MessageScroll = new();

        private Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; } = new();

        private int _pageGeneration;
        private int _sessionGeneration;
        private bool _pageActive;
        private bool _sessionMissing;
        private string? _selectedSessionId;
        private OpenCodeClient? _client;
        private OpenCodePageSource? _source;
        private long _sourceRevision;
        private int _sourceGeneration;
        private CancellationTokenSource? _sessionCts;
        private bool _testSourceReady;
        private bool _isRefreshing, _refreshQueued, _refreshQueuedInitial, _refreshQueuedForceFollow, _refreshQueuedExplicit;
        private readonly Dictionary<string, string> _lastIdleBySession = new();
        private readonly HashSet<string> _workingSessions = new();
        internal int AckPublications => _ackApp.Calls;
        internal int ExecutionPublications => _lastIdleBySession.Count;
        internal readonly List<OpenCodeExecutionStateChangedEventArgs> ExecutionEvents = new();
        private void RaiseExecutionState(OpenCodeExecutionStateChangedEventArgs args) => ExecutionEvents.Add(args);
        internal bool AckInvalidated => _viewAcknowledgementLive is null;
        internal int AttemptKeys => _viewAcknowledgementAttempted.Count;
        internal void SeedUnknownAck() => _viewAcknowledgementAttempted.Add(new("endpoint", SessionForTests, 42), new() { Count = 4 });
        private const string SessionForTests = "ses_test";
        private bool IsScrolledToBottom() => false;
        private void ScrollToBottom(bool animated) => TestBottomScrolls++;
        private readonly TextBlock EmptyStateText = new();
        private void UpdateScrollToBottomButton() { }
        private void RefreshRightPanelMetadata() { } // B2 native slot projection is outside this pagination host.
        private void RefreshWslQuickAccess() { } // B12 native quick-access projection is outside this pagination host.
        private void UpdateComposerButtons() { }
        internal Func<bool>? LastAuxiliaryFence;
        internal Func<Task> Auxiliary = () => Task.CompletedTask;
        private async Task RefreshAuxiliaryAsync(Task<OpenCodeAuxiliarySnapshot?> pending, string id, Func<bool> historyCurrent)
        { await pending; LastAuxiliaryFence = historyCurrent; await Auxiliary(); }

        private bool SourceReady => _testSourceReady && _client is not null;
        // Existing runtime-feedback visuals are an explicit native presentation boundary in this headless host.
        private void RefreshCurrentRetry() { }
        private void ResetRuntimeFeedback() { }
        private bool _homeActive = true;
        private string _homeRuntimeSource = "runtime-a";
        private long _homeRevision = 7;
        private readonly Dictionary<string, FluentCode.Pages.OpenCode.OpenCodeHomeProject> _homeProjects = new(StringComparer.Ordinal);
        internal bool TestHomeEvent(long revision, FluentCode.Pages.OpenCode.OpenCodeHomeProjectKey key) => HomeEventCurrent(revision, key);
        internal void TestHomeDirectory(string directory) { _homeActive = true; _homeProjects[directory] = new(new(_homeRuntimeSource, directory), directory); }
        internal void TestReplaceHomeSource() { _homeRuntimeSource = "runtime-b"; _homeRevision++; }
        // The extracted Home router calls the guarded switch directly from accepted DTO metadata.
        private string? _homeMessage;
        private readonly HomeFeedbackBoundary _homeView = new();
        private sealed class HomeFeedbackBoundary { internal void ShowRenameSuccess(string id) { } internal void RefreshCalendar() { } }
        private readonly System.Collections.Generic.HashSet<string> _homeArchivedSessions = new(System.StringComparer.Ordinal);
        internal readonly List<string> HomeSwitchRequests = new();
        internal int HomeMirrors, HomeProjectionRequests;
        private void QueueHomeProjection()
        {
            if (_testHomeRefreshEnabled) TestHomeVisibilityBoundary();
            CaptureHomeActionRoots();
            HomeProjectionRequests++;
        }
        private volatile HomeActionOwner? _homeActionOwner;
        private Task? _homeOperationRecoveryRead;
        internal Func<Task>? HomeRecoveryReread;
        private void ShowOperationRecoveryNotice(string title, string message, Func<Task> reread)
        {
            ShowMessage(InfoBarSeverity.Warning, title, message);
            HomeRecoveryReread = reread;
        }
        private void DismissOperationRecoveryNotice() => HomeRecoveryReread = null;
        private sealed record HomeActionRoot(string Directory, string? Title, bool IsArchived = false);
        private volatile System.Collections.Immutable.ImmutableDictionary<string, HomeActionRoot> _homeActionRoots = System.Collections.Immutable.ImmutableDictionary<string, HomeActionRoot>.Empty;
        private readonly OpenCodeSessionControlCoordinator _sessionControls = new(OpenCodeInteractionGate.Shared);
        private CancellationTokenSource? _homeCancellation = new();
        private object? _homeDialog = null;
        private bool _isSending = false;
        private bool HasPendingNativeAction() => false;
        private void RefreshComposerView() { }
        internal Func<Task<string?>> HomeConfirmation = () => Task.FromResult<string?>(null);
        internal string? HomeDialogTitle, HomeDialogId;
        private Task<string?> ConfirmHomeSessionActionAsync(HomeActionOwner owner, OpenCodeHomeSessionAction action)
        { HomeDialogTitle = owner.Title; HomeDialogId = owner.SessionId; return HomeConfirmation(); }
        // Native tab interaction/publication is outside this pagination host (covered by opencode-tabs).
        // Home actions use null tab ownership; retain the typed identity required by the shared flow.
        private sealed class SessionTabEntry { internal volatile bool RenameDetached = false; internal bool IsArchived = false; }
        private readonly Dictionary<string, SessionTabEntry> _sessionTabs = new();
        private string? SessionTabRenameUnavailableReason(SessionTabEntry entry) => "Tab interaction is outside this pagination fixture.";
        private void ApplySessionTabState(SessionTabEntry entry) { }
        private void OnTabCatalogChanged() { }
        private readonly Dictionary<string, string> _sessionTitles = new();
        private string? _activeTabSessionId = null;
        private sealed record TestReturnContext(string TargetSessionId);
        private TestReturnContext? _sessionReturnContext = null;
        private bool IsSessionReturnContextCurrent(TestReturnContext context) => ReferenceEquals(_sessionReturnContext, context);
        internal int DeletedBindings, Bindings, RemovedTabs;
        internal int MetadataApplications => (int)_sessionCatalogAcceptedReads;
        private void RemoveSessionTab(SessionTabEntry tab) { tab.RenameDetached = true; RemovedTabs++; }
        private void DeselectSessionForNewTab() { DeletedBindings++; _selectedSessionId = null; CancelSessionOperations(); ResetMessagePaginationState(); }
        private void BindComposer() { Bindings++; if (_selectedSessionId is { } id) HomeSwitchRequests.Add(id); }
        // Draft/agent native integration is outside this headless message-binding host.
        private Guid? _activeBlankSlotId { get; set; }
        private bool TryPrepareDraftSlotNavigation() => true;
        private void RestoreDraftSlotTabSelection() { }
        private void ForceSuspendDraftSlot(string reason) { }
        private void OnSessionContextSelected(string sessionId) { }
        private string? _homeSessionsMessage = null;
        partial void OnSessionCatalogChanged() => QueueHomeProjection();
        private void ShowHomePage() => _homeActive = true;
        internal Task TestRunHomeAction(long revision, string directory, string id, OpenCodeHomeSessionAction action)
            => RunHomeSessionActionAsync(revision, new(new(_homeRuntimeSource, directory), new() { Id = id }), action);
        internal void TestAcceptHomeRoot(string id, string directory, string title)
        {
            TestHomeDirectory(directory);
            _sessionItems[id] = new() { Id = id, Title = title, Location = new() { Directory = directory } };
            CaptureHomeActionRoots();
        }
        internal void TestHomeCosmeticRefresh() { _homeRevision++; CaptureHomeActionRoots(); }
        internal void TestHomeSelected(string id) { _selectedSessionId = id; _sessionCts = new(); _sessionTabs[id] = new(); }
        internal string? TestHomeRootTitle(string id) => _sessionItems.TryGetValue(id, out var info) ? info.Title : null;
        internal bool TestHomeBusy => _homeActionOwner is not null;
        internal bool TestHomeProtectedProjection()
        {
            var state = new OpenCodeSessionUiState("ses_root", false, false, true, new("succeeded", 3), 3, OpenCodeStateUnknownReason.None);
            var info = new OpenCodeSessionInfo { Id = "ses_root", Outcome = "succeeded" };
            var status = CreateHomeStatus(state, info);
            var session = new FluentCode.Pages.OpenCode.OpenCodeHomeSession(new("runtime-a", "/work"), info, status);
            return status?.MutationProtected == true && status.PendingAction == false
                && FluentCode.Pages.OpenCode.OpenCodeHomeProjection.Classify(session) == FluentCode.Pages.OpenCode.OpenCodeHomeTone.NeedsAction
                && !new FluentCode.Pages.OpenCode.OpenCodeHomeSessionRow(session, "title", "project", FluentCode.Pages.OpenCode.OpenCodeHomeTone.NeedsAction,
                    FluentCode.Pages.OpenCode.OpenCodeHomeDateGroup.Today, null).NeedsAttention;
        }
        internal string? TestHomeStatus => _homeSessionsMessage ?? _homeMessage;
        internal void TestHomeResetActionScope() { _homeActionOwner = null; _homeCancellation?.Cancel(); _homeCancellation = new(); TestReplaceHomeSource(); }
        internal async Task<bool> TestHomeComposerProtected(string id)
        { using var lease = await OpenCodeInteractionGate.Shared.EnterAsync(_source!.Identity, id); return !lease.CanSubmitComposer(); }
        private void MirrorSessionSelection(string sessionId, bool userInitiated) { HomeMirrors++; _homeActive = false; }
        private void SelectSessionItem(string sessionId) { } // Native tab mirror boundary, not a navigation command.
        private sealed record SessionReturnTarget(string Id);
        private void ClearSessionReturnContext() { _sessionReturnContext = null; }
        private void InstallSessionReturnContext(SessionReturnTarget? target) { }
        private void StartEventSync() { } // SSE handshake is driven by EventLatencyHost; start ownership is tested by opencode-event-sync.
        private void TryResumeSessionTab() { } // Reconnect tab routing is tested by opencode-tabs.
        private string? _reconnectActiveTabSessionId => null;
        private bool _draftRecoveryPending => false;
        private sealed class Surface
        {
            internal bool IsOpen;
            internal void ClearAll() { }
            internal void HideConfirm() { }
            internal void SetBusy(bool busy, object? message) { }
        }
        private readonly Surface _interactionsView = new(), _sessionRecoveryPanel = new(), PermissionBar = new();
        private bool _sessionProtectionHint = false, _interactionBusy = false, _deliveredNoticeShown = false;
        private object? _recoveryOrigin = null;
        private long _mutationEpoch;
        private readonly HashSet<string> _pendingAckIds = new();
        internal bool TestResetSurface => !_sessionProtectionHint && !_interactionBusy && !_deliveredNoticeShown && _recoveryOrigin is null;
        private void ConfigureAgentSelectorForSession(string sessionId) { }
        private void UpdateWaitingText() { }
        // Fluent motion (OpenCodePage.Motion.cs) is presentation-only; the transcript reveal is inert here.
        // The two calls of OpenCodePage.Motion.cs, recorded: "begin", then once per switch "step" (the short opacity
        // step) or "shown" (no animation), decided by the production rule TranscriptStepsIn.
        internal readonly List<string> TestMotion = new();
        internal bool TestMotionEnabled = true;
        private bool _testStepPending;
        private void BeginTranscriptSwitchMotion() { _testStepPending = true; TestMotion.Add("begin"); }
        private void RevealTranscript()
        {
            if (!_testStepPending) return;
            _testStepPending = false;
            TestMotion.Add(TranscriptStepsIn(_sessionSwitchPerformance?.OpenKind, _conversationView.Children.Count, TestMotionEnabled) ? "step" : "shown");
        }
        // The loading text delay has passed at once unless a test holds it; TestLoadingTextTick stands for the page's timer.
        internal bool TestHoldLoadingText;
        partial void OnMessagesLoadingStarted() { if (!TestHoldLoadingText) _messagesLoadingSince -= System.Diagnostics.Stopwatch.Frequency; }
        internal void TestLoadingTextTick(bool due) { if (due) _messagesLoadingSince -= System.Diagnostics.Stopwatch.Frequency; UpdateEmptyState(); }
        internal List<string> TestEmptyTexts => EmptyStateText.History;
        internal int TestBottomScrolls;
        private void UpdateInteractionsSection() { }
        private void RaiseSessionTracked(string sessionId, OpenCodeSessionTrackReason reason) { }
        internal object TestPrepareHomeClick(string id, string directory)
        {
            _homeActive = true; _selectedSessionId = null; _sessionCts = null;
            TestHomeDirectory(directory);
            var item = new OpenCodeSessionInfo { Id = id, Location = new() { Directory = directory } };
            _sessionItems[id] = item;
            return item;
        }
        internal Task TestOpenHome(long revision, string directory, string id) => OpenHomeSessionAsync(revision, new(_homeRuntimeSource, directory), id);
        internal void TestHomeAction(long revision, string directory, string id, OpenCodeHomeSessionAction action)
            => CopyHomeSessionId(revision, new(_homeRuntimeSource, directory), id, action);
        internal bool TestHomeMetadataIs(object value) => value is OpenCodeSessionInfo { Id: { } id }
            && _sessionItems.TryGetValue(id, out var info) && ReferenceEquals(info, value);
        internal void TestHomeUnavailable() { _homeActive = true; _testSourceReady = false; }
        internal bool TestHomeUnavailableExplained => !string.IsNullOrEmpty(_homeMessage) && HomeProjectionRequests > 0;

        private const int MaxScrollSettlePasses = 3;

        private enum ConnectionState { NotConfigured, Unknown, Connected, Failed }

        internal readonly List<(InfoBarSeverity Severity, string Title, string Message)> Notices = new();

        private void ShowMessage(InfoBarSeverity severity, string title, string message) =>
            Notices.Add((severity, title, message));

        private void SetConnectionState(ConnectionState state)
        {
        }

        private void HandleApiException(OpenCodeException ex, string context)
        {
        }

        private bool IsScrollContextCurrent(int pageGeneration, int sessionGeneration, string? sessionId) =>
            _pageActive
            && pageGeneration == _pageGeneration
            && sessionGeneration == _sessionGeneration
            && string.Equals(sessionId, _selectedSessionId, StringComparison.Ordinal);

        // ---- 测试钩子（仅本测试编译可见） ----
        internal void TestActivate(string sessionId, OpenCodeClient client, Func<OpenCodeClient>? clientFactory = null)
        {
            InvalidateViewAcknowledgement();
            StopEventSync();
            // 镜像 xaml.cs：进入页面 / 选中会话各自的代际递增（测试中仅一次）。
            _pageGeneration++;
            _sessionGeneration++;
            _testSourceReady = true;
            _client = client;
            _sourceRevision++;
            _sourceGeneration++;
            _source = new OpenCodePageSource("pagination-" + Guid.NewGuid(), _sourceRevision, clientFactory ?? (() => client));
            _pageActive = true;
            _sessionMissing = false;
            _selectedSessionId = sessionId;
            _sessionCts = new CancellationTokenSource();
            _homeActive = false;
            Microsoft.UI.Xaml.Application.Current = _ackApp;
            _ackApp.BindBackgroundSource(_source);
            AttachViewAcknowledgementEvents();
            NotifyHostWindowActivation(true);
            NotifyHostWindowVisibility(true);
        }

        internal void TestApplyRefresh(List<OpenCodeMessage> asc, string? nextCursor, bool explicitRefresh)
        {
            // Direct ordinary-pagination fixtures supply a known boundary; they are not a GET bypass.
            _messageHistoryBoundaryKnown = true; _messageHistoryNeedsState = false;
            ApplyRefreshedMessages(asc, nextCursor, explicitRefresh);
        }

        internal Task TestLoadOlderAsync() => LoadOlderMessagesAsync();
        internal Task TestLatestAsync() => RefreshMessagesAsync();
        // r29-u: the read back to a staged boundary that is older than the loaded rows.
        internal Task TestExplicitRefreshAsync() => RefreshMessagesAsync(explicitRefresh: true);
        internal Task? TestBoundarySeek => _revertBoundarySeek;
        internal bool TestBoundarySeekStopped => _revertBoundarySeekStopped;
        /// <summary>A switch and the older page that follows its first frame (requested without being awaited by the page).</summary>
        internal async Task TestSwitchAsync(string id, string? directory = null, Action? onBound = null)
        {
            await SwitchToSessionAsync(id, directory: directory, onBound: onBound);
            await TestGrownAsync();
        }
        internal async Task TestGrownAsync() { for (var i = 0; i < 2000 && (_isLoadingOlderMessages || _messagePrefetchRunning); i++) await Task.Delay(2); }
        // The tab strip of this host: empty unless a test turns it on, so only prefetch tests see background reads of tabs.
        internal bool TestPrefetchTabs;
        private readonly List<string> _testTabOrder = new();
        private List<string> SessionTabOrder() => TestPrefetchTabs ? new(_testTabOrder) : new();
        internal void TestQueuePrefetch() => QueueTabPrefetch();
        internal bool TestPrefetchBusy => _messagePrefetchRunning;
        internal string TestKeptIds(string id) => _retainedMessageWindows.Find(slot => slot.Binding.SessionId == id) is { } slot
            ? string.Join(",", System.Linq.Enumerable.Select(System.Linq.Enumerable.Concat(slot.Older, slot.Latest), message => message.Id)) : "none";
        internal Task TestSwitchOnlyAsync(string id, string? directory = null) => SwitchToSessionAsync(id, directory: directory);
        internal int TestAnchors => _conversationView.Anchors;
        internal double? TestAnchorOffset => _conversationView.AnchorOffset;
        internal bool TestHasIdleWaiter => MessageScroll.HasIdleWaiter;
        internal void TestScrollState(ScrollingInteractionState state) => MessageScroll.SetState(state);
        internal void TestFollowBottom(bool following) => _conversationView.IsFollowingBottom = following;
        internal bool TestHistoryGap => _messageHistoryGap;
        internal Task TestNavigateAsync(string id) => NavigateToSessionAsync(id);
        internal string TestEmptyText => EmptyStateText.Text;
        internal bool TestRefreshQueued => _refreshQueued;
        internal string? TestBindingDirectory => _messageBinding?.Directory;
        internal int TestCachedBindings => _retainedMessageWindows.Count;
        internal void TestTab(string id, bool open = true)
        {
            _testTabOrder.Remove(id);
            if (open) { _sessionTabs[id] = new(); _testTabOrder.Add(id); } else _sessionTabs.Remove(id);
        }
        internal string? TestKeptKind(string id) => _retainedMessageWindows.Find(slot => slot.Binding.SessionId == id) is { } slot ? (slot.Tail ? "tail" : "full") : null;
        internal bool TestPreview => _messageWindowPreview is not null;
        /// <summary>Makes the last failed message load three seconds old.</summary>
        internal void TestAgeLoadFailure() => _messagesLoadFailedAt -= 3 * System.Diagnostics.Stopwatch.Frequency;
        internal long TestCachedBytes => System.Linq.Enumerable.Sum(_retainedMessageWindows, slot => slot.Bytes);
        internal int TestCachedRows => System.Linq.Enumerable.Sum(_retainedMessageWindows, slot => slot.Older.Count + slot.Latest.Count);
        internal void TestRevokeSource() { _source!.Revoke(); ResetMessagePaginationState(); _conversationView.ClearMessages(); }
        internal void TestUnload() { _pageActive = false; _pageGeneration++; CancelSessionOperations(); ResetMessagePaginationState(); _conversationView.ClearMessages(); }
        internal void TestRemoveDirectory(string id) => _sessionItems.Remove(id);
        internal void TestReplaceSource()
        {
            _source = new OpenCodePageSource(_source!.Identity, ++_sourceRevision, () => _client!);
            _sourceGeneration++;
        }
        internal object TestOlderBuffer => _olderMessages;
        internal object TestLatestBuffer => _latestMessages;
        internal void TestAdvanceRevisionOnly() => _sourceRevision++;
        internal void TestAdvancePageGeneration() => _pageGeneration++;
        internal void TestForeignSource() { _source = new OpenCodePageSource("foreign-source", _sourceRevision, () => _client!); }
        internal void TestAcceptedHistory(string? boundary) => ResetAcceptedHistoryProjection(boundary);
        internal long TestEpoch => _messageHistoryEpoch;
        internal int TestAppliedCount => _conversationView.Applied.Count;
        internal IReadOnlyList<string> TestAppliedTexts => _conversationView.Applied.ConvertAll(rows =>
            rows.Count == 1 && rows[0].Content is { Count: > 0 } parts ? parts[0].Text ?? "" : "");
        internal bool TestOlderBusy => _isLoadingOlderMessages;
        internal void TestBeginSend(long owner) => BeginMessageHistoryWorkflow(owner);
        internal void TestEndSend(long owner, bool reset) => EndMessageHistoryWorkflow(owner, reset);
        internal bool TestNeedsState => _messageHistoryNeedsState;
        internal void TestUnreadSelection() => ResetMessagePaginationState();
        internal bool TestWorking => _workingSessions.Contains(_selectedSessionId!);
        internal void TestAcceptedWorking(string id)
        { _historyAcceptedPromptId = id; MarkWorking(_selectedSessionId!); }
        internal void TestObserve(List<OpenCodeMessage> rows) => ObserveExecutionState(_selectedSessionId!, rows);
        internal IReadOnlyList<OpenCodeMessage> TestRetainedRows => MergeMessageHistory();

        internal bool TestHistoryComplete => IsLoadedMessageHistoryComplete();

        internal void TestHardReset() => ResetMessagePaginationState();

        internal OpenCodeContextEstimateResult TestContextEstimate(OpenCodeModelRef model, OpenCodeModelInfo modelInfo) =>
            OpenCodeContextEstimate.Estimate(_selectedSessionId!, MergeMessageHistory(), model, modelInfo,
                IsLoadedMessageHistoryComplete());

        internal string? TestNextCursor => _messageNextCursor;

        internal bool TestMoreAvailable => _testMoreAvailable;
        internal bool TestCanAutoLoad => _testCanAutoLoad;
        internal bool TestLoadingShown => _testLoadingShown;
        internal double TestScrollOffset => MessageScroll.VerticalOffset;

        /// <summary>Simulates a timeline ViewChanged at the given offset (drives the production auto-load path).</summary>
        internal void TestScroll(double offset, double scrollableHeight, bool restoringViewport = false)
        {
            MessageScroll.ScrollableHeight = scrollableHeight;
            MessageScroll.VerticalOffset = offset;
            OnMessageScrollViewChangedForHistory(restoringViewport);
        }

        internal IReadOnlyList<OpenCodeMessage> TestLastApplied()
        {
            if (_conversationView.Applied.Count == 0)
            {
                throw new InvalidOperationException("No ApplyMessages call recorded.");
            }

            return _conversationView.Applied[^1];
        }

        internal int TestWarningNoticeCount()
        {
            var count = 0;
            foreach (var notice in Notices)
            {
                if (notice.Severity == InfoBarSeverity.Warning)
                {
                    count++;
                }
            }

            return count;
        }
    }
}
