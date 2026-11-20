using System;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode.Pages;

public sealed partial class OpenCodePage
{
    private Task? _operationRecoveryRead;
    private (Guid OperationId, int SessionGeneration, OpenCodeOperationRecoveryStatus Status, bool ReadSucceeded)? _operationUnknownShown;

    private bool OwnsOperationRecovery(SessionControlOrigin origin)
        => _pageActive && ReferenceEquals(_source, origin.Source) && !origin.Source.IsRevoked
        && origin.Revision == _sourceRevision && origin.SessionId == _selectedSessionId;

    partial void OnRetainedOperationReadStarting(string sessionId)
    {
        if (!_pageActive || sessionId != _selectedSessionId || _source is not { IsRevoked: false } source
            || _nativeActionOwner is not null || _isSending || _operationRecoveryRead is { IsCompleted: false }) return;
        if (!OpenCodeInteractionGate.Shared.TryPeekRetainedOperation(source.Identity, sessionId, out var operation)) return;
        if (operation is null && _composerBinding is { } binding && _composerController?.GetPendingUnprotectedPrompt(binding) is { } plain)
        {
            _operationRecoveryRead = RereadUnprotectedPromptAsync(new(source, _sourceRevision, sessionId, ++_nativeActionSequence), plain);
            return;
        }
        if (operation is null || !OpenCodeOperationRecovery.CanRead(operation)) return;
        _operationRecoveryRead = RereadSessionOperationAsync(new(source, _sourceRevision, sessionId, ++_nativeActionSequence), operation, automatic: true);
    }

    private void OnSessionControlRecoveryReported(object? sender, SessionControlRecoveryReportedEventArgs args)
    {
        if (!OwnsOperationRecovery(args.Origin)) return;
        ShowSessionOperationRecovery(args.Origin, args.Result);
        UpdateComposerButtons();
    }

    private void ShowSessionOperationRecovery(SessionControlOrigin origin, OpenCodeOperationRecoveryResult result, long? activityVersion = null)
    {
        if (!OwnsOperationRecovery(origin) || result.Status == OpenCodeOperationRecoveryStatus.NotApplicable) return;
        if (result.Operation.Control?.Kind == SessionControlKind.Interrupt && !result.ProtectionRetained && activityVersion is { } version
            && (!_liveSessionStatuses.TryGetValue(origin.SessionId, out var live) || live.Version <= version))
            _liveSessionStatuses[origin.SessionId] = (result.Status == OpenCodeOperationRecoveryStatus.NotMatched, ++_liveStatusVersion);
        var (title, body) = OpenCodeOperationRecoveryCopy.Notice(result);
        if (OpenCodeOperationRecovery.IsPrompt(result.Operation)
            && result.Status is OpenCodeOperationRecoveryStatus.Unconfirmed or OpenCodeOperationRecoveryStatus.ReadFailed)
        {
            _operationUnknownShown = (result.Operation.OperationId, _sessionGeneration, result.Status, result.State is not null);
            Func<Task> reread = () => result.ProtectionRetained
                ? RereadSessionOperationAsync(origin, result.Operation) : RereadUnprotectedPromptAsync(origin, result.Operation);
            if (result.ProtectionRetained)
                ShowPromptRecoveryNotice(title, body, reread, () => CanResendPromptAsync(origin, result.Operation),
                    () => ResendPromptAsync(origin, result.Operation), result.Status == OpenCodeOperationRecoveryStatus.Unconfirmed && result.State is not null
                        ? () => ReleaseSessionOperationAsync(origin, result.Operation) : null);
            else ShowOperationRecoveryNotice(title, body, reread);
        }
        else if (result.ProtectionRetained && OpenCodeOperationRecovery.CanExplicitlyRelease(result.Operation))
        {
            _operationUnknownShown = (result.Operation.OperationId, _sessionGeneration, result.Status, result.State is not null);
            ShowUnknownOperationRecoveryNotice(title, body, () => RereadSessionOperationAsync(origin, result.Operation),
                result.Status == OpenCodeOperationRecoveryStatus.ReleaseAvailable ? () => ReleaseSessionOperationAsync(origin, result.Operation) : null);
        }
        else if (result.ProtectionRetained)
        {
            _operationUnknownShown = (result.Operation.OperationId, _sessionGeneration, result.Status, result.State is not null);
            ShowOperationRecoveryNotice(title, body, () =>
            {
                if (_operationRecoveryRead is not { IsCompleted: false })
                    _operationRecoveryRead = RereadSessionOperationAsync(origin, result.Operation);
                return _operationRecoveryRead;
            });
        }
        else
        {
            DismissOperationRecoveryNotice();
            ShowMessage(result.Status == OpenCodeOperationRecoveryStatus.Matched ? InfoBarSeverity.Success : InfoBarSeverity.Warning, title, body);
            if (result.Operation.Control?.Kind == SessionControlKind.DeleteRoot && result.Status == OpenCodeOperationRecoveryStatus.Matched)
                _sessionMissing = true; // The selected target is gone; keep the existing draft, never bind it to another session.
            if (result.Operation.Control?.Kind == SessionControlKind.SwitchModel) _agentSelector.RefreshDisplay();
        }
    }

    private async Task RereadSessionOperationAsync(SessionControlOrigin origin, RetainedSessionOperation operation, bool automatic = false)
    {
        if (!OwnsOperationRecovery(origin) || HasPendingNativeAction()) return;
        var activityVersion = _liveStatusVersion;
        OpenCodeOperationRecoveryResult? result;
        try { result = await _sessionControls.SettleRetainedControlAsync(origin, operation, OwnsOperationRecovery); }
        catch (Exception) { return; }
        if (result is null || !OwnsOperationRecovery(origin) || _nativeActionOwner is not null) return;
        if (result.Status == OpenCodeOperationRecoveryStatus.Matched && OpenCodeOperationRecovery.IsPrompt(operation)
            && _composerBinding is { } binding && _composerController is { } controller && _composerView is { } view)
        {
            using var lifetime = CreateOperationToken(origin.Source);
            await controller.FinalizeReadPromptAsync(binding, result, view.HandoffAcceptedDraftAsync, lifetime.Token);
            if (!OwnsOperationRecovery(origin)) return;
        }
        if (!automatic || !result.ProtectionRetained || _operationUnknownShown != (operation.OperationId, _sessionGeneration, result.Status, result.State is not null))
            ShowSessionOperationRecovery(origin, result, activityVersion);
        UpdateComposerButtons();
    }

    private async Task ReleaseSessionOperationAsync(SessionControlOrigin origin, RetainedSessionOperation operation)
    {
        if (!OwnsOperationRecovery(origin) || HasPendingNativeAction() || _isSending) return;
        OpenCodeOperationRecoveryResult? result = null;
        using var lifetime = CreateOperationToken(origin.Source);
        try
        {
            using var lease = await OpenCodeInteractionGate.Shared.EnterAsync(origin.Source.Identity, origin.SessionId, lifetime.Token);
            if (lease.GetRetainedOperation() != operation || !OwnsOperationRecovery(origin)) return;
            OpenCodeClient? reader = null;
            origin.Source.TryExecute(lifetime.Token, () => { if (OwnsOperationRecovery(origin)) reader = origin.Source.CreateClient(); });
            if (reader is null) return;
            using (reader)
            {
                var review = await OpenCodeOperationRecovery.ReadForExplicitReleaseAsync(lease, reader, origin.Source.Identity,
                    origin.SessionId, operation, origin.Source.RevocationToken);
                result = review.Observation;
                if (review.Read is { } fresh && OwnsOperationRecovery(origin)
                    && await ConfirmOperationReleaseAsync(OpenCodeOperationRecoveryCopy.ReleaseRisk(operation), lifetime.Token))
                {
                    var released = false;
                    origin.Source.TryExecute(lifetime.Token, () =>
                    {
                        if (OwnsOperationRecovery(origin) && !HasPendingNativeAction() && !_isSending)
                            released = OpenCodeOperationRecovery.TryReleaseUnknown(lease, fresh);
                    });
                    if (released) result = result with { Status = OpenCodeOperationRecoveryStatus.ReleasedUnknown, ProtectionRetained = false };
                }
            }
        }
        catch (OperationCanceledException) { return; }
        if (result is null || !OwnsOperationRecovery(origin)) return;
        if (result.Status == OpenCodeOperationRecoveryStatus.Matched && OpenCodeOperationRecovery.IsPrompt(operation)
            && _composerBinding is { } binding && _composerController is { } controller && _composerView is { } view)
            await controller.FinalizeReadPromptAsync(binding, result, view.HandoffAcceptedDraftAsync, lifetime.Token);
        if (OwnsOperationRecovery(origin))
        {
            if (result.Status == OpenCodeOperationRecoveryStatus.ReleasedUnknown && operation.Control?.Kind == SessionControlKind.Background)
                _backgroundAttempt = null; // Allows a new user gesture, never a replay from this release.
            ShowSessionOperationRecovery(origin, result); UpdateComposerButtons(); RefreshComposerView();
        }
    }

    private async Task RereadUnprotectedPromptAsync(SessionControlOrigin origin, RetainedSessionOperation operation)
    {
        if (!OwnsOperationRecovery(origin) || HasPendingNativeAction()) return;
        OpenCodeClient? reader = null;
        origin.Source.TryExecute(CancellationToken.None, () => reader = origin.Source.CreateClient());
        if (reader is null) return;
        OpenCodeOperationRecoveryResult result;
        using (reader)
        using (var lease = await OpenCodeInteractionGate.Shared.EnterAsync(origin.Source.Identity, origin.SessionId, origin.Source.RevocationToken))
            result = await OpenCodeOperationRecovery.ReadUnprotectedPromptAsync(lease, reader, origin.Source.Identity, origin.SessionId, operation, origin.Source.RevocationToken);
        if (!OwnsOperationRecovery(origin)) return;
        if (result.Status == OpenCodeOperationRecoveryStatus.Matched && _composerBinding is { } binding
            && _composerController is { } controller && _composerView is { } view)
        {
            using var lifetime = CreateOperationToken(origin.Source);
            await controller.FinalizeReadPromptAsync(binding, result, view.HandoffAcceptedDraftAsync, lifetime.Token);
        }
        if (OwnsOperationRecovery(origin)) { ShowSessionOperationRecovery(origin, result); UpdateComposerButtons(); }
    }

    private async Task<bool> CanResendPromptAsync(SessionControlOrigin origin, RetainedSessionOperation operation)
    {
        if (!OwnsOperationRecovery(origin) || _composerController is not { } controller || _composerView?.PrepareSubmission() != true
            || controller.Snapshot.IsBusy || _isSending || HasPendingNativeAction()) return false;
        var basis = controller.CaptureDraft(controller.Snapshot.Token, operation.Prompt?.Delivery);
        if (basis is null || basis.ServerCommand is not null) return false;
        using var lifetime = CreateOperationToken(origin.Source);
        return await controller.PrepareDraftPromptAsync(basis, lifetime.Token, operation) is not null && OwnsOperationRecovery(origin);
    }

    private async Task ResendPromptAsync(SessionControlOrigin origin, RetainedSessionOperation operation)
    {
        if (!await CanResendPromptAsync(origin, operation)) return;
        var snapshot = _composerController!.Snapshot;
        await RunComposerSendWorkflowAsync(snapshot.Token, snapshot.Attachments.Count != 0, operation.Prompt?.Delivery, operation);
    }

    /// <summary>A completed-but-ambiguous Interrupt is read under its original lease. Known receipts need no read.
    /// Settlement is source-owned after navigation; publication remains with the captured page/session.</summary>
    private static async Task<OpenCodeOperationRecoveryResult?> SettleInterruptReplyAsync(OpenCodeInteractionGate.Lease lease,
        OpenCodeComposerBinding binding, Guid operationId)
    {
        OpenCodeClient? recoveryClient = null;
        RetainedSessionOperation? operation = null;
        binding.Source.TryExecute(CancellationToken.None, () =>
        {
            if (lease.GetSessionControlProtection() is not { Kind: SessionControlKind.Interrupt } retained
                || retained.OperationId != operationId) return;
            lease.CompleteSessionControl(operationId, NotificationInteractionStatus.OutcomeUnknown);
            operation = lease.GetRetainedOperation();
            recoveryClient = binding.Source.CreateClient();
        });
        if (operation is null || recoveryClient is null) return null;
        using (recoveryClient)
            return await OpenCodeOperationRecovery.ReadAndResolveAsync(lease, recoveryClient, binding.Source.Identity,
                binding.SessionId, operation, binding.Source.RevocationToken);
    }

    partial void ShowOperationRecoveryNotice(string title, string message, Func<Task> reread);
    partial void ShowPromptRecoveryNotice(string title, string message, Func<Task> reread, Func<Task<bool>> canResend, Func<Task> resend, Func<Task>? release);
    partial void ShowUnknownOperationRecoveryNotice(string title, string message, Func<Task> reread, Func<Task>? release);
    private partial Task<bool> ConfirmOperationReleaseAsync(string risk, CancellationToken ct);
    partial void DismissOperationRecoveryNotice();
}
