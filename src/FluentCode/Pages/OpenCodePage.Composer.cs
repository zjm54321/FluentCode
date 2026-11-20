using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode.Pages;

// Page-only orchestration: binding, UI intents and receipt publication. The controller owns drafts,
// transport initiation and typed protection; the standalone view owns presentation/input policy.
public sealed partial class OpenCodePage
{
    private OpenCodeComposerController? _composerController;
    private OpenCodeComposerView? _composerView;
    private OpenCodeComposerBinding? _composerBinding;
    private bool _composerPickerPending;
    private bool _composerAgentApplyPending;
    private bool _suppressComposerFocus;
    private string? _mentionPrimaryAgentId;
    // Redesign §3 (L2): the blank "新会话" layout is shown with no selected session. The same composer then binds
    // an UNBOUND binding (controller never sends it); Enter asks OpenCodePage.NewSessionTab.cs to create first.
    private bool _newSessionDraftActive;
    private bool _newSessionCreatePending;
    private string? ComposerBindingSessionId
        => _homeActive ? null : _selectedSessionId ?? (_newSessionDraftActive ? OpenCodeComposerController.UnboundSessionId : null);
    partial void OnUnboundComposerSubmitRequested(OpenCodeComposerToken token);
    partial void InitializeShellComposer();
    partial void InitializeComposerPaste();
    partial void UpdateShellComposerState();
    partial void TrySubmitShell(string? delivery, ref bool handled);
    partial void OnCreatedShellSubmit(string command);
    // Only durable server admission is published; presentation may deduplicate by receipt.Id.
    partial void OnComposerPromptAdmitted(string sessionId, OpenCodeInboxUser receipt);
    partial void QueueSessionControlCardRefresh();

    private void InitializeComposer()
    {
        if (_composerController is not null) return;
        ConfigureComposerDelivery(true);
        _composerController = new(OwnsComposerBinding);
        _composerView = new(GetComposerSnapshot, _composerController.BeginCatalogLifetime, _composerController.EndCatalogLifetime);
        _composerView.SplashModelIdProvider = ComposerSplashModelId;
        _composerView.MentionSearchProvider = ComposerMentionSearch;
        _composerView.AttachEditor(Composer, () => _isComposing || _suppressComposerFocus || !_pageActive);
        InitializeComposerLayout();
        ComposerCompanionHost.Children.Add(_composerView);
        ComposerCompanionHost.Visibility = Visibility.Visible;
        // Subscribed once for this page's lifetime, not once per load/session. Both ends are page-owned.
        _composerController.SnapshotChanged += OnComposerSnapshotChanged;
        _composerView.CompositionChanged += composing =>
        {
            _isComposing = composing;
            // RichEdit preedit intentionally emits no model DocumentChanged/StateChanged.
            // Refresh toolbar visuals without reconciling, disabling or refocusing the editor.
            QueueSessionControlCardRefresh();
        };
        _composerView.CompositionSettled += (_, _) =>
        {
            _isComposing = false;
            QueueDeferredComposerOverlayRefresh();
            QueueComposerLayout();
            TryPendingFullScreenClose();
        };
        _composerController.SubmitRequested += OnComposerSubmitRequested;
        _composerController.UnboundSubmitRequested += (_, e) => OnUnboundComposerSubmitRequested(e.Token);
        _composerView.StateChanged += (_, _) => { if (_pageActive) { UpdateComposerButtons(); TryRestoreExpandedComposerSelection(); TryPendingFullScreenClose(); } };
        _composerView.RecoveryClearRequested += () =>
        {
            if (_draftRecoveryPending) DiscardDraftSlotRecovery();
            else _composerView.TryClearHeldInput(_composerController.TryDiscardDraftForRecovery);
        };
        _composerView.TextEdited += (_, e) => e.Acknowledgment =
            e.ImagePaste is { } paste ? paste.TryApply(e.Token, e.Text)
                : e.Observation is { } observation ? _composerController.TryApplyDocumentObservation(e.Token, observation, e.AllowUnboundCarry)
                : _composerController.TryApplyEditorInput(e.Token, e.Text, e.AllowUnboundCarry);
        _composerView.ModelUndoRequested += (token, redo) => _composerController.TryUndoDocument(token, redo);
        _composerView.DocumentSelectionChanged += _composerController.SetDocumentSelection;
        // Link/image paste is committed by TextEdited as one acknowledgment, never a second metadata edit.
        _composerView.CatalogOpenRequested += (_, e) =>
        {
            if (_pageActive && !_isSending && !_composerPickerPending && !_nativeDialogPending && _nativeActionOwner is null)
                _ = _composerController.LoadCatalogAsync(e.Token, e.Lifetime, e.Refresh, _pageCts?.Token ?? CancellationToken.None);
        };
        _composerView.CatalogDismissRequested += (_, e) => _composerController.DismissCatalog(e.Handle);
        _composerView.CommandChosen += (_, e) => e.Accepted = _composerController.TrySelectCommand(e.Token, e.Handle, e.Identity);
        // Tab completion inside the displayed opening: a catalog-proven trigger edit (never a selection or submission).
        // Click on a catalog-declared argument-free server command: the SAME ordinary submission bridge as Enter/Send.
        _composerView.SubmitRequested += (_, _) => RequestComposerSubmission();
        _composerView.CompletionRequested += (_, e) => e.Accepted = !_isSending && _composerController.TryCompleteTrigger(e.Token, e.Handle, e.Completion);
        _composerView.ClientIntentDismissed += (_, e) => _composerController.DismissClientIntent(e.Token, e.IntentId);
        _composerView.ClientActionInvoked += (_, e) =>
        {
            var ticket = _pageActive && !_isSending && !_composerPickerPending && !_nativeDialogPending && _nativeActionOwner is null
                ? _composerController.TryTakeClientAction(e.Token, e.IntentId) : null;
            e.Accepted = ticket is not null;
            if (ticket is not null) DispatchClientAction(ticket); // The capability, never e.Kind, chooses the route.
        };
        _composerView.CommandRemoved += (_, e) => _composerController.RemoveCommand(e.Token);
        _composerView.AttachmentRemoved += (_, e) => _composerController.RemoveAttachment(e.Token, e.Id);
        _composerView.AttachmentImageOpened += (_, e) => OpenCodeComposerAttachmentImageViewer.Open(e);
        _composerView.PickRequested += (_, e) => _ = PickComposerFilesAsync(e.Token);
        InitializeComposerPaste();
        InitializeShellComposer();
        _agentSelector.DisplayChanged += (_, _) => { RefreshChildComposerVisibility(); RefreshMentionScope(); };
    }

    private string? ComposerSplashModelId()
    {
        if (_newSessionDraftActive)
        {
            var value = _blankPreferences;
            return value is not null && value.BlankSlotId == _activeBlankSlotId
                && value.Matches(_homeRuntimeSource, _composerController!.Snapshot.Token.Draft)
                ? value.Model?.Id : null;
        }
        if (ReferenceEquals(_agentSelectorSource, _source) && _agentSelectorRevision == _sourceRevision
            && _agentSelectorSessionId == _selectedSessionId && _agentSelector.CurrentModel?.Id is { } selected)
            return selected;
        return _selectedSessionId is { } sessionId && _messageWindowAccepted && IsSameMessageBinding(sessionId, _messageBinding?.Directory)
            ? ProjectMessageHistory(MergeMessageHistory()).LastOrDefault(m => m.Type == OpenCodeMessageTypes.Assistant)?.Model?.Id
            : null;
    }

    private OpenCodeComposerMentionSearch? ComposerMentionSearch()
    {
        if (_composerBinding is not { Slot: { } slot } binding || !OwnsComposerBinding(binding)
            || string.IsNullOrWhiteSpace(slot.Directory)) return null;
        return async (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            if (!OwnsComposerBinding(binding)) throw new OperationCanceledException(ct);
            var rows = await OpenCodeComposerMentions.SearchAsync(binding.Client, slot.Directory, query, ct, ComposerMentionAgentId());
            if (!OwnsComposerBinding(binding)) throw new OperationCanceledException(ct);
            return rows;
        };
    }

    private string? ComposerMentionAgentId()
    {
        if (_newSessionDraftActive) return _blankPreferences?.Agent;
        if (ReferenceEquals(_agentSelectorSource, _source) && _agentSelectorRevision == _sourceRevision
            && _agentSelectorSessionId == _selectedSessionId) return _agentSelector.CurrentAgentId;
        return _selectedSessionId is { } id && _sessionItems.TryGetValue(id, out var session) ? session.Agent : null;
    }

    private void RefreshMentionScope()
    {
        var primary = ComposerMentionAgentId();
        if (_mentionPrimaryAgentId == primary) return;
        _mentionPrimaryAgentId = primary;
        _composerView?.RefreshMentionCandidates();
    }

    // Called under the controller/source locks and on worker threads: ONLY captured page field comparisons.
    private bool OwnsComposerBinding(OpenCodeComposerBinding b)
        => _pageActive && !_homeActive && !_draftRecoveryPending && !_sessionMissing
        && ReferenceEquals(b.Source, _source) && b.Revision == _sourceRevision
        && b.SourceGeneration == _sourceGeneration && ReferenceEquals(b.Client, _client)
        && b.PageGeneration == _pageGeneration && b.SessionGeneration == _sessionGeneration
        && string.Equals(b.SessionId, ComposerBindingSessionId, StringComparison.Ordinal)
        && b.Slot == _activeDraftSlot?.Key;

    private void BindComposer()
    {
        BindDraftSlotComposer();
        RefreshWslQuickAccess();
    }

    private OpenCodeComposerSnapshot GetComposerSnapshot()
    {
        var snapshot = _composerController!.Snapshot;
        // Model selection is a light-dismiss flyout, not a modal editor. Keep its action/send
        // protection without making the input and its surrounding controls look frozen.
        var modelPicker = _nativeActionOwner?.Ticket.Kind == OpenCodeComposerClientActionKind.ChooseModel;
        var busy = _isSending || _composerPickerPending || _composerAgentApplyPending || IsChildComposerSession
            || (!modelPicker && (_nativeActionOwner is not null || _nativeDialogPending)) || _newSessionCreatePending;
        return busy ? snapshot with { IsBusy = true, CanSubmit = false }
            : modelPicker ? snapshot with { CanSubmit = false } : snapshot;
    }

    private void OnComposerSnapshotChanged(object? sender, OpenCodeComposerSnapshotChangedEventArgs e)
    {
        // Catalog/attachment completions publish from worker threads. Marshal the whole page
        // callback: RefreshComposerView touches WinUI before the view's own render dispatcher.
        void Refresh()
        {
            if (_draftSlotChanging) return;
            RefreshComposerView(); // Pull current state after dispatch, never the queued event payload.
            CheckNativeEditorOwnership();
        }
        if (DispatcherQueue.HasThreadAccess) Refresh();
        else DispatcherQueue.TryEnqueue(Refresh);
    }

    private void RefreshComposerView()
    {
        if (_composerView is null) return;
        RefreshMentionScope();
        RefreshChildComposerVisibility();
        // RequestRender is coalesced and pulls the latest snapshot on the UI dispatcher. It does not
        // focus the editor. An unloaded page can render its inactive snapshot, never its old context.
        _composerView.RequestRender();
        QueueSessionControlCardRefresh();
        UpdateShellComposerState();
        TryPresentSideQuestionAnswers();
    }

    private (OpenCodeComposerBinding Binding, OpenCodeComposerToken Token, string Text, int Start, int Length)? _expandedComposerSelection;

    private void RestoreExpandedComposerSelection(OpenCodeComposerBinding binding, int start, int length)
    {
        var snapshot = _composerController!.Snapshot;
        _expandedComposerSelection = (binding, snapshot.Token, snapshot.Text, start, length);
        TryRestoreExpandedComposerSelection();
    }

    private void TryRestoreExpandedComposerSelection()
    {
        if (_expandedComposerSelection is not { } restore) return;
        if (!OwnsComposerBinding(restore.Binding) || _composerController?.Snapshot.Token != restore.Token)
        { _expandedComposerSelection = null; return; }
        if (_isComposing || _suppressComposerFocus || Composer.Text != restore.Text) return;
        var start = Math.Clamp(restore.Start, 0, restore.Text.Length);
        Composer.Select(start, Math.Clamp(restore.Length, 0, restore.Text.Length - start));
        _expandedComposerSelection = null;
        Composer.Focus(FocusState.Programmatic);
    }

    private async Task PickComposerFilesAsync(OpenCodeComposerToken token)
    {
        if (_composerController is null || _composerView is null) return;
        var binding = _composerBinding;
        if (_composerPickerPending || _isSending || HasPendingNativeAction() || binding is null || !OwnsComposerBinding(binding))
        {
            _suppressComposerFocus = true;
            try { _composerView.ReportPickOutcome(OpenCodeComposerPickOutcome.NotAllowed); }
            finally { _suppressComposerFocus = false; }
            return;
        }
        _composerPickerPending = true;
        var operation = ++_composerPickEpoch;
        var activation = _draftActivationVersion;
        UpdateComposerButtons();
        RefreshComposerView();
        var outcome = OpenCodeComposerPickOutcome.Cancelled;
        try
        {
            using var cancellation = CreateOperationToken(binding.Source);
            outcome = await OpenCodeComposerFilePicker.PickAsync(_composerController, token,
                (Application.Current as App)?.OpenCodeOwnerWindow, cancellation.Token);
        }
        catch (Exception)
        {
            // Adapter owns exactly-once ticket completion; never retry it from this page.
            outcome = OpenCodeComposerPickOutcome.Failed;
        }
        finally
        {
            if (operation == _composerPickEpoch && activation == _draftActivationVersion)
            {
                _composerPickerPending = false;
                var current = OwnsComposerBinding(binding) && !binding.Source.IsRevoked
                    && _composerController.Snapshot.Token.Scope == token.Scope;
                _suppressComposerFocus = !current;
                try { _composerView.ReportPickOutcome(current ? outcome : OpenCodeComposerPickOutcome.Cancelled); }
                finally { _suppressComposerFocus = false; }
                if (_pageActive) UpdateComposerButtons();
            }
        }
    }

    // Both button and eligible Enter use this one event bridge. Enter never invokes Stop.
    private void RequestComposerSubmission(string? delivery = null)
    {
        if (IsChildComposerSession || _composerAgentApplyPending) return;
        var shellHandled = false;
        TrySubmitShell(delivery, ref shellHandled);
        if (shellHandled) return; // Shell never reaches prompt, command, steer or queue paths.
        if (!_pageActive || _composerController is null || _composerView is null
            || !_composerView.PrepareSubmission() || HasPendingNativeAction()) return;
        var snapshot = GetComposerSnapshot();
        if (!snapshot.IsActive || snapshot.IsBusy || !snapshot.HasDraft) return;
        // A9 /btw: consumed before every send/queue/steer/blank-create route; it is never a prompt.
        if (TryHandleSideQuestionSubmission(snapshot)) return;
        if (delivery == OpenCodeDeliveryModes.Queue && snapshot.SelectedCommand is not null) return;
        _composerController.RequestSubmit(snapshot.Token, delivery ?? RequestedComposerDelivery);
    }

    private void OnComposerSubmitRequested(object? sender, OpenCodeComposerSubmitRequestedEventArgs e)
    {
        var delivery = e.Delivery ?? RequestedComposerDelivery;
        if (DispatcherQueue.HasThreadAccess) _ = RouteComposerSubmissionAsync(e.Token, delivery);
        else DispatcherQueue.TryEnqueue(() => _ = RouteComposerSubmissionAsync(e.Token, delivery));
    }

    private async Task RouteComposerSubmissionAsync(OpenCodeComposerToken token, string? delivery)
    {
        if (_composerController is null || _composerView is null || !_pageActive
            || !_composerView.PrepareSubmission() || HasPendingNativeAction()) return;
        var snapshot = GetComposerSnapshot();
        if (snapshot.Token != token || !snapshot.IsActive || snapshot.IsBusy || !snapshot.HasDraft) return;
        if (TryHandleSideQuestionSubmission(snapshot)) return; // Defensive: a "/btw" draft never reaches a sender.
        // IsBoundDraft intentionally does NOT choose transport: removing command/files leaves text bound.
        var route = OpenCodeComposerInputPolicy.Route(snapshot.SelectedCommand is not null, snapshot.Attachments.Count, snapshot.Text);
        if (delivery == OpenCodeDeliveryModes.Queue && snapshot.SelectedCommand is not null) return;
        if (route == OpenCodeComposerSubmitRoute.LegacyText) await SendPromptAsync(delivery);
        else if (route == OpenCodeComposerSubmitRoute.Enhanced) await SubmitEnhancedComposerAsync(token, delivery);
    }

    private bool OwnsComposerSubmission(OpenCodeComposerBinding binding, long localOwner)
        => OwnsComposerBinding(binding) && IsLocalSubmissionOwnerCurrent(localOwner);

    // Core calls these delegates while holding its controller lock. Never acquire the Source lock
    // here: actual initiation/settlement is fenced by Source.TryExecute (Source -> controller).
    private OpenCodeComposerSendContext CreateComposerSendContext(OpenCodeComposerController controller,
        OpenCodeComposerView view, OpenCodeComposerDraftBasis basis, OpenCodeComposerInputEvidence input, long owner)
    {
        var origin = new SessionControlOrigin(basis.Binding.Source, basis.Binding.Revision, basis.Binding.SessionId, owner)
        {
            PreviouslyKnownUnresolvedChildSessionIds = _historyUnresolvedChildren,
            // The undo this transcript is cut at when the gesture is made. A pending reread does not withdraw it:
            // the coordinator compares it with its own fresh read, and anything else found there asks. Before the
            // first read, or after an undo whose result was not observed, nothing is claimed.
            ObservedStage = _messageHistoryBoundaryKnown ? new(_messageRevertBoundary) : null,
        };
        bool Owns(SessionControlOrigin candidate) => ReferenceEquals(candidate, origin)
            && OwnsComposerSubmission(basis.Binding, owner);
        bool CanStart(SessionControlOrigin candidate) => Owns(candidate) && ReferenceEquals(view, _composerView)
            && !_isComposing && OpenCodeComposerInputEvidence.StillCurrent(input, view.InputEvidence)
            && controller.Snapshot.Token == basis.Token && !HasPendingNativeAction();
        return new(origin, basis, null, CanStart, Owns);
    }

    // UI/publication boundary only; never pass this source-locking liveness check into Core.
    private static bool HasLiveComposerSendOrigin(OpenCodeComposerSendContext context)
        => !context.Origin.Source.IsRevoked && context.OwnsOperation(context.Origin);

    private Task SubmitEnhancedComposerAsync(OpenCodeComposerToken token, string? delivery = null)
        => RunComposerSendWorkflowAsync(token, enhanced: true, delivery);

    private async Task RunComposerSendWorkflowAsync(OpenCodeComposerToken token, bool enhanced, string? delivery = null,
        RetainedSessionOperation? resendOperation = null)
    {
        var controller = _composerController;
        var view = _composerView;
        if (!_pageActive || controller is null || view is null || _isSending || _composerPickerPending || _composerAgentApplyPending || IsChildComposerSession
            || HasPendingNativeAction() || !view.PrepareSubmission()) return;
        var input = view.InputEvidence;
        if (!input.IsClean || controller.Snapshot.Token != token) return;
        var capturedBinding = _composerBinding;
        if (capturedBinding is null || !OwnsComposerBinding(capturedBinding)) return;
        if (_agentSelector.HasPendingSelection && resendOperation is null)
        {
            _composerAgentApplyPending = true;
            try
            {
                UpdateComposerButtons();
                RefreshComposerView();
                if (!await _agentSelector.ApplyPendingSelectionAsync(IsComposerSessionWorking(capturedBinding.SessionId))) return;
            }
            finally
            {
                _composerAgentApplyPending = false;
                if (_pageActive) UpdateComposerButtons();
                RefreshComposerView();
            }
            // A switch owns its own shared lease. It must finish before local submission begins;
            // navigation, draft edits, IME activity or a replacement view invalidate this gesture.
            if (!ReferenceEquals(controller, _composerController) || !ReferenceEquals(view, _composerView)
                || !ReferenceEquals(capturedBinding, _composerBinding) || !OwnsComposerBinding(capturedBinding)
                || IsChildComposerSession || _isSending || _composerPickerPending || HasPendingNativeAction()
                || !view.PrepareSubmission() || !OpenCodeComposerInputEvidence.StillCurrent(input, view.InputEvidence)
                || controller.Snapshot.Token != token || _isComposing) return;
        }
        var localOwner = BeginLocalAgentSubmission();
        _isSending = true;
        OpenCodeComposerSendContext? context = null;
        OpenCodeComposerSubmitOutcome outcome = new OpenCodeComposerSubmitOutcome.NotStarted();
        var eventCoverage = CaptureHealthyEventStream();
        try
        {
            var basis = controller.CaptureDraft(token, resendOperation is not null ? resendOperation.Prompt?.Delivery : delivery ?? RequestedComposerDelivery);
            if (basis is null) return;
            var binding = basis.Binding;
            var recentSource = binding.Source.Identity;
            if ((basis.ServerCommand is not null || basis.HasFiles) != enhanced) return;
            context = CreateComposerSendContext(controller, view, basis, input, localOwner) with { ResendOperation = resendOperation };
            var origin = context.Origin;
            if (!HasLiveComposerSendOrigin(context) || !context.CanStart(origin)) return;
            BeginMessageHistoryWorkflow(localOwner);
            UpdateComposerButtons();
            RefreshComposerView();
            using var lifetime = CreateOperationToken(binding.Source);
            // Legacy HTTP retains the original session cancellation policy. Local finalization and
            // the dialog additionally observe page/source lifetime, as they did before this adapter.
            var transportCancellation = _sessionCts?.Token ?? CancellationToken.None;
            while (true)
            {
                outcome = enhanced
                    ? await controller.SubmitAsync(context, lifetime.Token, view.HandoffAcceptedDraftAsync,
                        model => _ = OpenCodeRecentModels.Shared.RecordSuccessfulUseAsync(recentSource, model?.ProviderId, model?.Id))
                    : await SendLegacyAttemptAsync(context, transportCancellation,
                        model => _ = OpenCodeRecentModels.Shared.RecordSuccessfulUseAsync(recentSource, model?.ProviderId, model?.Id));
                if (outcome is OpenCodeComposerSubmitOutcome.PromptAccepted or OpenCodeComposerSubmitOutcome.CommandAcknowledged
                    && ReferenceEquals(capturedBinding, _composerBinding) && OwnsComposerBinding(capturedBinding))
                    _agentSelector.CompletePendingSelection();
                if (!HasLiveComposerSendOrigin(context)) return;
                if (outcome is not OpenCodeComposerSubmitOutcome.ConfirmationRequired required) break;
                var question = required.Question;
                if (outcome.MutationStarted || !ReferenceEquals(question.Origin, origin)
                    || !ReferenceEquals(question.Basis, basis) || !context.CanStart(origin)) return;
                // Only reached when the coordinator would not commit the staged undo unasked: the undo restored
                // files, a server command is being sent, or the stage is not the one this page was showing.
                var presentation = OpenCodeContinuationPresentation.Describe(origin, question.ObservedState.Revert,
                    basis.ServerCommand is not null, question);
                _nativeDialogPending = true;
                OpenCodeContinuationResult answer;
                try { answer = await OpenCodeComposerContinuationDialog.ShowAsync(XamlRoot, presentation, lifetime.Token); }
                finally { _nativeDialogPending = false; }
                if (answer.Outcome != OpenCodeContinuationOutcome.Confirmed
                    || !ReferenceEquals(answer.Presentation, presentation)
                    || !ReferenceEquals(answer.Presentation.Basis, question)
                    || !view.PrepareSubmission() || !HasLiveComposerSendOrigin(context) || !context.CanStart(origin)) return;
                // A new gesture permits only a fresh pre-start read with this SAME origin/basis/owner.
                // This loop never repeats a mutation attempt; changed drafts need a new Send gesture.
                context = context with { Consent = question.ConsentToUse };
            }
            if (!enhanced && outcome is OpenCodeComposerSubmitOutcome.PromptAccepted)
            {
                try
                {
                    await controller.FinalizeAcceptedLegacyDraftAsync(basis.Token, binding,
                        () => context.OwnsOperation(origin), lifetime.Token, view.HandoffAcceptedDraftAsync);
                }
                catch (Exception) { /* Local clearing failure cannot rewrite an accepted receipt. */ }
            }
            if (!HasLiveComposerSendOrigin(context)) return;
            var resetHistory = outcome.Effects?.Revert is OpenCodeComposerRevertEvidence.StagedPromptAccepted
                or OpenCodeComposerRevertEvidence.Unresolved;
            EndMessageHistoryWorkflow(localOwner, resetHistory);
            if (!HasLiveComposerSendOrigin(context)) return;
            switch (outcome)
            {
                case OpenCodeComposerSubmitOutcome.PromptAccepted accepted:
                    if (outcome.Recovery is { ReceiptInInbox: false })
                        SetConnectionState(ConnectionState.Connected); // A durable message may already have completed; admission never invents running/completion from history.
                    else PublishComposerReceipt(binding.SessionId, accepted.Receipt);
                    break;
                case OpenCodeComposerSubmitOutcome.CommandAcknowledged:
                    Motion.ActionFeedback.Success(SendStopButton, "服务器已确认命令回调；不代表模型执行完成");
                    break;
                case OpenCodeComposerSubmitOutcome.Rejected:
                    ShowMessage(InfoBarSeverity.Warning, "提交未被接纳", "服务器拒绝了此次提交；草稿已保留。");
                    break;
                case OpenCodeComposerSubmitOutcome.NotStarted:
                    ShowMessage(InfoBarSeverity.Informational, "未发送", "提交未开始；请检查当前会话与保护状态，草稿已保留。");
                    break;
                case OpenCodeComposerSubmitOutcome.Unknown:
                    if (outcome.Recovery is null) ShowMessage(InfoBarSeverity.Warning, "提交结果未知", "草稿已保留；不会自动重试，也不会解除未确认结果的保护。");
                    break;
            }
            if (outcome.Recovery is { } recovery) ShowSessionOperationRecovery(origin, recovery);
            if (outcome.Effects?.Revert == OpenCodeComposerRevertEvidence.Unresolved && outcome.Recovery is null)
                ShowMessage(InfoBarSeverity.Warning, "撤回影响尚未确认", "提交结果与撤回影响分别记录；需要重新读取会话。读取不会解除未知结果保护，不会自动重试。");
            // Native session.inbox.enqueued/delivered invalidate the authoritative history;
            // permission/form events invalidate their snapshots. The stream owns that refresh,
            // rather than racing a second identical action-triggered request against it.
            // Unknown/command/revert outcomes and any connection gap retain the explicit read.
            if (outcome is not OpenCodeComposerSubmitOutcome.PromptAccepted || resetHistory
                || !HasContinuousEventCoverage(eventCoverage))
                await RefreshMessagesAsync(forceFollow: outcome is OpenCodeComposerSubmitOutcome.PromptAccepted,
                    explicitRefresh: resetHistory);
            else ScrollToBottom(animated: false);
        }
        catch (Exception)
        {
            if (context is not null && HasLiveComposerSendOrigin(context))
                ShowMessage(InfoBarSeverity.Warning, "发送流程未完成", "请重新检查当前会话；不会自动重试，也不会解除保护。");
        }
        finally
        {
            if (context is not null && HasLiveComposerSendOrigin(context))
                EndMessageHistoryWorkflow(localOwner, outcome.Effects?.Revert is
                    OpenCodeComposerRevertEvidence.StagedPromptAccepted or OpenCodeComposerRevertEvidence.Unresolved);
            if (EndLocalAgentSubmission(localOwner))
            {
                _isSending = false;
                if (_pageActive) UpdateComposerButtons();
                RefreshComposerView();
            }
        }
    }

    private async Task<OpenCodeComposerSubmitOutcome> SendLegacyAttemptAsync(
        OpenCodeComposerSendContext context, CancellationToken ct, Action<SessionControlModelRef?>? promptAccepted = null)
    {
        var origin = context.Origin;
        var basis = context.Basis;
        var controller = _composerController;
        if (controller is null) return new OpenCodeComposerSubmitOutcome.NotStarted();
        var operation = context.ResendOperation?.OperationId ?? Guid.NewGuid();
        var started = false;
        var settled = false;
        var retained = false;
        SessionControlContinuationPermit? permit = null;
        OpenCodeOperationRecoveryResult? recovery = null;
        RetainedSessionOperation? sentOperation = null;
        var invalidIdentity = false;
        OpenCodeComposerSubmitOutcome outcome = new OpenCodeComposerSubmitOutcome.NotStarted();
        try
        {
            var preparedPrompt = await controller.PrepareDraftPromptAsync(basis, ct, context.ResendOperation);
            if (preparedPrompt is null) return outcome;
            var identity = new PromptSubmissionIdentity(preparedPrompt.Id, preparedPrompt.PayloadFingerprint)
                { TextFingerprint = preparedPrompt.TextFingerprint, Delivery = preparedPrompt.Delivery };
            // This is the actual shared gate, not merely a foreign same-scope lease.
            using var lease = await OpenCodeInteractionGate.Shared.EnterAsync(origin.Source.Identity, origin.SessionId, ct);
            bool CanStart(SessionControlOrigin o) => context.OwnsOperation(o) && context.CanStart(o);
            if (!CanStart(origin)) return outcome;
            var prepared = context.ResendOperation is null
                ? await _sessionControls.PrepareContinuationAsync(origin, lease, basis.Draft,
                    context.Consent, CanStart, ct, ComposerSubmissionKind.Prompt)
                : new SessionControlContinuationPreparation(SessionControlStatus.NoStage, null, null, null);
            permit = prepared.Permit;
            if (prepared.Status == SessionControlStatus.ConfirmationRequired && prepared.State is not null)
                return new OpenCodeComposerSubmitOutcome.ConfirmationRequired(new(origin, basis, prepared.State, prepared.RequiredConsent));
            if (!(prepared.Status == SessionControlStatus.NoStage || prepared.Status == SessionControlStatus.Ready && permit is not null)
                || (context.ResendOperation is { } resend ? !lease.CanBeginPromptResend(resend, identity)
                    : lease.GetAgentSwitchProtection() is not null || lease.GetComposerSubmissionProtection() is not null
                        || lease.GetSessionControlProtection() is not null)) return outcome;
            try
            {
                var sentModel = prepared.State?.Model;
                var receipt = await basis.Binding.Client.SendPreparedPromptGuardedAsync(preparedPrompt, Start, ct);
                outcome = new OpenCodeComposerSubmitOutcome.PromptAccepted(receipt);
                try { promptAccepted?.Invoke(sentModel); }
                catch (Exception) { /* Local usage tracking cannot rewrite admission. */ }
            }
            catch (OpenCodeApiException error) when (started && error.StatusCode is 400 or 401 or 403 or 404 or 409)
            { outcome = new OpenCodeComposerSubmitOutcome.Rejected(); invalidIdentity = error.StatusCode == 409; }
            catch (Exception)
            { outcome = started ? new OpenCodeComposerSubmitOutcome.Unknown() : new OpenCodeComposerSubmitOutcome.NotStarted(); }
            if (started && sentOperation?.Control is not null)
            {
                try
                {
                    // Generic 4xx cannot prove that rollback had no effect. Only valid prompt admission
                    // permits successful continuation settlement; all other staged results stay unknown.
                    var status = outcome is OpenCodeComposerSubmitOutcome.PromptAccepted
                        ? NotificationInteractionStatus.Succeeded : NotificationInteractionStatus.OutcomeUnknown;
                    origin.Source.TryExecute(CancellationToken.None, () =>
                    {
                        if (sentOperation.Composer is not null) lease.CompleteComposerContinuation(operation, status, status);
                        else lease.CompleteSessionControl(operation, status);
                        if (invalidIdentity) lease.InvalidatePromptIdentity(operation);
                        settled = true;
                    });
                }
                catch (Exception) { /* Keep acceptance separate from unresolved protection. */ }
            }
            if (started && outcome is OpenCodeComposerSubmitOutcome.Unknown
                || started && lease.GetRetainedOperation() is { } pending && OpenCodeOperationRecovery.IsPrompt(pending))
            {
                var readOperation = lease.GetRetainedOperation() ?? sentOperation;
                OpenCodeClient? reader = null;
                origin.Source.TryExecute(CancellationToken.None, () => reader = origin.Source.CreateClient());
                if (reader is not null && readOperation is not null && OpenCodeOperationRecovery.IsPrompt(readOperation))
                {
                    using (reader) recovery = lease.GetRetainedOperation() is null
                        ? await OpenCodeOperationRecovery.ReadUnprotectedPromptAsync(lease, reader, origin.Source.Identity, origin.SessionId, readOperation, origin.Source.RevocationToken)
                        : await OpenCodeOperationRecovery.ReadAndResolveAsync(lease, reader, origin.Source.Identity, origin.SessionId, readOperation, origin.Source.RevocationToken);
                    if (recovery.Status == OpenCodeOperationRecoveryStatus.Matched && recovery.Receipt is { } observed)
                    { outcome = new OpenCodeComposerSubmitOutcome.PromptAccepted(observed); settled = true; }
                }
            }
            retained = started && lease.GetSessionControlProtection() is not null;
            if (started && (invalidIdentity || outcome is OpenCodeComposerSubmitOutcome.PromptAccepted
                || outcome is OpenCodeComposerSubmitOutcome.Rejected && !retained)) controller.CompletePromptIdentity(operation);
            if (started && !context.OwnsOperation(origin)) outcome = new OpenCodeComposerSubmitOutcome.OriginLost();

            bool Start(Action transport) => controller.TryStartLegacySend(context, lease, () =>
            {
                if (started) return false;
                if (context.ResendOperation is { } resendOperation)
                {
                    if (!lease.TryBeginPromptResend(resendOperation, identity)) return false;
                    Send(); return true;
                }
                if (lease.GetAgentSwitchProtection() is not null || lease.GetComposerSubmissionProtection() is not null
                    || lease.GetSessionControlProtection() is not null) return false;
                if (permit is not null)
                    return _sessionControls.TryStartContinuation(permit, lease, operation, basis.Draft, null, CanStart, Send, ct, identity);
                Send(); // Original unstaged legacy policy: NO newly installed shared protection.
                return true;
                void Send()
                {
                    started = true;
                    controller.RememberPrompt(basis, preparedPrompt, lease, operation);
                    sentOperation = lease.GetRetainedOperation() ?? new(new(operation, ComposerSubmissionKind.Prompt) { Prompt = identity }, null);
                    transport();
                }
            }, ct);
        } // Lease always ends before returning a question, UI, handoff, receipt or refresh.
        catch (Exception)
        {
            if (outcome is not (OpenCodeComposerSubmitOutcome.PromptAccepted or OpenCodeComposerSubmitOutcome.OriginLost))
                outcome = started ? new OpenCodeComposerSubmitOutcome.Unknown() : new OpenCodeComposerSubmitOutcome.NotStarted();
            if (started && permit is not null) retained = true;
        }
        return outcome with { MutationStarted = started, Recovery = recovery,
            Effects = OpenCodeComposerController.PromptReadEffects(recovery,
                OpenCodeComposerController.DescribeSendEffects(permit, started, outcome, settled, retained)) };
    }

    private Task SendPromptAsync(string? delivery = null)
    {
        if (!SourceReady || _selectedSessionId is null || _isSending || _sessionMissing || _composerController is null
            || _composerView is null || _composerPickerPending || HasPendingNativeAction() || !_composerView.PrepareSubmission())
            return Task.CompletedTask;
        var submitted = _composerController.Snapshot;
        if (!submitted.IsActive || submitted.IsBusy || submitted.SelectedCommand is not null || submitted.Attachments.Count != 0)
            return Task.CompletedTask;
        if (string.IsNullOrWhiteSpace(submitted.Text))
        {
            ShowMessage(InfoBarSeverity.Informational, "未发送", "输入为空（仅空白字符）；请输入内容后再发送。");
            Composer.Focus(FocusState.Programmatic);
            return Task.CompletedTask;
        }
        return RunComposerSendWorkflowAsync(submitted.Token, enhanced: false, delivery);
    }

    private void PublishComposerReceipt(string sessionId, OpenCodeInboxUser receipt)
    {
        OnComposerPromptAdmitted(sessionId, receipt);
        if (_historyExecutionRebaseline) _historyAcceptedPromptId = receipt.Id;
        if (receipt.Id is { Length: > 0 } id && !_pendingAckIds.Contains(id))
        {
            _pendingAckIds.Add(id);
        }
        UpdateWaitingText();
        SetConnectionState(ConnectionState.Connected);
        RaiseSessionTracked(sessionId, OpenCodeSessionTrackReason.PromptSent);
        MarkWorking(sessionId);
    }

}
