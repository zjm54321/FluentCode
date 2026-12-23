using System;
using FluentCode.Pages.OpenCode;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;

namespace FluentCode.Pages;

public sealed partial class OpenCodePage
{
    private const int MaxRetainedConversationViews = 5; // One active plus four inactive.
    private sealed record RetainedConversationView(OpenCodeConversationView View, MessageWindow Window,
        OpenCodeConversationView.ReadingPosition ReadingPosition, bool FollowingBottom);
    private OpenCodeConversationViewCache<MessageBinding, RetainedConversationView>? _conversationViews;
    private bool _conversationEventsAttached;

    private OpenCodeConversationView CreateConversationView()
    {
        var view = new OpenCodeConversationView { HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(view, "消息时间线");
        bool Current() => ReferenceEquals(view, _conversationView);
        view.BindingCleared += (_, _) => { if (Current()) ClearSteerReceipts(); };
        view.PendingSteerWithdrawRequested += (_, id) => { if (Current()) _queuedPromptsView.RequestWithdraw(id); };
        view.PendingSteerDeliveryChangeRequested += (_, request) => { if (Current()) _queuedPromptsView.RequestDeliveryChange(request); };
        view.QuestionAnchorsChanged += (sender, e) => { if (Current()) OnQuestionAnchorsChanged(sender, e); };
        view.IdleViewportInvalidated += (_, _) => { if (Current()) QueueSessionControlCardRefresh(); };
        view.TurnOutlineChanged += (_, _) => { if (Current()) { _turnOutlineDirty = true; QueueTurnNavigatorUpdate(); } };
        view.HistoryViewportChanged += restoring => { if (Current()) OnMessageScrollViewChangedForHistory(restoring); };
        view.ViewportSettled += () => { if (Current()) OnOlderMessagesViewportSettled(); };
        view.RollbackContext = () => Current() ? TranscriptRollbackContext() : null;
        view.RollbackRequested += (_, request) => { if (Current()) RequestTranscriptRollback(request.Undo, request.MessageId); };
        view.ForkMessageRequested += (messageId, text) =>
        {
            if (Current() && _conversationEventsAttached && view.ContainsRenderedMessage(messageId))
                _ = ForkCurrentSessionAsync(beforeMessageId: messageId, seedDraftText: text);
        };
        view.SubagentSessionRequested += (sender, e) => { if (Current() && _conversationEventsAttached) OnSubagentSessionRequested(sender, e); };
        view.TerminalRequested += request => { if (Current() && _conversationEventsAttached) OpenTerminalView(request); };
        view.NativeUiAssistantRequested += (sender, e) => { if (Current() && _conversationEventsAttached) OnNativeUiAssistantRequested(sender, e); };
        view.NativeUiBrowserRequested += (sender, e) => { if (Current() && _conversationEventsAttached) OnNativeUiBrowserRequested(sender, e); };
        view.BrowserPageRequested += (parent, tab) => { if (Current()) ShowBrowserPageFromTimeline(parent, tab); };
        view.ChildSessionTarget = child => Current() ? FindKnownChildSession(child) : null;
        view.SessionLinks = _sessionLinks;
        return view;
    }

    private void EvictConversationView(RetainedConversationView slot)
    {
        slot.View.DetachViewport();
        slot.View.ClearMessages(); // Factory callbacks are fenced against this inactive sender.
        OpenCodeImageContext.Unbind(slot.View);
        MessageHost.Children.Remove(slot.View);
    }

    partial void ParkConversationView()
    {
        // The retained data window is the authority for whether this tree is reusable. Truncated
        // tails and background-prefetch replacements must not reactivate a different transcript.
        var window = _retainedMessageWindows.Find(slot => slot.Binding == _messageBinding
            && ReferenceEquals(slot.Older, _olderMessages) && ReferenceEquals(slot.Latest, _latestMessages));
        if (window is null || !_conversationView.CanRetainVisualTree)
        {
            _conversationView.DetachViewport();
            _conversationView.ClearMessages();
            _conversationView.ActivateViewport(MessageScroll);
            return;
        }
        ResetConversationImages();
        DetachViewAcknowledgementEvents();
        var outgoing = _conversationView;
        var retained = new RetainedConversationView(outgoing, window, outgoing.CaptureReadingPosition(), outgoing.IsFollowingBottom);
        outgoing.DetachViewport();
        outgoing.Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(outgoing, string.Empty);
        _conversationView = CreateConversationView();
        AutomationProperties.SetAutomationId(_conversationView, "OpenCodeMessageList");
        _conversationViews ??= new(MaxRetainedConversationViews - 1, EvictConversationView);
        _conversationViews.Retain(window.Binding, retained);
        MessageHost.Children.Add(_conversationView);
        _conversationView.ActivateViewport(MessageScroll);
        RebaseConversationSwitchCounters();
        _turnOutlineDirty = true;
    }

    partial void RestoreConversationView(MessageWindow window, ref bool hit)
    {
        if (_conversationViews?.TryTake(window.Binding, out var retained) != true) return;
        if (!ReferenceEquals(retained.Window.Older, window.Older) || !ReferenceEquals(retained.Window.Latest, window.Latest))
        {
            EvictConversationView(retained);
            return;
        }
        ResetConversationImages();
        DetachViewAcknowledgementEvents();
        var scratch = _conversationView;
        scratch.DetachViewport();
        scratch.ClearMessages();
        AutomationProperties.SetAutomationId(scratch, string.Empty);
        MessageHost.Children.Remove(scratch);
        _conversationView = retained.View;
        // Establish newest-row intent before visibility/constraints can request layout.
        _conversationView.PrepareFollowToBottom(MessageScroll,
            () => IsSameMessageBinding(window.Binding.SessionId, window.Binding.Directory));
        _conversationView.Visibility = Visibility.Visible;
        AutomationProperties.SetAutomationId(_conversationView, "OpenCodeMessageList");
        _conversationView.ActivateViewport(MessageScroll);
        _conversationView.RefreshLayoutConstraints(MessageHost.ActualWidth);
        RebaseConversationSwitchCounters();
        _turnOutlineDirty = true;
        QueueTurnNavigatorUpdate();
        hit = true;
        // Return contract intentionally opens at newest, not the outgoing saved reading position.
    }

    private void RebaseConversationSwitchCounters()
    {
        if (_sessionSwitchPerformance is not { } sample) return;
        sample.FullApplies = _conversationView.FullApplyCount;
        sample.FastApplies = _conversationView.FastApplyCount;
        sample.UnchangedApplies = _conversationView.UnchangedApplyCount;
        sample.Layouts = _conversationView.UpdateLayoutCount;
        _conversationView.BeginSessionSwitchLayout();
    }

    partial void PruneConversationViews()
        => _conversationViews?.RemoveWhere(binding => !_retainedMessageWindows.Exists(window => window.Binding == binding));

    partial void ClearRetainedConversationViews() => _conversationViews?.Clear();

    private void RetireConversationSession(string sessionId)
    {
        _conversationViews?.RemoveWhere(binding => binding.SessionId == sessionId);
        _retainedMessageWindows.RemoveAll(window => window.Binding.SessionId == sessionId);
        if (_messageBinding?.SessionId == sessionId)
        {
            _messageWindowPreview = null;
            _messageWindowAccepted = false; // The outgoing closed tab cannot park itself again.
        }
    }
}
