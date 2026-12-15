// Inert frame/control geometry/App boundary; production ACK, binding and pagination guards compile.
// Geometry is explicitly supplied, never inferred from DTOs. Native clipping is tested by UI lane.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;
using FluentCode.Pages.OpenCode;

namespace Windows.Foundation { internal readonly record struct Rect(double X, double Y, double Width, double Height); }
namespace Microsoft.UI.Xaml
{
    public enum Visibility { Visible, Collapsed }
    public sealed class XamlRoot { }
    public class RoutedEventArgs : EventArgs { }
    public class SizeChangedEventArgs : EventArgs { }
    public class Application { public static Application? Current { get; set; } }
    public class Element
    {
        public static object VisibilityProperty { get; } = new();
        private Visibility _visibility;
        private event Action<object, object>? VisibilityChanged;
        public bool IsLoaded { get; set; } = true;
        public Visibility Visibility { get => _visibility; set { _visibility = value; VisibilityChanged?.Invoke(this, VisibilityProperty); } }
        public long RegisterPropertyChangedCallback(object property, Action<object, object> callback) { VisibilityChanged += callback; return 1; }
        public XamlRoot? XamlRoot { get; set; } = new();
        public double ActualWidth { get; set; } = 800;
        public double ActualHeight { get; set; } = 600;
        public event EventHandler<object>? LayoutUpdated;
        public event Action<object, SizeChangedEventArgs>? SizeChanged;
        internal int LayoutListeners => LayoutUpdated?.GetInvocationList().Length ?? 0;
        internal void Layout() => LayoutUpdated?.Invoke(this, new());
        internal void Resize() => SizeChanged?.Invoke(this, new());
    }
}
namespace Microsoft.UI.Dispatching
{
    public sealed class DispatcherQueue
    {
        public bool HasThreadAccess { get; set; } = true;
        public bool TryEnqueue(Action callback) { callback(); return true; }
    }
}
namespace Microsoft.UI.Xaml.Controls
{
    public class Page : Microsoft.UI.Xaml.Element { public Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; } = new(); }
    public class TabViewItem { public object? Tag { get; set; } }
    public class TabView
    {
        private object? _selected;
        public object? SelectedItem { get => _selected; set { _selected = value; SelectionChanged?.Invoke(this, new()); } }
        public event EventHandler<object>? SelectionChanged;
    }
    public class ScrollViewChangedEventArgs : EventArgs { }
    public enum ScrollingInteractionState { Idle }
    public class ScrollView : Microsoft.UI.Xaml.Element
    {
        public ScrollingInteractionState State => ScrollingInteractionState.Idle;
        public event Action<ScrollView, object>? StateChanged { add { } remove { } }
        public double VerticalOffset { get; private set; }
        public double ViewportHeight => 0;
        public double ScrollableHeight => 0;
        public void UpdateLayout() { }
        public void ChangeView(double? x, double? y, double? z, bool disableAnimation) { if (y is { } v) VerticalOffset = v; }
        public event Action<ScrollView, object>? ViewChanged;
        internal void Scroll() => ViewChanged?.Invoke(this, new());
    }
    public enum InfoBarSeverity { Informational, Warning, Error, Success }
}
namespace Microsoft.UI.Xaml.Media
{
    public static class CompositionTarget
    {
        public static event EventHandler<object>? Rendering;
        internal static int Count => Rendering?.GetInvocationList().Length ?? 0;
        internal static EventHandler<object>? Capture() => Rendering;
        internal static void Frame() => Rendering?.Invoke(null, new());
    }
}
namespace FluentCode.Pages.OpenCode
{
    internal sealed record OpenCodeIdleCompletion(string MessageId, double Watermark, string Outcome, long RenderVersion);
    internal sealed class OpenCodeConversationView : Microsoft.UI.Xaml.Element
    {
        internal Dictionary<string, double> CaptureMeasuredHeights() => new();
        internal void RestoreMeasuredHeights(IReadOnlyDictionary<string, double>? heights) { }
        internal void PrepareFollowToBottom(Microsoft.UI.Xaml.Controls.ScrollView viewport, Func<bool> owns, bool animated = false) { }
        internal void RefreshViewport(Microsoft.UI.Xaml.Controls.ScrollView viewport) { }
        internal void PreserveReadingAnchor(Microsoft.UI.Xaml.Controls.ScrollView viewport, Func<bool> ownerCurrent) { }
        internal bool IsFollowingBottom => false;
        internal long RenderVersion { get; private set; }
        private IReadOnlyList<OpenCodeMessage> _messages = Array.Empty<OpenCodeMessage>();
        internal bool IsIdleLayoutCurrent { get; private set; }
        internal int Captures;
        internal event EventHandler? IdleViewportInvalidated;
        internal int InvalidatedListeners => IdleViewportInvalidated?.GetInvocationList().Length ?? 0;
        internal void ApplyMessages(IReadOnlyList<OpenCodeMessage> rows)
        { RenderVersion++; _messages = rows; IsIdleLayoutCurrent = false; IdleViewportInvalidated?.Invoke(this, EventArgs.Empty); }
        internal bool TryApplyRefreshedMessages(IReadOnlyList<OpenCodeMessage> rows) => false; // Geometry still requires explicit full apply/supply.
        internal long EstimateMessageBytes(OpenCodeMessage message)
            => 256 + 2L * System.Text.Json.JsonSerializer.Serialize(message, OpenCodeJson.Options).Length + 2L * (message.InstructionBody?.Length ?? 0);
        internal void ClearMessages() => ApplyMessages(Array.Empty<OpenCodeMessage>());
        internal OpenCodeIdleCompletion? CaptureIdleCompletion()
        {
            Captures++;
            var idle = System.Linq.Enumerable.LastOrDefault(_messages, message => message.Type == "idle");
            return IsIdleLayoutCurrent && idle?.Id is { } id && idle.Time?.Created is { } watermark
                && idle.Outcome is "succeeded" or "failed" or "interrupted" ? new(id, watermark, idle.Outcome, RenderVersion) : null;
        }
        internal void SupplyGeometry(double? watermark, double x = 0)
        {
            IsIdleLayoutCurrent = true; // Layout is supplied independently of viewport geometry.
            Layout();
        }
    }
}
namespace FluentCode
{
    public class App : Microsoft.UI.Xaml.Application
    {
        public bool ResultUnknown { get; set; }
        public bool ThrowReceipt { get; set; }
        public bool FailBeforeReceipt { get; set; }
        public int Calls, Posts, FenceBlocked;
        public double? LastSent;
        public Func<bool>? LastFence;
        internal string? ForegroundSession;
        private object? _foregroundOwner;
        internal void UpdateOpenCodeForegroundSession(object owner, OpenCodePageSource? source, string? session, bool foreground)
        {
            if (foreground) { _foregroundOwner = owner; ForegroundSession = session; }
            else if (ReferenceEquals(owner, _foregroundOwner)) { _foregroundOwner = null; ForegroundSession = null; }
        }
        public Task<double?> AcknowledgeOpenCodeSessionAsync(OpenCodePageSource source, long revision, string sessionId,
            double coveredIdle, Func<bool>? isStillVisible = null, CancellationToken cancellationToken = default, Action? onReceiptStarted = null)
        {
            Calls++; LastSent = coveredIdle; LastFence = isStillVisible;
            if (FailBeforeReceipt) return Task.FromResult<double?>(null);
            if (isStillVisible?.Invoke() == false) { FenceBlocked++; return Task.FromResult<double?>(null); }
            onReceiptStarted?.Invoke();
            if (ThrowReceipt) throw new InvalidOperationException("synthetic receipt failure");
            var receipt = ResultUnknown ? null : (double?)coveredIdle;
            if (receipt is null || isStillVisible?.Invoke() == false) return Task.FromResult<double?>(null);
            Posts++; return Task.FromResult(receipt);
        }
    }
}
namespace FluentCode.Pages
{
    public sealed partial class OpenCodePage : Microsoft.UI.Xaml.Controls.Page
    {
        private OpenCodePageSource? _source;
        private OpenCodeClient? _client;
        private long _sourceRevision;
        private int _sourceGeneration, _pageGeneration, _sessionGeneration;
        private string? _selectedSessionId;
        private bool _pageActive, _sessionMissing, _homeActive, _newSessionDraftActive;
        private bool _draftRecoveryPending = false;
        private readonly Microsoft.UI.Xaml.Controls.TabView SessionTabs = new();
        private sealed record ForegroundTab(Microsoft.UI.Xaml.Controls.TabViewItem Item);
        private readonly Dictionary<string, ForegroundTab> _sessionTabs = new();
        private CancellationTokenSource? _pageCts, _sessionCts;
        private OpenCodeConversationView _conversationView = new();
        private readonly Microsoft.UI.Xaml.Controls.ScrollView MessageScroll = new();
        private readonly Dictionary<string, OpenCodeSessionInfo> _sessionItems = new();
        private bool TryGetSessionInfo(string id, out OpenCodeSessionInfo info) => _sessionItems.TryGetValue(id, out info!);
        private bool _isRefreshing, _refreshQueued, _refreshQueuedInitial, _refreshQueuedForceFollow, _refreshQueuedExplicit;
        private readonly Dictionary<string, string> _lastIdleBySession = new();
        private const int MaxScrollSettlePasses = 3;
        private bool SourceReady => _source is { IsRevoked: false } && _client is not null;
        private enum ConnectionState { Connected, Failed }
        private void SetConnectionState(ConnectionState state) { }
        private void ShowMessage(Microsoft.UI.Xaml.Controls.InfoBarSeverity severity, string title, string message) { }
        private void HandleApiException(OpenCodeException ex, string context) { }
        private void UpdateEmptyState() { }
        private void UpdateComposerButtons() { }
        private void BindComposer() { } // Native composer binding is outside this acknowledgement fixture.
        private void RecordRetainedSwitchApply(long started, int messages, OpenCodeSessionOpenKept kept, bool tail, bool viewHit = false) { } // Native switch timing is outside this acknowledgement fixture.
        private void ScrollToBottom(bool animated) { }
        private bool IsScrolledToBottom() => MessageScroll.ScrollableHeight - MessageScroll.VerticalOffset <= 48;
        private void RecordRestSwitchApply(long started) { }
        private void CancelSessionOperations() { _sessionCts?.Cancel(); _sessionCts = null; }
        internal object Diagnostics => (_isRefreshing, _refreshQueued, _refreshQueuedInitial, _refreshQueuedForceFollow,
            _refreshQueuedExplicit, _firstMessagesLoading, _messagesResponseEmpty, _messagesLoadError, _historyExecutionRebaseline);

        internal void TestActivate(OpenCodePageSource source, string sessionId, bool activated = true)
        {
            InvalidateViewAcknowledgement();
            _source = source; _sourceRevision = source.Revision; _sourceGeneration++; _pageGeneration++; _sessionGeneration++;
            _selectedSessionId = sessionId; _pageActive = true; _sessionMissing = false;
            TestForegroundSelectTab(sessionId);
            _homeActive = _newSessionDraftActive = false;
            _pageCts = new(); _sessionCts = new();
            _client = new(new System.Net.Http.HttpClient(), new() { BaseUrl = "https://offline.invalid" }, true);
            _messageBinding = new(source, source.Revision, _sourceGeneration, _pageGeneration, _client, sessionId, "/fixture");
            _messageHistoryBoundaryKnown = true; _messageHistoryNeedsState = false;
            Visibility = Microsoft.UI.Xaml.Visibility.Visible; IsLoaded = true;
            AttachViewAcknowledgementEvents();
            NotifyHostWindowActivation(activated);
        }
        internal void Apply(IReadOnlyList<OpenCodeMessage> rows, bool visible = true)
        { _conversationView.ApplyMessages(rows); NotifyHostWindowVisibility(visible); NotifyViewAcknowledgementRendered(rows, HostAttentionVisible); }
        internal bool TestHostOnScreen => _hostWindowVisible;
        internal bool TestHostActivated => _hostActivated;
        internal bool TestUiVisible;
        internal int TestUiVisibilityChanges;
        partial void OnHostUiVisibilityChanged(bool visible) { TestUiVisible = visible; TestUiVisibilityChanges++; }
        internal void Layout(double? watermark, double x = 0) => _conversationView.SupplyGeometry(watermark, x);
        internal void RepeatLayout() { _conversationView.Layout(); MessageScroll.Layout(); }
        internal void Scroll() => MessageScroll.Scroll();
        internal void ExpireRetry()
        {
            _viewAcknowledgementRetry?.Cancel(); _viewAcknowledgementRetry = null;
            foreach (var attempt in _viewAcknowledgementAttempted.Values) attempt.RetryAfter = DateTimeOffset.UtcNow;
            RepeatLayout(); Microsoft.UI.Xaml.Media.CompositionTarget.Frame();
        }
        internal TimeSpan RetryDelay => System.Linq.Enumerable.First(_viewAcknowledgementAttempted.Values).RetryAfter - DateTimeOffset.UtcNow;
        internal void TestSetPageActive(bool active) { _pageActive = active; if (!active) InvalidateViewAcknowledgement(); }
        internal void TestSetPageVisible() { Visibility = Microsoft.UI.Xaml.Visibility.Visible; ActualWidth = 800; }
        internal void TestSetPageInvisible() { Visibility = Microsoft.UI.Xaml.Visibility.Collapsed; ActualWidth = 0; InvalidateViewAcknowledgement(); }
        internal void TestSetThreadAccess(bool access) => DispatcherQueue.HasThreadAccess = access;
        internal void TestClearSource() { InvalidateViewAcknowledgement(); _source = null; }
        internal void TestRevokeSource() => _source!.Revoke();
        internal void Home(bool value) { if (value) InvalidateViewAcknowledgement(); _homeActive = value; RepeatLayout(); }
        internal void Blank(bool value) { if (value) InvalidateViewAcknowledgement(); _newSessionDraftActive = value; RepeatLayout(); }
        internal void Unload() { _pageActive = false; _pageGeneration++; DetachViewAcknowledgementEvents(); }
        internal void History(bool valid) { _messageHistoryNeedsState = !valid; InvalidateViewAcknowledgement(); RepeatLayout(); }
        internal void Directory(string? directory) { _messageBinding = _messageBinding! with { Directory = directory }; InvalidateViewAcknowledgement(); RepeatLayout(); }
        internal void OwnerChange(string dimension)
        {
            if (dimension == "page") _pageGeneration++;
            if (dimension == "session") { _sessionGeneration++; _selectedSessionId = "ses_other"; }
            if (dimension == "revision") _sourceRevision++;
            if (dimension == "client") _client = null;
            if (dimension == "directory") _messageBinding = _messageBinding! with { Directory = "/other" };
            if (dimension == "source") _source = new(_source!.Identity, _sourceRevision, () => _client!);
            if (dimension == "conversation") _conversationView = new();
            if (dimension == "epoch") _messageHistoryEpoch++;
            if (dimension == "workflow") _messageHistoryWorkflowOwner = 1;
            if (dimension == "revocation") _source!.Revoke();
            // Deliberately omit the normal transition's invalidation to exercise the frame's own guard.
        }
        internal int ViewListeners => _conversationView.InvalidatedListeners + _conversationView.LayoutListeners + MessageScroll.LayoutListeners;
        internal int ViewportCaptures => _conversationView.Captures;
        internal void TestForegroundSelectTab(string? session)
        {
            var item = new Microsoft.UI.Xaml.Controls.TabViewItem { Tag = session is null ? new object() : session };
            if (session is not null) _sessionTabs[session] = new(item);
            SessionTabs.SelectedItem = item;
        }
    }
}
