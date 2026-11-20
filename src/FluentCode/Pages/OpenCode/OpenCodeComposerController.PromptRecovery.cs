using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;

namespace FluentCode.Pages.OpenCode;

internal sealed partial class OpenCodeComposerController
{
    private sealed class PromptAdmission(PromptSubmissionIdentity identity)
    {
        internal PromptSubmissionIdentity Identity { get; } = identity;
        internal volatile bool Settled;
    }
    private sealed record StoredPromptAttempt(string SourceIdentity, long Revision, string SessionId,
        OpenCodeComposerToken Token, RetainedSessionOperation Operation, bool Protected, PromptAdmission Admission);
    private StoredPromptAttempt? _pendingPrompt;

    internal async Task<OpenCodePreparedPrompt?> PrepareDraftPromptAsync(OpenCodeComposerDraftBasis basis,
        CancellationToken ct, RetainedSessionOperation? resend = null)
    {
        string text; PromptFileAttachment[] files;
        lock (_sync)
        {
            if (!MatchesBasis(basis) || basis.ServerCommand is not null) return null;
            var browser = string.Join("\n\n", _files.Select(f => f.Presentation?.Context).Where(s => !string.IsNullOrWhiteSpace(s)));
            text = basis.SendText + (browser.Length == 0 ? "" : (_text.Length == 0 ? "" : "\n\n") + browser);
            files = OpenCodeAttachment.Combine(OrderedFiles().Select(f => f.Encoded).ToArray()).ToArray();
        }
        if (resend is not null && !OpenCodeOperationRecovery.IsPrompt(resend)) return null;
        var prepared = await basis.Binding.Client.PreparePromptAsync(basis.Binding.SessionId, text, files, ct,
            basis.Delivery, basis.SendContexts, resend?.Prompt?.MessageId).ConfigureAwait(false);
        lock (_sync)
        {
            if (!MatchesBasis(basis)) return null;
            if (resend is not null)
                return resend.Prompt!.PayloadFingerprint == prepared.PayloadFingerprint
                    && resend.Prompt.TextFingerprint == prepared.TextFingerprint ? prepared : null;
            if (PendingMatches(basis.Binding) && _pendingPrompt!.Admission.Identity.PayloadFingerprint == prepared.PayloadFingerprint
                && (!_pendingPrompt.Protected || _gate.TryPeekRetainedOperation(basis.Binding.Source.Identity, basis.Binding.SessionId, out var retained)
                    && retained?.Prompt == _pendingPrompt.Admission.Identity))
                return prepared.WithId(_pendingPrompt.Admission.Identity.MessageId);
            return prepared;
        }
    }

    private bool PendingMatches(OpenCodeComposerBinding binding) => _pendingPrompt is { Admission.Settled: false } pending
        && pending.SourceIdentity == binding.Source.Identity && pending.Revision == binding.Revision && pending.SessionId == binding.SessionId;

    private static PromptSubmissionIdentity PromptIdentity(OpenCodePreparedPrompt prepared)
        => new(prepared.Id, prepared.PayloadFingerprint) { TextFingerprint = prepared.TextFingerprint, Delivery = prepared.Delivery };

    // Called only inside the captured source/controller start guard, after protection has been installed.
    internal void RememberPrompt(OpenCodeComposerDraftBasis basis, OpenCodePreparedPrompt prepared,
        OpenCodeInteractionGate.Lease lease, Guid operationId)
    {
        lock (_sync)
        {
            var identity = PromptIdentity(prepared);
            var admission = PendingMatches(basis.Binding) && _pendingPrompt!.Admission.Identity == identity
                ? _pendingPrompt.Admission : new PromptAdmission(identity);
            var operation = lease.GetRetainedOperation();
            var protectedOperation = operation is not null;
            operation ??= new(new(operationId, ComposerSubmissionKind.Prompt) { Prompt = identity }, null);
            _pendingPrompt = new(basis.Binding.Source.Identity, basis.Binding.Revision, basis.Binding.SessionId,
                basis.Token, operation, protectedOperation, admission);
        }
    }

    internal RetainedSessionOperation? GetPendingUnprotectedPrompt(OpenCodeComposerBinding binding)
    {
        lock (_sync) return PendingMatches(binding) && !_pendingPrompt!.Protected ? _pendingPrompt.Operation : null;
    }

    internal void CompletePromptIdentity(Guid operationId)
    {
        lock (_sync)
            if (_pendingPrompt?.Operation.OperationId == operationId) _pendingPrompt.Admission.Settled = true;
    }

    internal async Task FinalizeReadPromptAsync(OpenCodeComposerBinding binding, OpenCodeOperationRecoveryResult result,
        OpenCodeComposerAcceptedDraftHandoff handoff, CancellationToken ct)
    {
        OpenCodeComposerToken token;
        lock (_sync)
        {
            if (result.Status != OpenCodeOperationRecoveryStatus.Matched || !PendingMatches(binding)
                || _pendingPrompt!.Operation.Prompt != result.Operation.Prompt) return;
            token = _pendingPrompt.Token;
            _pendingPrompt.Admission.Settled = true;
        }
        await FinalizeAcceptedDraftAsync(token, binding, () => Equals(_binding, binding) && Active
            && binding.Revision == binding.Source.Revision && _ownsBinding(binding) && !Busy, ct, handoff).ConfigureAwait(false);
    }

    internal static OpenCodeComposerSendEffects? PromptReadEffects(OpenCodeOperationRecoveryResult? recovery,
        OpenCodeComposerSendEffects? otherwise)
    {
        if (recovery?.Operation.Control?.Kind != SessionControlKind.RevertContinuation) return otherwise;
        var evidence = recovery.Status != OpenCodeOperationRecoveryStatus.Matched || !recovery.RevertReadSucceeded
            ? OpenCodeComposerRevertEvidence.Unresolved : recovery.State!.Revert is null
                ? OpenCodeComposerRevertEvidence.StagedPromptAccepted : OpenCodeComposerRevertEvidence.StageStillPresent;
        return new(evidence, recovery.Operation.Control.TargetFingerprint, recovery.ProtectionRetained);
    }
}
