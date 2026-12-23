using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode.Pages;

public sealed partial class OpenCodePage
{
    private readonly OpenCodeSessionControlCoordinator _sessionControls = new(OpenCodeInteractionGate.Shared);
    private sealed record NativeActionOwner(OpenCodeComposerClientActionTicket Ticket, SessionControlOrigin Origin,
        SessionControlDraft Draft, Guid OperationId, OpenCodeComposerInputEvidence Input);
    private volatile NativeActionOwner? _nativeActionOwner;
    private long _nativeActionSequence;
    private bool _nativeDialogPending;
    private OpenCodeDraftEditorDialog? _nativeEditor;
    private OpenCodeComposerClientActionTicket? _nativeEditorTicket;
    private bool _applyingNativeText;
    private Guid? _newSessionOperation;
    private sealed record ModelPickerBasis(NativeActionOwner Owner, SessionControlState State,
        SessionControlModels Catalog, SessionControlDefaultModel? Inherited, bool DeferSelection = false);
    private sealed record DeferredModelPickerBasis(NativeActionOwner Owner);

    // These callbacks execute inside Source/controller guards. Field comparisons only: no XAML/App.
    private bool OwnsNativeOperation(NativeActionOwner owner, SessionControlOrigin origin)
        => ReferenceEquals(_nativeActionOwner, owner) && ReferenceEquals(owner.Origin, origin)
        && OwnsComposerBinding(owner.Ticket.Binding);

    private bool CanPublishNativeOperation(NativeActionOwner owner)
        => !owner.Origin.Source.IsRevoked && OwnsNativeOperation(owner, owner.Origin);

    private bool CanStartNativeAction(NativeActionOwner owner, SessionControlOrigin origin)
        => OwnsNativeOperation(owner, origin) && !_isComposing
        && _composerView is { } view && OpenCodeComposerInputEvidence.StillCurrent(owner.Input, view.InputEvidence)
        && _composerController?.OwnsClientAction(owner.Ticket) == true;

    private bool HasPendingNativeAction()
        => _nativeActionOwner is not null || _nativeDialogPending || _newSessionCreatePending
        || _composerController?.Snapshot.ClientIntent is not null;

    // Non-blocking display probe only. The actual sender/Stop rechecks the exact slots under its lease.
    private bool NativeSendStopDisplayAllowed()
        => !HasPendingNativeAction() && _source is { IsRevoked: false } source
        && (_selectedSessionId is { } id
            ? OpenCodeInteractionGate.Shared.TryPeekComposerSubmissionProtection(source.Identity, id, out _, out var allowed) && allowed
            : _newSessionDraftActive); // Blank tab: Send only requests creation; the new session is re-probed before sending.

    private void InvalidateNativeActionIfBindingLost()
    {
        if (_nativeActionOwner is { } owner && !OwnsComposerBinding(owner.Ticket.Binding))
            _nativeActionOwner = null;
        CheckNativeEditorOwnership();
    }

    private void CheckNativeEditorOwnership()
    {
        if (_applyingNativeText || _nativeEditorTicket is null) return;
        void Check()
        {
            if (!_applyingNativeText && _nativeEditorTicket is { } ticket
                && (_composerController?.OwnsClientAction(ticket) != true || !OwnsComposerBinding(ticket.Binding)))
                _nativeEditor?.MarkStale();
        }
        // Snapshot publication may be inside TextChanging. Never mutate the visual tree there.
        DispatcherQueue.TryEnqueue(Check);
    }

    private void DispatchClientAction(OpenCodeComposerClientActionTicket ticket)
        => _ = RunClientActionAsync(ticket);

    private async Task RunClientActionAsync(OpenCodeComposerClientActionTicket ticket, bool variantOnly = false,
        Microsoft.UI.Xaml.FrameworkElement? anchor = null, OpenCodeModelChoiceKey? selectedChoice = null,
        string? rollbackMessageId = null)
    {
        if (_composerController is null || _composerView is null) return;
        if (_nativeActionOwner is not null || _nativeDialogPending || !_composerController.OwnsClientAction(ticket))
        { _composerController.CompleteClientAction(ticket); return; }
        if (!_composerView.PrepareClientTextApplication() || !_composerView.InputEvidence.IsClean
            || _composerController.CaptureDraft(ticket.Token) is not { } basis)
        { _composerController.CompleteClientAction(ticket); return; }
        var input = _composerView.InputEvidence;
        var snapshot = _composerController.Snapshot;
        var origin = new SessionControlOrigin(ticket.Binding.Source, ticket.Binding.Revision, ticket.Binding.SessionId,
            ++_nativeActionSequence)
        {
            PreviouslyKnownUnresolvedChildSessionIds = _historyUnresolvedChildren,
            LocalSubmissionInProgress = _isSending,
        };
        var owner = new NativeActionOwner(ticket, origin, basis.Draft, Guid.NewGuid(), input);
        _nativeActionOwner = owner;
        UpdateComposerButtons();
        RefreshComposerView();
        try
        {
            using var cancellation = CreateOperationToken(ticket.Binding.Source);
            if (!CanPublishNativeOperation(owner) || !CanStartNativeAction(owner, origin)) return;
            switch (ticket.Kind)
            {
                case OpenCodeComposerClientActionKind.NewSession:
                    // Navigation intent only: the existing hook defers the blank tab until this action settles.
                    RequestNewSessionTab();
                    break;
                case OpenCodeComposerClientActionKind.ChooseSession:
                    // /session and /sessions return to the pinned home/session list after native ownership settles.
                    DispatcherQueue.TryEnqueue(ShowHomePage);
                    break;
                case OpenCodeComposerClientActionKind.ChooseAgent:
                    // §7: opens the agent picker dialog; switching still requires its own explicit 切换 gesture and
                    // runs through the selector's existing AgentSwitchCoordinator flow (origin, operationId, unknown).
                    _agentSelector.OpenSelection();
                    break;
                case OpenCodeComposerClientActionKind.ChooseModel:
                    await ChooseNativeModelAsync(owner, cancellation.Token, variantOnly, anchor, selectedChoice);
                    break;
                case OpenCodeComposerClientActionKind.Undo:
                case OpenCodeComposerClientActionKind.Redo:
                    await RunNativeRollbackAsync(owner, cancellation.Token, rollbackMessageId);
                    break;
                case OpenCodeComposerClientActionKind.EditDraft:
                    QueueFullScreenComposer(ticket);
                    break;
                case OpenCodeComposerClientActionKind.SideQuestion:
                    // A9: only asks for the question; the generate request then runs detached from this action.
                    await AskNativeSideQuestionAsync(owner, snapshot.SendText);
                    break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (CanPublishNativeOperation(owner))
                ShowMessage(InfoBarSeverity.Warning, "操作未完成", "未自动重试；草稿与已有保护保持不变。请重新检查当前状态。");
        }
        finally
        {
            _composerController.CompleteClientAction(ticket);
            if (ReferenceEquals(_nativeActionOwner, owner)) _nativeActionOwner = null;
            if (_pageActive) UpdateComposerButtons();
            RefreshComposerView();
        }
    }

    private async Task<T> ReadNativeAsync<T>(NativeActionOwner owner, Func<Task<T>> start, CancellationToken ct)
    {
        Task<T>? task = null;
        owner.Origin.Source.TryExecute(ct, () =>
        {
            if (CanStartNativeAction(owner, owner.Origin)) task = start();
        });
        if (task is null) throw new OperationCanceledException(ct);
        var result = await task;
        if (!CanStartNativeAction(owner, owner.Origin)) throw new OperationCanceledException(ct);
        return result;
    }

    private async Task<OpenCodeModelPickerPresentation?> ReadNativeModelsAsync(NativeActionOwner owner, CancellationToken ct)
    {
        if (IsComposerSessionWorking(owner.Origin.SessionId) || _agentSelector.HasPendingModel)
        {
            // The selector owns the directory's catalog; committing a choice performs a fresh
            // membership check and guarded subsequent-provider-turn mutation, even while running.
            var rows = _agentSelector.ModelChoices.Where(m => m.Id is not null && m.ProviderId is not null && m.Name is not null)
                .Select(m => new OpenCodeModelPickerRow(m.ProviderId!, m.Id!, m.Name!, null, m.Enabled == true,
                    m.Variants?.Where(v => v.Id is not null).Select(v => v.Id!).ToArray() ?? Array.Empty<string>(), null, m.DefaultVariant)).ToImmutableArray();
            OpenCodeModelCurrent current = _agentSelector.CurrentModel is { Id: { } id, ProviderId: { } provider } model
                ? new OpenCodeModelCurrent.Explicit(new(provider, id, model.Variant), rows.Any(r => r.ModelId == id && r.ProviderId == provider && r.Available))
                : new OpenCodeModelCurrent.Unknown();
            return new(owner.Origin.SessionId, rows, current, "接纳后影响后续模型回合；不会改动正在进行的模型请求。", new DeferredModelPickerBasis(owner));
        }
        var client = owner.Ticket.Binding.Client;
        var state = await ReadNativeAsync(owner, () => client.GetSessionControlStateAsync(owner.Origin.SessionId, ct), ct);
        var catalog = await ReadNativeAsync(owner, () => client.GetSelectableModelsAsync(state.Directory, ct), ct);
        SessionControlDefaultModel? inherited = null;
        if (state.Model is null)
            inherited = await ReadNativeAsync(owner, () => client.GetDefaultModelAsync(state.Directory, ct), ct);
        if (catalog.Directory != state.Directory || inherited is not null && inherited.Directory != state.Directory)
            return null;
        return PresentNativeModels(new(owner, state, catalog, inherited,
            IsComposerSessionWorking(owner.Origin.SessionId)));
    }

    private static OpenCodeModelPickerPresentation PresentNativeModels(ModelPickerBasis basis)
    {
        static OpenCodeModelChoiceKey Key(SessionControlModelRef m) => new(m.ProviderId, m.Id, m.Variant);
        OpenCodeModelCurrent current = basis.State.Model is { } explicitModel
            ? new OpenCodeModelCurrent.Explicit(Key(explicitModel), basis.Catalog.Models.Any(m => m.Offers(explicitModel)))
            : new OpenCodeModelCurrent.Inherited(basis.Inherited?.Model is { } inherited
                ? new(inherited.ProviderId, inherited.Id, null) : null);
        return new(basis.State.SessionId, basis.Catalog.Models.Select(m => new OpenCodeModelPickerRow(
            m.ProviderId, m.Id, m.Name, null, m.Enabled, m.Variants, null, m.DefaultVariant)).ToImmutableArray(), current,
            "仅影响之后的回合；确认前会重新读取，状态变化时需要重新选择。", basis);
    }

    private static bool MatchesDisplayedModel(ModelPickerBasis basis, SessionControlPreview fresh, SessionControlModelRef choice)
        => fresh.State.Fingerprint == basis.State.Fingerprint && fresh.Catalog?.Directory == basis.Catalog.Directory
        && fresh.Request.Model == choice
        && basis.Catalog.Models.SingleOrDefault(m => m.Offers(choice)) is { } displayed
        && fresh.Catalog.Models.SingleOrDefault(m => m.Offers(choice))?.Fingerprint == displayed.Fingerprint
        && fresh.Inherited?.Model?.Fingerprint == basis.Inherited?.Model?.Fingerprint;

    private async Task ChooseNativeModelAsync(NativeActionOwner owner, CancellationToken ct, bool variantOnly = false,
        Microsoft.UI.Xaml.FrameworkElement? anchor = null, OpenCodeModelChoiceKey? selectedChoice = null)
    {
        var sourceKey = owner.Ticket.Binding.Source.Identity;
        var presentation = await ReadNativeModelsAsync(owner, ct);
        if (presentation is null) return;
        if (selectedChoice is { } requested)
        {
            var state = new OpenCodeModelPickerState(presentation);
            if (!state.SelectModel(requested.ProviderId, requested.ModelId) || !state.SelectVariant(requested.Variant)) return;
            var confirmation = state.TryFreezeConfirmation();
            if (confirmation is not null) await CommitNativeModelAsync(owner, confirmation, ct, variantOnly);
            return;
        }
        await OpenCodeRecentModels.Shared.LoadAsync();
        if (ct.IsCancellationRequested || !CanPublishNativeOperation(owner) || !CanStartNativeAction(owner, owner.Origin)) return;
        _nativeDialogPending = true;
        OpenCodeModelPickerResult choice;
        try { choice = variantOnly
            ? await OpenCodeVariantPickerDialog.ShowAsync(XamlRoot, presentation, anchor)
            : await OpenCodeModelPickerDialog.ShowAsync(XamlRoot, presentation, () => ReadNativeModelsAsync(owner, ct), sourceKey, anchor: anchor,
                favoriteClient: owner.Ticket.Binding.Client,
                favoriteDirectory: presentation.Basis is ModelPickerBasis modelBasis ? modelBasis.Catalog.Directory : owner.Ticket.Binding.Slot?.Directory,
                favoriteCancellation: ct); }
        finally { _nativeDialogPending = false; }
        await CommitNativeModelAsync(owner, choice, ct, variantOnly);
    }

    private async Task CommitNativeModelAsync(NativeActionOwner owner, OpenCodeModelPickerResult choice, CancellationToken ct, bool variantOnly = false)
    {
        if (!CanStartNativeAction(owner, owner.Origin) || choice.Outcome != OpenCodeModelPickerOutcome.Confirmed
            || choice.Choice is not { } key) return;
        if (choice.Presentation?.Basis is DeferredModelPickerBasis deferred && ReferenceEquals(deferred.Owner, owner))
        {
            var state = new OpenCodeModelPickerState(choice.Presentation);
            if (state.SelectModel(key.ProviderId, key.ModelId) && state.SelectVariant(key.Variant))
                _agentSelector.SelectPendingModel(new() { Id = key.ModelId, ProviderId = key.ProviderId, Variant = key.Variant });
            return;
        }
        if (choice.Presentation?.Basis is not ModelPickerBasis basis || !ReferenceEquals(basis.Owner, owner)) return;
        var model = new SessionControlModelRef(key.ModelId, key.ProviderId, key.Variant);
        if (basis.DeferSelection || IsComposerSessionWorking(owner.Origin.SessionId) || _agentSelector.HasPendingModel)
        {
            // The selector persists this choice now using the same guarded subsequent-turn route.
            _agentSelector.SelectPendingModel(new() { Id = key.ModelId, ProviderId = key.ProviderId, Variant = key.Variant });
            return;
        }
        var fresh = await _sessionControls.PreviewAsync(owner.Origin, new(SessionControlKind.SwitchModel, model), owner.Draft,
            o => CanStartNativeAction(owner, o), ct);
        if (!CanStartNativeAction(owner, owner.Origin)) return;
        if (fresh.Preview is not { } preview || !MatchesDisplayedModel(basis, preview, model))
        { ReportNativeControlStatus(SessionControlStatus.ConfirmationRequired); return; }
        var result = await _sessionControls.ConfirmAsync(preview, owner.OperationId, owner.Draft,
            o => CanStartNativeAction(owner, o), o => OwnsNativeOperation(owner, o), ct);
        if (!CanPublishNativeOperation(owner)) return;
        if (result.Recovery is { } recovery)
        {
            ShowSessionOperationRecovery(owner.Origin, recovery);
            return;
        }
        if (result.AcceptanceKnown)
        {
            Motion.ActionFeedback.Announce(_agentSelector, variantOnly ? "推理强度选择已接纳，仅影响之后的回合" : "模型选择已接纳，仅影响之后的回合");
            if (result.Observed is null) ShowMessage(InfoBarSeverity.Warning, "当前状态尚未读取", "选择已接纳，但当前显示状态未能重新读取；请检查连接后刷新。");
            _agentSelector.RefreshDisplay(); // Read-only status line re-reads the real session state.
        }
        else ReportNativeControlStatus(result.Status);
    }

    /// <summary>What 撤回 points at: the message, and what goes back into the input box.</summary>
    private sealed record RollbackTarget(string MessageId, string Text, bool HadAttachments);

    /// <summary>How many older pages /undo may read while it looks for the user's last message (100 rows each).</summary>
    private const int RollbackTargetPageBudget = 50;

    /// <summary>
    /// 撤回 / 恢复: files-free withdrawal goes directly; possible/unknown file restoration asks first. The server's
    /// answer (or, when it is missing, the session's own state) says what happened. 恢复 stays without a dialog.
    /// <paramref name="messageId"/> is the bubble whose menu was used; null is /undo, which takes the newest
    /// message the user sent himself.
    /// </summary>
    private async Task RunNativeRollbackAsync(NativeActionOwner owner, CancellationToken ct, string? messageId = null)
    {
        var undo = owner.Ticket.Kind == OpenCodeComposerClientActionKind.Undo;
        var running = IsComposerSessionWorking(owner.Origin.SessionId) || _isSending;
        RollbackTarget? target = null;
        SessionRevertRequest request;
        if (undo)
        {
            target = messageId is null ? await FindRollbackTargetAsync(owner) : DescribeRollbackTarget(messageId);
            if (target is null) return; // Said by the search, or the page moved on.
            // The run is stopped only when he was told it would be: the menu item reads 停止运行并撤回 while the page
            // shows a run, /undo always stops first (its description says so), and after the notice
            // "会话正在运行。再点一次会先停止运行。" the next menu 撤回 in this session does what that sentence said.
            request = new(SessionControlKind.StageRevert, target.MessageId, StopFirst: running,
                StopIfBusy: messageId is null || HasLeaveToStopRun(owner.Origin.SessionId));
        }
        else
        {
            // 恢复 never stops a run. The server would refuse; the page says so without asking it.
            if (running) { ShowRollbackNotice(OpenCodeRollbackCopy.RedoWhileRunning); return; }
            if (_messageHistoryBoundaryKnown && !_messageHistoryNeedsState && _messageRevertBoundary is null)
            { ShowRollbackNotice(OpenCodeRollbackCopy.NothingStaged); return; }
            request = new(SessionControlKind.ClearRevert);
        }
        var result = await _sessionControls.RevertAsync(owner.Origin, request, owner.OperationId,
            origin => OwnsNativeOperation(owner, origin), ct,
            (decision, cancellation) => ChooseRollbackFilesAsync(owner, decision, cancellation));
        if (!CanPublishNativeOperation(owner)) return; // Another session or tab is on screen: nothing is said there.
        if (result.Status == SessionRevertStatus.Cancelled) return;
        if (undo)
            _rollbackStopLeave = messageId is not null && result is { Status: SessionRevertStatus.NotDone, Cause: SessionRevertCause.Busy, Stopped: false }
                ? new(owner.Origin.SessionId, _sessionGeneration) : null; // A 撤回 that went through, or failed otherwise, ends the leave.
        await PublishRollbackAsync(request, result, target, text => TryApplyNativeText(owner, text));
    }

    private async Task<SessionRevertFileChoice> ChooseRollbackFilesAsync(NativeActionOwner owner,
        SessionRevertFileDecision decision, CancellationToken ct)
    {
        async Task<SessionRevertFileChoice> ShowAsync()
        {
            if (ct.IsCancellationRequested || !CanPublishNativeOperation(owner)) return SessionRevertFileChoice.Cancelled;
            _nativeDialogPending = true;
            UpdateComposerButtons(); RefreshComposerView();
            try { return await OpenCodeRollbackConfirmationDialog.ShowAsync(XamlRoot, decision, ct); }
            finally
            {
                _nativeDialogPending = false;
                if (_pageActive) UpdateComposerButtons();
                RefreshComposerView();
            }
        }
        if (DispatcherQueue.HasThreadAccess) return await ShowAsync();
        var completion = new TaskCompletionSource<SessionRevertFileChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!DispatcherQueue.TryEnqueue(async () =>
        {
            try { completion.TrySetResult(await ShowAsync()); }
            catch (Exception e) { completion.TrySetException(e); }
        })) return SessionRevertFileChoice.Cancelled;
        return await completion.Task.WaitAsync(ct);
    }

    /// <summary>
    /// The notice "会话正在运行。再点一次会先停止运行。" was shown for a menu 撤回 in this session: the page had not
    /// shown the run the server refused for. It is forgotten when a 撤回 goes through, when another session is opened,
    /// and when the page has seen that run and seen it end (from then on the menu's own label is right again).
    /// </summary>
    private sealed class RollbackStopLeave(string sessionId, int generation)
    {
        internal readonly string SessionId = sessionId;
        internal readonly int Generation = generation;
        internal bool SawRun;
    }
    private RollbackStopLeave? _rollbackStopLeave;

    private bool HasLeaveToStopRun(string sessionId)
        => _rollbackStopLeave is { } leave && leave.SessionId == sessionId && leave.Generation == _sessionGeneration;

    // Called with what the Send/Stop button was just drawn from: the page's own picture of the selected session.
    partial void ObserveRollbackRun(bool working)
    {
        ObserveRevertBarRun(working); // The bar's 恢复 is refused while the session runs.
        if (_rollbackStopLeave is not { } leave) return;
        if (leave.SessionId != _selectedSessionId || leave.Generation != _sessionGeneration) _rollbackStopLeave = null;
        else if (working) leave.SawRun = true;
        else if (leave.SawRun) _rollbackStopLeave = null;
    }

    private RollbackTarget DescribeRollbackTarget(string messageId)
    {
        var message = MergeMessageHistory().Find(candidate => candidate.Id == messageId);
        return new(messageId, message?.Text ?? string.Empty,
            message is not null && OpenCodeUserAttachments.FromMessage(message).Count > 0);
    }

    /// <summary>
    /// /undo: the newest message the user sent himself, in the history on screen (already cut at a staged
    /// boundary, so a second /undo steps one further back). When the loaded rows hold none, older pages are read,
    /// one at a time, until one is found, the history ends, or a page cannot be read; it never loops on a failure.
    /// </summary>
    private async Task<RollbackTarget?> FindRollbackTargetAsync(NativeActionOwner owner)
    {
        for (var pages = 0; ; pages++)
        {
            if (!CanPublishNativeOperation(owner)) return null;
            if (!_messageHistoryBoundaryKnown || _messageHistoryNeedsState)
            { ShowRollbackNotice(OpenCodeRollbackCopy.HistoryNotLoaded); return null; }
            if (OpenCodeMessageRollbackPolicy.LatestRegularUserMessage(ProjectMessageHistory(MergeMessageHistory()),
                    OpenCodeConversationView.IsUserBubble) is { Id: { } id } found)
                return new(id, found.Text ?? string.Empty, OpenCodeUserAttachments.FromMessage(found).Count > 0);
            var cursor = _messageNextCursor;
            if (cursor is null)
            {
                // No older page. "Nothing to undo" is said only when the history is known to be all here: the chain
                // reached its end, or the session answered with no message at all.
                ShowRollbackNotice(_messageChainState switch
                {
                    MessagePaginationChainState.Exhausted => OpenCodeRollbackCopy.NothingToUndo,
                    MessagePaginationChainState.None when _messagesResponseEmpty => OpenCodeRollbackCopy.NothingToUndo,
                    MessagePaginationChainState.Stopped => OpenCodeRollbackCopy.OlderUnreadable,
                    _ => OpenCodeRollbackCopy.HistoryNotLoaded,
                });
                return null;
            }
            if (pages == RollbackTargetPageBudget) { ShowRollbackNotice(OpenCodeRollbackCopy.OlderUnreadable); return null; }
            await LoadOlderMessagesAsync();
            // One page that did not advance the chain (unreadable, or another read was under way) ends the search.
            if (!CanPublishNativeOperation(owner)) return null;
            if (cursor == _messageNextCursor)
            { ShowRollbackNotice(OpenCodeRollbackCopy.OlderUnreadable); return null; }
        }
    }

    private void ShowRollbackNotice((string Title, string Body) notice)
        => ShowMessage(InfoBarSeverity.Warning, notice.Title, notice.Body);

    /// <summary>
    /// One place decides what the user sees for an outcome, for the act itself and for a later re-read. Nothing here
    /// sends a request that changes the session. <paramref name="writeText"/> puts the withdrawn text into the input
    /// box when that is still possible; null (a re-read, long after the act) shows the text in a notice instead.
    /// </summary>
    private async Task PublishRollbackAsync(SessionRevertRequest request, SessionRevertResult result, RollbackTarget? target,
        Func<string, bool>? writeText)
    {
        var undo = request.Kind == SessionControlKind.StageRevert;
        switch (result.Status)
        {
            case SessionRevertStatus.OriginLost:
            case SessionRevertStatus.Cancelled:
                return;
            case SessionRevertStatus.Unknown:
                // Nobody knows. The boundary on screen is not trusted until the state is read again.
                _messageHistoryNeedsState = true;
                var unknown = OpenCodeRollbackCopy.Unknown(undo, result.Stopped);
                var pending = result.Pending!;
                _rollbackUnknownShown = (pending.OperationId, _sessionGeneration);
                ShowRollbackUnknownNotice(unknown.Title, unknown.Body, () =>
                {
                    if (_rollbackReread is not { IsCompleted: false }) _rollbackReread = RereadRollbackAsync(pending, target); // One read at a time.
                    return _rollbackReread;
                });
                return;
            case SessionRevertStatus.NotDone:
                var seconds = (int)Math.Round((_client?.SessionControlTimeout ?? TimeSpan.FromSeconds(30)).TotalSeconds);
                ShowRollbackNotice(OpenCodeRollbackCopy.NotDone(undo, result, seconds));
                if (result.StateKnown && result.Stage?.MessageId != _messageRevertBoundary)
                {
                    // The state read found another stage than the page shows (another client): show what is true.
                    ApplyRollbackBoundary(result.Stage?.MessageId);
                    await RefreshMessagesAsync(explicitRefresh: true);
                }
                else if (result.Cause == SessionRevertCause.MessageNotFound || _messageHistoryNeedsState)
                    await RefreshMessagesAsync(explicitRefresh: true);
                return;
        }
        ApplyRollbackBoundary(undo ? result.Stage?.MessageId ?? request.MessageId : null);
        OnRollbackStageObserved(result.Stage);
        if (!undo) Motion.ActionFeedback.Announce(Composer, OpenCodeRollbackCopy.DoneRedo);
        else if (target is not null)
        {
            // The text back in the input box is the visible result; a notice would only repeat it.
            if (writeText?.Invoke(target.Text) == true)
            {
                Motion.ActionFeedback.Announce(Composer, target.Text.Length == 0 ? OpenCodeRollbackCopy.DoneUndo : OpenCodeRollbackCopy.DoneUndoWithText);
                if (target.HadAttachments)
                    ShowMessage(InfoBarSeverity.Informational, OpenCodeRollbackCopy.AttachmentsTitle, OpenCodeRollbackCopy.AttachmentsBody);
            }
            else ShowNativeTextCandidate(target.Text, undone: true, target.HadAttachments);
        }
        await RefreshMessagesAsync(explicitRefresh: true);
    }

    /// <summary>
    /// The button on "结果未知": one read of the session state. It sends nothing that changes the session, and once
    /// the read answers, the outcome is known and the session's controls are free again.
    /// </summary>
    private Task? _rollbackReread;

    private async Task RereadRollbackAsync(SessionRevertPending pending, RollbackTarget? target)
    {
        bool Owns(SessionControlOrigin origin) => _pageActive && ReferenceEquals(_source, origin.Source)
            && origin.Revision == _sourceRevision && origin.SessionId == _selectedSessionId;
        if (!Owns(pending.Origin) || HasPendingNativeAction()) return;
        SessionRevertResult result;
        try { result = await _sessionControls.ResolveRevertAsync(pending, Owns); }
        catch (Exception) { return; }
        if (!Owns(pending.Origin)) return;
        if (result.Status != SessionRevertStatus.Unknown) DismissRollbackUnknownNotice(); // It has its answer now.
        await PublishRollbackAsync(pending.Request, result, target, writeText: null);
        if (_pageActive) UpdateComposerButtons();
    }

    private Task? _retainedRollbackSettlement;
    private (Guid OperationId, int SessionGeneration)? _rollbackUnknownShown;

    /// <summary>
    /// An unknown outcome must never stay invisible. A 撤回 / 恢复 whose reply was lost while this page showed another
    /// session (or while the app was offline) leaves its protection in the gate, and with it the session cannot
    /// send. Every time the page reads this session's messages it looks for such a protection (a probe, no request)
    /// and, when there is one, makes the one read that settles it: the boundary found is shown, or, when that read
    /// fails too, the "结果未知" notice with its button, once per visit of the session. Nothing here sends a request
    /// that changes the session.
    /// </summary>
    partial void OnMessageHistoryReadStarting(string sessionId)
    {
        if (!_pageActive || sessionId != _selectedSessionId || _source is not { IsRevoked: false } source) return;
        if (_nativeActionOwner is not null || _retainedRollbackSettlement is { IsCompleted: false } || _rollbackReread is { IsCompleted: false }) return;
        OnRetainedOperationReadStarting(sessionId);
        if (!OpenCodeInteractionGate.Shared.TryPeekRevertUnknown(source.Identity, sessionId, out var retained) || retained is null) return;
        _retainedRollbackSettlement = SettleRetainedRollbackAsync(
            new SessionControlOrigin(source, _sourceRevision, sessionId, ++_nativeActionSequence));
    }

    private async Task SettleRetainedRollbackAsync(SessionControlOrigin origin)
    {
        bool Owns(SessionControlOrigin candidate) => _pageActive && ReferenceEquals(_source, candidate.Source)
            && candidate.Revision == _sourceRevision && candidate.SessionId == _selectedSessionId;
        SessionRevertSettlement? settlement;
        try { settlement = await _sessionControls.SettleRetainedRevertAsync(origin, Owns); }
        catch (Exception) { return; }
        if (settlement is null || !Owns(origin) || _nativeActionOwner is not null) return;
        var (request, result) = (settlement.Request, settlement.Result);
        if (result.Status == SessionRevertStatus.Unknown)
        {
            // Said once per visit of the session; the next read of its messages tries again without a word.
            if (_rollbackUnknownShown == (result.OperationId, _sessionGeneration)) return;
        }
        else DismissRollbackUnknownNotice();
        var target = result.Status == SessionRevertStatus.Done && request.MessageId is { } staged ? DescribeRollbackTarget(staged) : null;
        await PublishRollbackAsync(request, result, target, writeText: null);
        if (_pageActive) UpdateComposerButtons();
    }

    /// <summary>UI seam: the notice with its one button (Pages/OpenCodePage.TranscriptMenu.cs).</summary>
    partial void ShowRollbackUnknownNotice(string title, string message, Func<Task> reread);
    partial void OnRetainedOperationReadStarting(string sessionId);
    partial void ObserveRollbackRun(bool working);
    partial void ObserveRevertBarRun(bool working);
    partial void DismissRollbackUnknownNotice();
    /// <summary>The stage the server reported for an accepted 撤回 (its file list), or null after 恢复.</summary>
    partial void OnRollbackStageObserved(SessionControlRevert? stage);

    private bool TryApplyNativeText(NativeActionOwner owner, string text)
    {
        if (_composerView?.PrepareClientTextApplication() != true || !CanStartNativeAction(owner, owner.Origin)) return false;
        _applyingNativeText = true;
        try
        {
            if (_composerController!.TryApplyClientText(owner.Ticket, text) is null) return false;
            _nativeEditorTicket = null; // Our successful application must not stale its own dialog.
            _composerView.RequestRender();
            return true;
        }
        finally { _applyingNativeText = false; }
    }

    private async Task EditNativeDraftAsync(NativeActionOwner owner, string initial)
    {
        var dialog = _nativeEditor = new OpenCodeDraftEditorDialog();
        _nativeEditorTicket = owner.Ticket;
        _nativeDialogPending = true;
        OpenCodeDraftEditorResult result;
        try
        {
            result = await dialog.ShowAsync(XamlRoot, initial, text => TryApplyNativeText(owner, text)
                ? OpenCodeDraftEditorApplyOutcome.Applied : OpenCodeDraftEditorApplyOutcome.Stale,
                Composer.SelectionStart, Composer.SelectionLength);
        }
        finally { _nativeDialogPending = false; _nativeEditor = null; _nativeEditorTicket = null; }
        if (result.Outcome == OpenCodeDraftEditorOutcome.Applied && OwnsComposerBinding(owner.Ticket.Binding))
            RestoreExpandedComposerSelection(owner.Ticket.Binding, dialog.SelectionStart, dialog.SelectionLength);
        if (result.RetainedText is { } retained && CanPublishNativeOperation(owner))
            ShowNativeTextCandidate(retained);
    }

    // A notice only when the text could not go back into the input box (the draft changed under the act, or a
    // command is selected). It shows the text so it stays in view; 恢复 also brings the message back.
    private void ShowNativeTextCandidate(string text, bool undone = false, bool hadAttachments = false)
    {
        if (!undone) { ShowMessage(InfoBarSeverity.Warning, "保留的文字候选（未写入草稿）", text); return; }
        if (text.Length == 0)
        {
            Motion.ActionFeedback.Announce(Composer, OpenCodeRollbackCopy.DoneUndo);
            if (hadAttachments) ShowMessage(InfoBarSeverity.Informational, OpenCodeRollbackCopy.AttachmentsTitle, OpenCodeRollbackCopy.AttachmentsBody);
            return;
        }
        // One notice: a second one would replace the text before it could be read.
        ShowMessage(InfoBarSeverity.Warning, OpenCodeRollbackCopy.TextNotRestored,
            hadAttachments ? text + "\n\n" + OpenCodeRollbackCopy.AttachmentsBody : text);
    }

    private void ReportNativeControlStatus(SessionControlStatus status)
        => ShowMessage(InfoBarSeverity.Warning, "操作未执行或尚未确认", status switch
        {
            SessionControlStatus.ConfirmationRequired => "会话、目标、模型或草稿已变化；请重新打开并明确确认，不会自动改选或重试。",
            SessionControlStatus.OutcomeUnknown => "结果未知，保护已保留；不会自动重试或解除。",
            SessionControlStatus.DefinitivelyRejected => "服务器明确拒绝了此次操作；草稿保持不变。",
            _ => "当前来源、执行状态或保护不允许操作；草稿保持不变。",
        });

    /// <summary>The server (its reply, or its state read afterwards) said where the session is staged: show that.</summary>
    private void ApplyRollbackBoundary(string? boundary)
    {
        ResetAcceptedHistoryProjection(boundary);
        _messageHistoryNeedsState = false;
    }

    // Accepted undo/redo, or owned staged-send effects (accepted OR unresolved). A reset does not
    // prove the current stage is empty, nor which cross-client boundary was committed.
    private void ResetAcceptedHistoryProjection(string? boundary, bool boundaryKnown = true)
    {
        var children = _historyUnresolvedChildren;
        ResetMessagePaginationState();
        _historyUnresolvedChildren = children; // Removed launch rows cannot prove their children finished.
        _messageRevertBoundary = boundary;
        _messageHistoryNeedsState = !boundaryKnown;
        _messageHistoryBoundaryKnown = boundaryKnown;
        _historyExecutionRebaseline = true;
        _historyAcceptedPromptId = null;
        InvalidateViewAcknowledgement(); // Does not erase unknown-attempt keys.
        // Cancel old ACK starters as well as GETs. Merely nulling their live snapshot could revive
        // a pre-epoch ACK when this same session publishes its next visible snapshot.
        CancelSessionOperations();
        _sessionCts = new CancellationTokenSource();
        if (_selectedSessionId is { } id)
        {
            _lastIdleBySession.Remove(id);
        }
        _conversationView.ClearMessages();
        UpdateEmptyState();
    }

    // L2 seams (OpenCodePage.NewSessionTab.cs): open the blank tab; arm the exact draft handoff before the created
    // session is bound; afterwards mirror it into the tab strip (the blank tab becomes that session's tab).
    partial void RequestNewSessionTab();
    partial void OnNativeSessionCreating(string sessionId);
    partial void OnNativeSessionCreated(string sessionId, OpenCodeComposerBinding? binding, OpenCodeComposerToken? token);

    private async Task CreateNativeSessionAsync(OpenCodePageSource source, OpenCodeClient client,
        Func<bool> canStart, Func<bool> ownsOperation, CancellationToken ct, OpenCodeBlankDraftPreferences? preferences = null)
    {
        if (preferences is null && _newSessionOperation is not null) return;
        if (preferences is not null && (preferences.BlankSlotId == Guid.Empty
            || _blankCreationResults.ContainsKey((source.Identity, preferences.BlankSlotId)))) return;
        var operation = Guid.NewGuid();
        _newSessionOperation = operation;
        var originBlank = preferences is not null && _blankTabs.TryGetValue(preferences.BlankSlotId, out var blank) ? blank : null;
        var originSlot = originBlank?.Slot;
        if (originSlot is not null) originSlot.CreateOperation = operation;
        Task<OpenCodeSessionInfo>? pending = null;
        try
        {
            source.TryExecute(ct, () =>
            {
                if (canStart())
                {
                    // Register BEFORE invoking transport. Draft edits, activation, close and epoch
                    // changes must never re-issue an uncertain create for the same stable blank.
                    if (preferences is not null) _blankCreationResults[(source.Identity, preferences.BlankSlotId)] = null;
                    pending = preferences is null ? client.CreateSessionAsync(null, ct)
                        : client.CreateSessionConfiguredAsync(preferences.Directory, preferences.Agent, preferences.Model, ct);
                }
            });
            if (pending is null) return;
            var session = await pending;
            if (preferences is not null)
            {
                _blankCreationResults[(source.Identity, preferences.BlankSlotId)] = session.Id;
                if (originSlot is not null) originSlot.CreatedSessionId = session.Id;
                RecordCreatedBlankSlot(source, preferences, session);
            }
            if (!ownsOperation() || source.IsRevoked || _newSessionOperation != operation) return;
            if (session.Id is { Length: > 0 } id)
            {
                SetConnectionState(ConnectionState.Connected);
                InsertSessionItemFirst(session);
                RefreshSessionStateUi();
                RaiseSessionTracked(id, OpenCodeSessionTrackReason.Created);
                if (ownsOperation())
                {
                    OnNativeSessionCreating(id);
                    OpenCodeComposerBinding? createdBinding = null;
                    OpenCodeComposerToken? createdToken = null;
                    await SwitchToSessionAsync(id, onBound: () =>
                    {
                        createdBinding = _composerBinding;
                        createdToken = _composerController?.Snapshot.Token;
                        if (preferences is not null) ConvertCreatedBlankTab(preferences.BlankSlotId, id, select: true);
                    }, forceDraftTransition: preferences is not null);
                    OnNativeSessionCreated(id, createdBinding, createdToken);
                    if (preferences is not null && _newSessionCreatedId is null && _pageActive
                        && ReferenceEquals(source, _source) && ReferenceEquals(client, _client) && !source.IsRevoked
                        && _selectedSessionId == id)
                        ShowMessage(InfoBarSeverity.Informational, "会话已创建，未发送", "草稿已保留；原输入归属已变化，请检查后明确发送。");
                }
            }
        }
        catch (Exception error)
        {
            if (preferences is not null && pending is not null && error is OpenCodeApiException { StatusCode: >= 400 and < 500 and not 408 })
                _blankCreationResults.Remove((source.Identity, preferences.BlankSlotId)); // Known rejection permits an explicit corrected attempt.
            if (ownsOperation() && !source.IsRevoked)
                ShowMessage(InfoBarSeverity.Warning, "创建会话未确认", pending is null
                    ? "未开始创建。" : "创建结果未确认；不会自动重试，请先检查会话列表。");
        }
        finally
        {
            if (originSlot?.CreateOperation == operation)
            {
                originSlot.CreateOperation = null;
                if (ReferenceEquals(_activeDraftSlot, originSlot)) _newSessionCreatePending = false;
            }
            if (_newSessionOperation == operation)
            {
                _newSessionOperation = null;
            }
        }
    }
}
