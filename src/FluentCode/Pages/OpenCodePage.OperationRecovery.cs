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
    private (Guid OperationId, int SessionGeneration)? _operationUnknownShown;

    private bool OwnsOperationRecovery(SessionControlOrigin origin)
        => _pageActive && ReferenceEquals(_source, origin.Source) && !origin.Source.IsRevoked
        && origin.Revision == _sourceRevision && origin.SessionId == _selectedSessionId;

    partial void OnRetainedOperationReadStarting(string sessionId)
    {
        if (!_pageActive || sessionId != _selectedSessionId || _source is not { IsRevoked: false } source
            || _nativeActionOwner is not null || _isSending || _operationRecoveryRead is { IsCompleted: false }) return;
        if (!OpenCodeInteractionGate.Shared.TryPeekRetainedOperation(source.Identity, sessionId, out var operation)
            || operation is null || !OpenCodeOperationRecovery.CanRead(operation)) return;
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
        if (result.ProtectionRetained)
        {
            _operationUnknownShown = (result.Operation.OperationId, _sessionGeneration);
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
        if (!automatic || !result.ProtectionRetained || _operationUnknownShown != (operation.OperationId, _sessionGeneration))
            ShowSessionOperationRecovery(origin, result, activityVersion);
        UpdateComposerButtons();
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
    partial void DismissOperationRecoveryNotice();
}
