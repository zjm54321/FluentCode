using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;

namespace FluentCode.Pages.OpenCode;

public sealed record SessionControlOrigin(OpenCodePageSource Source, long Revision, string SessionId, long OwnerGeneration)
{
    /// <summary>The Page's retained evidence of unresolved background children. No session control reads it any
    /// more: the server has no such rule for 撤回 / 恢复, so neither has the client. Kept for the callers that set it.</summary>
    public ImmutableArray<string> PreviouslyKnownUnresolvedChildSessionIds { get; init; } = ImmutableArray<string>.Empty;
    public bool LocalSubmissionInProgress { get; init; }
    public bool ApplyingSendSelection { get; init; }
    /// <summary>What the Page was showing when the gesture was made: the staged undo its transcript is cut at.
    /// Captured once at invocation and never refreshed. Null means the Page does not know (boundary not read yet,
    /// or a reread is pending); that is never "no undo", and a send then always asks before committing a stage.</summary>
    public SessionControlObservedStage? ObservedStage { get; init; }
}
/// <summary><paramref name="MessageId"/> is the first hidden message, or null when the Page was showing no undo.</summary>
public sealed record SessionControlObservedStage(string? MessageId);
/// <summary>Caller-owned exact authoritative draft token/fingerprint, including command/files/IME state.
/// Empty must mean empty text, command AND files. It is not permission to borrow a newer editor token.</summary>
public sealed record SessionControlDraft(string Fingerprint, bool Empty);
public sealed record SessionControlRequest(SessionControlKind Kind, SessionControlModelRef? Model = null,
    string? Directory = null, string? ExpectedTitle = null, string? NewTitle = null);
public enum SessionControlStatus { Ready, Accepted, Blocked, OriginLost, ConfirmationRequired, NoStage, OutcomeUnknown, DefinitivelyRejected, NotObserved }

/// <summary>One-use preview; display all warnings before calling ConfirmAsync. No lease survives its creation.</summary>
public sealed class SessionControlPreview
{
    internal int Consumed;
    internal SessionControlPreview(SessionControlOrigin origin, SessionControlRequest request, SessionControlDraft draft,
        SessionControlState state, SessionControlModels? catalog, SessionControlDefaultModel? inherited, string fingerprint)
    { Origin = origin; Request = request; Draft = draft; State = state; Catalog = catalog; Inherited = inherited; Fingerprint = fingerprint; }
    public SessionControlOrigin Origin { get; }
    public SessionControlRequest Request { get; }
    public SessionControlDraft Draft { get; }
    public SessionControlState State { get; }
    public SessionControlModels? Catalog { get; }
    public SessionControlDefaultModel? Inherited { get; }
    public string Fingerprint { get; }
    public bool ExplicitModelUnavailable => State.Model is { } model && Catalog is { } catalog && !catalog.Models.Any(m => m.Offers(model));
    public string Warning => "Applies to subsequent provider turns, including when the current turn is running.";
}
public sealed record SessionControlPreviewResult(SessionControlStatus Status, SessionControlPreview? Preview);
public sealed record SessionControlResult(Guid OperationId, SessionControlStatus Status, bool MutationStarted,
    bool AcceptanceKnown, bool ProtectionRetained, SessionControlState? Observed, SessionControlErrorKind? Error = null)
{
    public OpenCodeOperationRecoveryResult? Recovery { get; init; }
}
public sealed class SessionControlRecoveryReportedEventArgs(SessionControlOrigin origin, OpenCodeOperationRecoveryResult result) : EventArgs
{
    public SessionControlOrigin Origin => origin;
    public OpenCodeOperationRecoveryResult Result => result;
}

/// <summary>撤回 (<see cref="SessionControlKind.StageRevert"/>, with the message to go back to) or 恢复
/// (<see cref="SessionControlKind.ClearRevert"/>).</summary>
/// <param name="StopFirst">The session is running as far as the Page knows: interrupt and wait for idle before the stage.</param>
/// <param name="StopIfBusy">When the server says "busy" to a stage that was sent without a stop, stop and stage once
/// more (the TUI's <c>/undo</c> always stops; a message menu only stops a run its label announced).</param>
public sealed record SessionRevertRequest(SessionControlKind Kind, string? MessageId = null, bool StopFirst = false, bool StopIfBusy = false)
{
    internal bool RestoreFiles { get; init; } = true;
}
public enum SessionRevertStatus { Done, NotDone, Unknown, OriginLost, Cancelled }
/// <summary>Why a 撤回 / 恢复 did not happen. Every value is a row of the notice table; none of them leaves a lock.</summary>
public enum SessionRevertCause
{
    None,
    /// <summary>Another kind of operation on this session has an unresolved outcome (a send, a stop, a model switch).</summary>
    Protected,
    /// <summary>User prompts wait in the inbox. The next send would delete them and a 恢复 would start them.</summary>
    Queued,
    /// <summary>The chosen files:false path is no longer known to preserve files. Nothing is staged.</summary>
    CannotKeepFiles,
    /// <summary>The server said the session runs.</summary>
    Busy,
    SessionNotFound, MessageNotFound, Unauthorized,
    /// <summary>The server refused the interrupt. No revert request was sent.</summary>
    StopFailed,
    /// <summary>The interrupt was not answered, so the run may or may not have stopped. No revert request was sent.</summary>
    StopUnanswered,
    /// <summary>Interrupted, but not idle within the bound.</summary>
    NotIdleInTime,
    /// <summary>Interrupted, but this server has no wait route.</summary>
    WaitUnsupported,
    /// <summary>Interrupted, but the wait was not answered.</summary>
    WaitFailed,
    /// <summary>The reply did not come in time; the state read afterwards shows it did not happen (yet).</summary>
    Timeout,
    /// <summary>The connection failed; the state read afterwards (or the fact that nothing was sent) shows it did not happen.</summary>
    Transport,
    /// <summary>HTTP 5xx: the server failed while it restored files. Messages unchanged; files may be partly changed.</summary>
    ServerError,
    /// <summary>Any other refusal or unreadable reply; <see cref="SessionRevertResult.HttpStatus"/> has the status when there was one.</summary>
    Rejected,
}
/// <summary>What a later state read needs to answer an outcome that is still unknown.</summary>
/// <param name="TargetFingerprint">Set when the act was found retained in the gate by a page that did not start it:
/// then the message is not known, and the fingerprint the act was begun under decides whether a stage is its own.</param>
public sealed record SessionRevertPending(SessionControlOrigin Origin, SessionRevertRequest Request, Guid OperationId,
    SessionRevertCause Cause, int? HttpStatus, bool Stopped, string? TargetFingerprint = null);

/// <summary>An earlier 撤回 / 恢复 found retained in the gate, and what one read of the session state says about it.</summary>
public sealed record SessionRevertSettlement(SessionRevertRequest Request, SessionRevertResult Result);
/// <param name="Stage">The stage the session has now, when known: the new one after a done 撤回, null after a done 恢复.</param>
/// <param name="StateKnown">The session's revert field was read or returned by this act, so <paramref name="Stage"/> is the truth.</param>
/// <param name="Stopped">This act interrupted a run (the server said so), whatever happened afterwards.</param>
/// <param name="Queued">How many user prompts waited, for <see cref="SessionRevertCause.Queued"/>.</param>
/// <param name="Pending">Set only for <see cref="SessionRevertStatus.Unknown"/>: pass it to <c>ResolveRevertAsync</c>.</param>
public sealed record SessionRevertResult(Guid OperationId, SessionRevertStatus Status, SessionRevertCause Cause,
    SessionControlRevert? Stage, bool StateKnown, bool Stopped, int? HttpStatus = null, int Queued = 0, SessionRevertPending? Pending = null);

public sealed record SessionControlContinuationConsent(SessionControlOrigin Origin, string StageFingerprint, string DraftFingerprint);
public sealed record SessionControlContinuationPreparation(SessionControlStatus Status, SessionControlState? State,
    SessionControlContinuationConsent? RequiredConsent, SessionControlContinuationPermit? Permit);
/// <summary>
/// When a send may commit a staged undo without asking. Admitting a prompt makes the stage final: the undone
/// messages are deleted, and the files the undo restored stay as they are now. Three facts must all hold, each
/// from the fresh read made under the held lease:
/// the send is an ordinary prompt; the stage restored no file (so the commit changes nothing the transcript does
/// not already show); and the stage is the one the Page was showing when the gesture was made.
/// A server command always asks: its 204 does not prove a commit, so the continuation protection it installs stays
/// unresolved and blocks this session's sends and controls for the rest of the process.
/// </summary>
public static class SessionControlContinuationRule
{
    /// <summary>The server's <c>revert.files</c>: exactly the files clearing or committing the stage is about.
    /// A stage that only holds a snapshot restored none. Same fact as the redo prompt's rule.</summary>
    public static int RestoredFileCount(SessionControlRevert? stage) => stage is null ? 0 : Math.Max(stage.FileCount, 0);
    public static bool RestoredFiles(SessionControlRevert? stage) => RestoredFileCount(stage) > 0;
    /// <summary>The stage read now is the one the Page had on screen. Unknown observation is never a match.</summary>
    public static bool ShownToUser(SessionControlOrigin origin, SessionControlRevert stage)
        => origin.ObservedStage is { MessageId: { } shown } && shown == stage.MessageId;
    public static bool SendsWithoutAsking(SessionControlOrigin origin, SessionControlRevert stage, ComposerSubmissionKind? sends)
        => sends == ComposerSubmissionKind.Prompt && !RestoredFiles(stage) && ShownToUser(origin, stage);
}
public sealed class SessionControlContinuationPermit
{
    internal SessionControlContinuationPermit(SessionControlOrigin origin, OpenCodeInteractionGate.Lease lease,
        SessionControlDraft draft, SessionControlRevert stage)
    { Origin = origin; Lease = lease; Draft = draft; Stage = stage; }
    public SessionControlOrigin Origin { get; }
    public SessionControlDraft Draft { get; }
    public SessionControlRevert Stage { get; }
    internal OpenCodeInteractionGate.Lease Lease { get; }
    internal int Consumed;
    internal Guid OperationId;
    internal bool Paired;
}

/// <summary>Single-shot headless session controls. All writers must use the shared lease.
/// Pure owner predicates read immutable captured fields, never XAML/App/current mutable page state.
/// Start authority includes the captured draft ticket for a model switch or a continuation, even during awaited
/// preflight. 撤回 / 恢复 (RevertAsync) start on the operation owner alone: the input box is never a reason to refuse.
/// Operation ownership includes the full source/selection/local-operation lifetime but survives draft edits;
/// known backend settlement must not depend on whether the original restoration ticket is still usable.
/// Fresh GET + local lease is not a server CAS or cross-client atomic transaction.</summary>
public sealed class OpenCodeSessionControlCoordinator
{
    private readonly OpenCodeInteractionGate _gate;
    public OpenCodeSessionControlCoordinator(OpenCodeInteractionGate gate) => _gate = gate ?? throw new ArgumentNullException(nameof(gate));

    public async Task<SessionControlPreviewResult> PreviewAsync(SessionControlOrigin origin, SessionControlRequest request,
        SessionControlDraft draft, Func<SessionControlOrigin, bool> isCurrent, CancellationToken ct = default)
    {
        Validate(origin, request, draft, isCurrent);
        RejectRevert(request);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, origin.Source.RevocationToken);
        try
        {
            using var lease = await _gate.EnterAsync(origin.Source.Identity, origin.SessionId, linked.Token).ConfigureAwait(false);
            if (!lease.CanControlSession()) return new(SessionControlStatus.Blocked, null);
            using var client = CreateClient(origin, isCurrent, linked.Token);
            return await FreshAsync(origin, request, draft, isCurrent, client, linked.Token).ConfigureAwait(false);
        }
        catch (Lost) { return new(SessionControlStatus.OriginLost, null); }
        catch (Exception e) when (ReadFailure(e)) { return new(SessionControlStatus.Blocked, null); }
    }

    /// <summary>canStart includes exact draft/action authority; ownsOperation is the stable captured operation
    /// owner. Both gate initiation; only ownsOperation gates settlement/refresh. Restoration still requires
    /// the caller's original exact draft ticket, never a newer token or a post-start bypass flag.</summary>
    public Task<SessionControlResult> ConfirmAsync(SessionControlPreview preview, Guid operationId,
        SessionControlDraft draft, Func<SessionControlOrigin, bool> canStart,
        Func<SessionControlOrigin, bool> ownsOperation, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(preview);
        if (operationId == Guid.Empty) throw new ArgumentException("Empty operation ID.", nameof(operationId));
        Validate(preview.Origin, preview.Request, draft, canStart);
        ArgumentNullException.ThrowIfNull(ownsOperation);
        if (Interlocked.Exchange(ref preview.Consumed, 1) != 0 || preview.Draft != draft)
            return Task.FromResult(new SessionControlResult(operationId, SessionControlStatus.ConfirmationRequired, false, false, false, null, null));
        return ApplyAsync(preview.Origin, preview.Request, preview, operationId, draft, canStart, ownsOperation, ct);
    }

    /// <summary>A pending next-send choice has no intervening preview dialog. Validate it once
    /// under the same lease as its mutation; never borrow stale picker/catalog evidence.</summary>
    public Task<SessionControlResult> ApplySendModelAsync(SessionControlOrigin origin, Guid operationId,
        SessionControlModelRef model, SessionControlDraft draft, Func<SessionControlOrigin, bool> canStart,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(origin);
        if (!origin.ApplyingSendSelection) throw new ArgumentException("Not a pending send selection.", nameof(origin));
        ArgumentNullException.ThrowIfNull(model);
        return ApplyAsync(origin, new(SessionControlKind.SwitchModel, model), null, operationId, draft, canStart, canStart, ct);
    }

    private async Task<SessionControlResult> ApplyAsync(SessionControlOrigin origin, SessionControlRequest request,
        SessionControlPreview? preview, Guid operationId, SessionControlDraft draft,
        Func<SessionControlOrigin, bool> canStart, Func<SessionControlOrigin, bool> ownsOperation, CancellationToken ct)
    {
        if (operationId == Guid.Empty) throw new ArgumentException("Empty operation ID.", nameof(operationId));
        Validate(origin, request, draft, canStart);
        RejectRevert(request);
        ArgumentNullException.ThrowIfNull(ownsOperation);
        bool StartAuthority(SessionControlOrigin candidate) => ownsOperation(candidate) && canStart(candidate);
        bool rootAction = request.Kind is SessionControlKind.DeleteRoot or SessionControlKind.RenameRoot or SessionControlKind.ArchiveRoot or SessionControlKind.UnarchiveRoot;
        // Home/page cancellation retires initiation and publication, not an already-started server
        // management request. Its bounded transport and exact gate settlement remain source-owned.
        var mutationToken = rootAction ? origin.Source.RevocationToken : ct;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, origin.Source.RevocationToken);
        using var mutationLifetime = CancellationTokenSource.CreateLinkedTokenSource(mutationToken, origin.Source.RevocationToken);
        bool SettlementOwner(SessionControlOrigin candidate) => rootAction || request.Kind == SessionControlKind.SwitchModel;
        OpenCodeInteractionGate.Lease? lease = null;
        bool started = false, accepted = false;
        SessionControlResult Result(SessionControlStatus status, SessionControlState? observed = null,
            SessionControlErrorKind? error = null)
            => new(operationId, status, started, accepted, lease?.GetSessionControlProtection() is not null, observed, error);
        async Task<SessionControlResult> RecoverAsync(SessionControlErrorKind? error = null)
        {
            lease!.CompleteSessionControl(operationId, NotificationInteractionStatus.OutcomeUnknown);
            if (!OpenCodeOperationRecovery.CanRead(lease.GetRetainedOperation()!)) return Result(SessionControlStatus.OutcomeUnknown, error: error);
            try
            {
                using var recoveryClient = CreateClient(origin, _ => true, CancellationToken.None);
                var recovery = await OpenCodeOperationRecovery.ReadAndResolveAsync(lease, recoveryClient,
                    origin.Source.Identity, origin.SessionId, lease.GetRetainedOperation()!, origin.Source.RevocationToken).ConfigureAwait(false);
                accepted = recovery.Status == OpenCodeOperationRecoveryStatus.Matched;
                return Result(accepted ? SessionControlStatus.Accepted : recovery.Status == OpenCodeOperationRecoveryStatus.NotMatched
                    ? SessionControlStatus.NotObserved : SessionControlStatus.OutcomeUnknown, recovery.State, error) with { Recovery = recovery };
            }
            catch (Exception e) when (e is Lost || ReadFailure(e)) { return Result(SessionControlStatus.OutcomeUnknown, error: error); }
        }
        try
        {
            lease = await _gate.EnterAsync(origin.Source.Identity, origin.SessionId, linked.Token).ConfigureAwait(false);
            if (!lease.CanControlSession()) return Result(SessionControlStatus.Blocked);
            using var client = CreateClient(origin, StartAuthority, linked.Token);
            var fresh = await FreshAsync(origin, request, draft, StartAuthority, client, linked.Token).ConfigureAwait(false);
            if (fresh.Status != SessionControlStatus.Ready || fresh.Preview is null
                || preview is not null && fresh.Preview.Fingerprint != preview.Fingerprint)
                return Result(SessionControlStatus.ConfirmationRequired);

            bool Start(Action send) => Fence(origin, StartAuthority, linked.Token, () =>
            {
                if (!lease.CanControlSession()) throw new InvalidOperationException("Session control protected.");
                lease.BeginSessionControl(operationId, request.Kind, request.Kind == SessionControlKind.SwitchModel
                    ? OpenCodeOperationRecovery.ModelFingerprint(origin.SessionId, request.Model!)
                    : OpenCodeOperationRecovery.RootFingerprint(origin.SessionId, request.Kind, request.NewTitle));
                started = true;
                send();
            });
            switch (request.Kind)
            {
                case SessionControlKind.SwitchModel:
                    await client.SwitchModelGuardedAsync(origin.SessionId, request.Model!, Start, linked.Token).ConfigureAwait(false); break;
                case SessionControlKind.DeleteRoot:
                    await client.DeleteSessionGuardedAsync(origin.SessionId, Start, mutationLifetime.Token).ConfigureAwait(false); break;
                case SessionControlKind.RenameRoot:
                    await client.RenameSessionGuardedAsync(origin.SessionId, request.NewTitle!, request.Directory!, Start, mutationLifetime.Token).ConfigureAwait(false); break;
                case SessionControlKind.ArchiveRoot:
                    await client.ArchiveSessionGuardedAsync(origin.SessionId, request.Directory!, Start, mutationLifetime.Token).ConfigureAwait(false); break;
                case SessionControlKind.UnarchiveRoot:
                    await client.UnarchiveSessionGuardedAsync(origin.SessionId, request.Directory!, Start, mutationLifetime.Token).ConfigureAwait(false); break;
                default: throw new InvalidOperationException("Continuation uses the already-held-lease seam.");
            }
            accepted = true;
            // Settlement is exact and source-owned. Caller cancellation after a known acceptance is not rejection.
            if (!Fence(origin, SettlementOwner, CancellationToken.None,
                () => lease.CompleteSessionControl(operationId, NotificationInteractionStatus.Succeeded)))
                return Result(SessionControlStatus.OutcomeUnknown);
            SessionControlState? observed = null;
            try { if (request.Kind != SessionControlKind.DeleteRoot) observed = await Read(origin, ownsOperation, linked.Token, () => client.GetSessionControlStateAsync(origin.SessionId, linked.Token)).ConfigureAwait(false); }
            catch (Exception e) when (ReadFailure(e) || e is Lost) { /* Accepted remains accepted; display refresh is separate. */ }
            return Result(SessionControlStatus.Accepted, observed);
        }
        catch (OpenCodeSessionControlException error) when (started)
        {
            if (error.VerifiedPreEffect && Fence(origin, SettlementOwner, CancellationToken.None,
                () => lease!.CompleteSessionControl(operationId, NotificationInteractionStatus.Failed)))
                return Result(SessionControlStatus.DefinitivelyRejected, error: error.Kind);
            return await RecoverAsync(error.Kind).ConfigureAwait(false);
        }
        catch (Exception) when (started) { return await RecoverAsync().ConfigureAwait(false); }
        catch (Lost) { return Result(SessionControlStatus.OriginLost); }
        catch (Exception e) when (ReadFailure(e)) { return Result(SessionControlStatus.Blocked); }
        finally { lease?.Dispose(); }
    }

    /// <summary>How long the state read that settles a missing reply may take. It is not tied to the Page's token.</summary>
    public static readonly TimeSpan SettlementReadBound = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan RevertFileReadBound = TimeSpan.FromSeconds(10);
    public const int RevertFilePageBudget = 4;

    /// <summary>The explicit re-read and next-message-read route. A stale/wrong-kind snapshot sends nothing;
    /// a fresh readable observation settles exactly that operation, independent of the page that started it.</summary>
    public async Task<OpenCodeOperationRecoveryResult?> SettleRetainedControlAsync(SessionControlOrigin origin,
        RetainedSessionOperation operation, Func<SessionControlOrigin, bool> owns, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(origin); ArgumentNullException.ThrowIfNull(operation); ArgumentNullException.ThrowIfNull(owns);
        if (!OpenCodeOperationRecovery.CanRead(operation)) return null;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, origin.Source.RevocationToken);
        try
        {
            using var lease = await _gate.EnterAsync(origin.Source.Identity, origin.SessionId, linked.Token).ConfigureAwait(false);
            if (lease.GetRetainedOperation() != operation) return null;
            using var client = CreateClient(origin, owns, linked.Token);
            return await OpenCodeOperationRecovery.ReadAndResolveAsync(lease, client, origin.Source.Identity, origin.SessionId,
                operation, origin.Source.RevocationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is Lost || ReadFailure(e)) { return null; }
    }

    /// <summary>
    /// Withdraw directly only when fresh snapshot metadata proves no file restoration; otherwise ask before stopping
    /// or staging. One lease is held across reads, the choice, and settlement; one protection covers the stop and
    /// the stage. No request that may have reached the server is sent a second time: a missing, late or
    /// unreadable reply is answered by reading the session's <c>revert</c> field, and the protection is released as
    /// soon as that read has answered. <paramref name="owns"/> is the Page's operation owner (source, session, tab);
    /// it gates every start but not the settlement of the gate.
    /// <paramref name="chooseFiles"/> runs only when files may change or are unknown. It must marshal its dialog to
    /// the owning UI thread. An absent callback or cancellation sends no mutation. 恢复 never calls it.
    /// </summary>
    public async Task<SessionRevertResult> RevertAsync(SessionControlOrigin origin, SessionRevertRequest request,
        Guid operationId, Func<SessionControlOrigin, bool> owns, CancellationToken ct = default,
        Func<SessionRevertFileDecision, CancellationToken, Task<SessionRevertFileChoice>>? chooseFiles = null)
    {
        ArgumentNullException.ThrowIfNull(origin); ArgumentNullException.ThrowIfNull(request); ArgumentNullException.ThrowIfNull(owns);
        bool stage = request.Kind == SessionControlKind.StageRevert;
        if (operationId == Guid.Empty || !stage && request.Kind != SessionControlKind.ClearRevert
            || stage != (request.MessageId is not null)
            || stage && (!request.MessageId!.StartsWith("msg_", StringComparison.Ordinal) || !NotificationArgumentCodec.IsValidRequestId(request.MessageId))
            || !origin.SessionId.StartsWith("ses", StringComparison.Ordinal) || !NotificationArgumentCodec.IsValidRequestId(origin.SessionId))
            throw new ArgumentException("Invalid revert request.");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, origin.Source.RevocationToken);
        // Leaving the tab retires starting and publishing. It does not abort a request that was already sent: an
        // aborted stage could still land on the server after the state was read.
        var sentLifetime = origin.Source.RevocationToken;
        OpenCodeInteractionGate.Lease? lease = null;
        bool begun = false, stopped = false;
        SessionRevertResult NotDone(SessionRevertCause cause, int? http = null, int queued = 0, SessionControlState? read = null)
            => new(operationId, SessionRevertStatus.NotDone, cause, read?.Revert, read is not null, stopped, http, queued);
        // A known answer settles the gate whoever owns the Page by now; only an unanswered one keeps the protection.
        void Settle(NotificationInteractionStatus status)
        {
            if (!begun) return;
            begun = false;
            lease!.CompleteSessionControl(operationId, status);
        }
        try
        {
            lease = await _gate.EnterAsync(origin.Source.Identity, origin.SessionId, linked.Token).ConfigureAwait(false);
            using var client = CreateClient(origin, owns, linked.Token);
            if (lease.GetSessionControlProtection() is { Kind: SessionControlKind.StageRevert or SessionControlKind.ClearRevert } earlier)
            {
                // An earlier 撤回 / 恢复 whose outcome nobody could read. Whatever it did is in the session's state now.
                if (await ReadStateForSettlementAsync(origin, client).ConfigureAwait(false) is null) return NotDone(SessionRevertCause.Transport);
                lease.ResolveRevertUnknown(earlier.OperationId);
            }
            if (!lease.CanControlSession()) return NotDone(SessionRevertCause.Protected);
            bool Start(Action send) => Fence(origin, owns, linked.Token, () =>
            {
                if (!begun)
                {
                    if (!lease.CanControlSession()) throw new InvalidOperationException("Session control protected.");
                    lease.BeginSessionControl(operationId, request.Kind, RevertFingerprint(origin.SessionId, request.Kind, request.MessageId, request.RestoreFiles));
                    begun = true;
                }
                send();
            });
            if (stage)
            {
                // Prompts that wait in the queue are deleted by the send that makes this
                // revert final, and started by a 恢复; neither may happen without a word, so the act is refused
                // here, before anything is stopped.
                int queued;
                try
                {
                    var inbox = await Read(origin, owns, linked.Token, () => client.GetInboxAsync(origin.SessionId, linked.Token)).ConfigureAwait(false);
                    queued = inbox.Count(item => item?.Type == OpenCodeInboxItemTypes.User);
                }
                catch (OpenCodeApiException e) when (e.StatusCode == 404) { return NotDone(SessionRevertCause.SessionNotFound); }
                catch (Exception e) when (e is OpenCodeException or System.Net.Http.HttpRequestException) { return NotDone(SessionRevertCause.Transport); }
                if (queued != 0) return NotDone(SessionRevertCause.Queued, queued: queued);
            }

            SessionRevertFileDecision? fileDecision = null;
            async Task<SessionRevertResult?> ChooseFilesAsync(bool running)
            {
                fileDecision = await ReadRevertFilesAsync(origin, request.MessageId!, running, client, owns, linked.Token).ConfigureAwait(false);
                if (!Fence(origin, owns, linked.Token, () => { })) throw new Lost();
                var choice = !fileDecision.RequiresConfirmation ? SessionRevertFileChoice.RestoreFiles
                    : chooseFiles is null ? SessionRevertFileChoice.Cancelled
                    : await chooseFiles(fileDecision, linked.Token).ConfigureAwait(false);
                if (!Fence(origin, owns, linked.Token, () => { })) throw new Lost();
                if (choice == SessionRevertFileChoice.Cancelled || fileDecision.RequiresConfirmation && !fileDecision.Choices.Contains(choice))
                {
                    Settle(NotificationInteractionStatus.Failed);
                    return new(operationId, SessionRevertStatus.Cancelled, SessionRevertCause.None, null, false, stopped);
                }
                request = request with { RestoreFiles = choice != SessionRevertFileChoice.KeepFiles };
                return null;
            }
            async Task<SessionRevertResult?> CheckKeepFilesAsync()
            {
                try
                {
                    var state = await Read(origin, owns, linked.Token, () => client.GetSessionControlStateAsync(origin.SessionId, linked.Token)).ConfigureAwait(false);
                    if (state.Revert is null || state.Revert.FileCount == 0) return null;
                }
                catch (Exception e) when (e is OpenCodeException or System.Net.Http.HttpRequestException) { }
                Settle(NotificationInteractionStatus.Failed);
                return NotDone(SessionRevertCause.CannotKeepFiles);
            }
            if (stage && await ChooseFilesAsync(request.StopFirst).ConfigureAwait(false) is { } cancelled) return cancelled;

            // Interrupt, then wait until the server runs nothing. Neither is a revert: when one of them fails, no
            // revert request has been sent, so the protection is released and the notice says what happened to the run.
            async Task<SessionRevertResult?> StopAsync()
            {
                bool asked = false;
                try { stopped |= await client.InterruptGuardedAsync(origin.SessionId, send => Start(() => { asked = true; send(); }), sentLifetime).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!asked) { throw new Lost(); }
                catch (OpenCodeSessionControlException e) when (e.VerifiedPreEffect)
                {
                    Settle(NotificationInteractionStatus.Failed);
                    return NotDone(e.Kind switch
                    {
                        SessionControlErrorKind.SessionNotFound => SessionRevertCause.SessionNotFound,
                        SessionControlErrorKind.Unauthorized => SessionRevertCause.Unauthorized,
                        _ => SessionRevertCause.StopFailed,
                    }, e.StatusCode);
                }
                catch (Exception e) when (e is OpenCodeException or System.Net.Http.HttpRequestException or OperationCanceledException)
                {
                    Settle(NotificationInteractionStatus.Failed);
                    return NotDone(SessionRevertCause.StopUnanswered, (e as OpenCodeSessionControlException)?.StatusCode);
                }
                var wait = await Read(origin, owns, linked.Token, () => client.WaitForIdleAsync(origin.SessionId, linked.Token)).ConfigureAwait(false);
                if (wait == SessionWaitOutcome.Idle) return null;
                Settle(NotificationInteractionStatus.Failed);
                return NotDone(wait switch
                {
                    SessionWaitOutcome.TimedOut => SessionRevertCause.NotIdleInTime,
                    SessionWaitOutcome.Unsupported => SessionRevertCause.WaitUnsupported,
                    SessionWaitOutcome.SessionNotFound => SessionRevertCause.SessionNotFound,
                    _ => SessionRevertCause.WaitFailed,
                });
            }

            bool afterStop = false;
            if (stage && request.StopFirst)
            {
                if (!request.RestoreFiles && await CheckKeepFilesAsync().ConfigureAwait(false) is { } cannotKeep) return cannotKeep;
                if (await StopAsync().ConfigureAwait(false) is { } failed) return failed;
                afterStop = true;
            }
            while (true)
            {
                bool sent = false;
                bool Send(Action send) => Start(() => { sent = true; send(); });
                SessionRevertCause cause; int? http = null;
                try
                {
                    SessionControlRevert? accepted = null;
                    if (stage)
                    {
                        if (!request.RestoreFiles && await CheckKeepFilesAsync().ConfigureAwait(false) is { } cannotKeep) return cannotKeep;
                        accepted = await client.StageRevertGuardedAsync(origin.SessionId, request.MessageId!, request.RestoreFiles, Send, sentLifetime).ConfigureAwait(false);
                    }
                    else await client.ClearRevertGuardedAsync(origin.SessionId, Send, sentLifetime).ConfigureAwait(false);
                    Settle(NotificationInteractionStatus.Succeeded);
                    return new(operationId, SessionRevertStatus.Done, SessionRevertCause.None, accepted, true, stopped);
                }
                catch (OperationCanceledException) when (!sent) { throw new Lost(); }
                catch (OpenCodeSessionControlException e) when (e.VerifiedPreEffect)
                {
                    // The server looked and refused before it changed anything: a plain answer, never an unknown.
                    if (e.Kind == SessionControlErrorKind.SessionBusy && stage && !afterStop && request.StopIfBusy)
                    {
                        Settle(NotificationInteractionStatus.Failed); // The refused stage had no effect.
                        // A run the page had not seen can change more files than the idle preview. Ask before stopping it;
                        // a choice already made on unknown/running evidence covers that same uncertainty, so do not ask twice.
                        if (fileDecision?.Knowledge != SessionRevertFileKnowledge.Unknown
                            && await ChooseFilesAsync(running: true).ConfigureAwait(false) is { } cancelledWhileBusy) return cancelledWhileBusy;
                        if (!request.RestoreFiles && await CheckKeepFilesAsync().ConfigureAwait(false) is { } cannotKeep) return cannotKeep;
                        if (await StopAsync().ConfigureAwait(false) is { } failed) return failed;
                        afterStop = true;
                        continue; // The refused stage did not happen, so this is not a second send of it.
                    }
                    Settle(NotificationInteractionStatus.Failed);
                    return NotDone(e.Kind switch
                    {
                        SessionControlErrorKind.SessionBusy => SessionRevertCause.Busy,
                        SessionControlErrorKind.SessionNotFound => SessionRevertCause.SessionNotFound,
                        SessionControlErrorKind.MessageNotFound => SessionRevertCause.MessageNotFound,
                        SessionControlErrorKind.Unauthorized => SessionRevertCause.Unauthorized,
                        _ => SessionRevertCause.Rejected,
                    }, e.StatusCode);
                }
                catch (OpenCodeTimeoutException) { cause = SessionRevertCause.Timeout; }
                catch (OpenCodeSessionControlException e) { cause = e.StatusCode >= 500 ? SessionRevertCause.ServerError : SessionRevertCause.Rejected; http = e.StatusCode; }
                catch (OpenCodeProtocolException) { cause = SessionRevertCause.Rejected; }
                catch (Exception e) when (e is OpenCodeException or System.Net.Http.HttpRequestException or OperationCanceledException or JsonException)
                { cause = SessionRevertCause.Transport; }

                // The request may have reached the server and its reply is missing, late or unreadable. It is never
                // sent again. The session's own state says whether it happened.
                var state = await ReadStateForSettlementAsync(origin, client).ConfigureAwait(false);
                if (state is null)
                    return new(operationId, SessionRevertStatus.Unknown, cause, null, false, stopped, http,
                        Pending: new(origin, request, operationId, cause, http, stopped)); // The protection stays until a read answers.
                bool happened = Happened(request, null, state);
                Settle(happened ? NotificationInteractionStatus.Succeeded : NotificationInteractionStatus.Failed);
                return happened ? new(operationId, SessionRevertStatus.Done, SessionRevertCause.None, state.Revert, true, stopped)
                    : NotDone(cause, http, read: state);
            }
        }
        catch (Lost) { Settle(NotificationInteractionStatus.Failed); return new(operationId, SessionRevertStatus.OriginLost, SessionRevertCause.None, null, false, stopped); }
        catch (OperationCanceledException) { Settle(NotificationInteractionStatus.Failed); return new(operationId, SessionRevertStatus.OriginLost, SessionRevertCause.None, null, false, stopped); }
        finally { lease?.Dispose(); }
    }

    private static async Task<SessionRevertFileDecision> ReadRevertFilesAsync(SessionControlOrigin origin, string messageId,
        bool running, OpenCodeClient client, Func<SessionControlOrigin, bool> owns, CancellationToken ct)
    {
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bound.CancelAfter(RevertFileReadBound);
        bool previousKnown = false, unfinished = running;
        var previous = ImmutableArray<string>.Empty;
        var candidates = new HashSet<string>(StringComparer.Ordinal);
        SessionRevertFileDecision Decide(bool complete) => SessionRevertFilePolicy.Evaluate(new(complete, unfinished,
            candidates.ToImmutableArray(), previousKnown, previous));
        try
        {
            var state = await Read(origin, owns, bound.Token, () => client.GetSessionControlStateAsync(origin.SessionId, bound.Token)).ConfigureAwait(false);
            previousKnown = true;
            previous = state.Revert is null ? ImmutableArray<string>.Empty : state.Revert.Files.Select(file => file.Path).ToImmutableArray();
            // Nothing read before an announced stop proves the final file list. Do not load a transcript only to discard it.
            if (running) return Decide(complete: false);
            var seenMessages = new HashSet<string>(StringComparer.Ordinal);
            var seenCursors = new HashSet<string>(StringComparer.Ordinal);
            string? cursor = null;
            for (var pageNumber = 0; pageNumber < RevertFilePageBudget; pageNumber++)
            {
                var page = await Read(origin, owns, bound.Token, () => client.GetRevertFilePageAsync(origin.SessionId, cursor, bound.Token)).ConfigureAwait(false);
                foreach (var message in page.Messages)
                {
                    if (!seenMessages.Add(message.MessageId)) return Decide(complete: false);
                    if (message.MessageId == messageId) return Decide(complete: message.Type == "user");
                    if (message.Type != "assistant") continue;
                    unfinished |= !message.Completed;
                    if (message.HasSnapshot) candidates.UnionWith(message.Files);
                }
                if (page.Messages.IsEmpty || page.NextCursor is null || !seenCursors.Add(page.NextCursor)) return Decide(complete: false);
                cursor = page.NextCursor;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        catch (Lost) when (bound.IsCancellationRequested && !ct.IsCancellationRequested) { }
        catch (Exception e) when (e is OpenCodeException or System.Net.Http.HttpRequestException) { }
        return Decide(complete: false);
    }

    /// <summary>The action behind "结果未知 · 重新读取": one read of the session state, no request that changes anything.
    /// When the read answers, the outcome is known and the protection of that act is released.</summary>
    public async Task<SessionRevertResult> ResolveRevertAsync(SessionRevertPending pending,
        Func<SessionControlOrigin, bool> owns, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pending); ArgumentNullException.ThrowIfNull(owns);
        var origin = pending.Origin;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, origin.Source.RevocationToken);
        try
        {
            using var lease = await _gate.EnterAsync(origin.Source.Identity, origin.SessionId, linked.Token).ConfigureAwait(false);
            using var client = CreateClient(origin, owns, linked.Token);
            return await ResolveUnderLeaseAsync(lease, client, pending).ConfigureAwait(false);
        }
        catch (Exception e) when (e is Lost or OperationCanceledException)
        { return new(pending.OperationId, SessionRevertStatus.OriginLost, SessionRevertCause.None, null, false, pending.Stopped); }
    }

    /// <summary>
    /// For a page that comes (back) to a session: when the gate still holds a 撤回 / 恢复 whose outcome nobody could
    /// read (the page had moved on, or the app lost its connection), one read of the session state settles it. It
    /// sends nothing that changes the session. Null: nothing of that kind is retained. An unknown outcome must
    /// never stay invisible, so the caller shows what this returns: the boundary found, or "结果未知" with its button.
    /// </summary>
    public async Task<SessionRevertSettlement?> SettleRetainedRevertAsync(SessionControlOrigin origin,
        Func<SessionControlOrigin, bool> owns, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(origin); ArgumentNullException.ThrowIfNull(owns);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, origin.Source.RevocationToken);
        try
        {
            using var lease = await _gate.EnterAsync(origin.Source.Identity, origin.SessionId, linked.Token).ConfigureAwait(false);
            if (lease.GetSessionControlProtection() is not { Kind: SessionControlKind.StageRevert or SessionControlKind.ClearRevert } retained)
                return null;
            using var client = CreateClient(origin, owns, linked.Token);
            // The message of a retained stage is not known here; the request below is never sent, it only names the kind.
            var pending = new SessionRevertPending(origin, new(retained.Kind), retained.OperationId, SessionRevertCause.Transport,
                null, false, retained.TargetFingerprint);
            var result = await ResolveUnderLeaseAsync(lease, client, pending).ConfigureAwait(false);
            var request = result is { Status: SessionRevertStatus.Done, Stage.MessageId: { } staged } ? pending.Request with { MessageId = staged } : pending.Request;
            return new(request, result);
        }
        catch (Exception e) when (e is Lost or OperationCanceledException) { return null; }
    }

    private static async Task<SessionRevertResult> ResolveUnderLeaseAsync(OpenCodeInteractionGate.Lease lease, OpenCodeClient client,
        SessionRevertPending pending)
    {
        var state = await ReadStateForSettlementAsync(pending.Origin, client).ConfigureAwait(false);
        if (state is null)
            return new(pending.OperationId, SessionRevertStatus.Unknown, pending.Cause, null, false, pending.Stopped, pending.HttpStatus, Pending: pending);
        if (lease.GetSessionControlProtection() is { Kind: SessionControlKind.StageRevert or SessionControlKind.ClearRevert } protection
            && protection.OperationId == pending.OperationId)
            lease.ResolveRevertUnknown(protection.OperationId);
        return Happened(pending.Request, pending.TargetFingerprint, state)
            ? new(pending.OperationId, SessionRevertStatus.Done, SessionRevertCause.None, state.Revert, true, pending.Stopped)
            : new(pending.OperationId, SessionRevertStatus.NotDone, pending.Cause, state.Revert, true, pending.Stopped, pending.HttpStatus);
    }

    private static string RevertFingerprint(string sessionId, SessionControlKind kind, string? messageId, bool restoreFiles = true)
        => restoreFiles ? SessionControlJson.Hash(new { SessionId = sessionId, kind = kind.ToString(), MessageId = messageId })
            : SessionControlJson.Hash(new { SessionId = sessionId, kind = kind.ToString(), MessageId = messageId, files = false });

    /// <summary>A stage happened when the session is staged at exactly that message; a clear when no stage is left.
    /// When the message is not known (an act found retained in the gate), the fingerprint it was begun under decides.</summary>
    private static bool Happened(SessionRevertRequest request, string? fingerprint, SessionControlState state)
        => request.Kind != SessionControlKind.StageRevert ? state.Revert is null
            : request.MessageId is { } target ? state.Revert is { } current && current.MessageId == target && (request.RestoreFiles || current.FileCount == 0)
            : state.Revert is { } staged && fingerprint is not null
                && (string.Equals(RevertFingerprint(state.SessionId, request.Kind, staged.MessageId), fingerprint, StringComparison.Ordinal)
                    || staged.FileCount == 0 && string.Equals(RevertFingerprint(state.SessionId, request.Kind, staged.MessageId, false), fingerprint, StringComparison.Ordinal));

    private static async Task<SessionControlState?> ReadStateForSettlementAsync(SessionControlOrigin origin, OpenCodeClient client)
    {
        using var bound = new CancellationTokenSource(SettlementReadBound);
        try { return await client.GetSessionControlStateAsync(origin.SessionId, bound.Token).ConfigureAwait(false); }
        catch (Exception e) when (e is OperationCanceledException or OpenCodeException or System.Net.Http.HttpRequestException
            or InvalidOperationException or ObjectDisposedException) { return null; }
    }

    /// <summary>No lease reacquisition and no prompt/commit POST. canStart checks full origin and exact draft
    /// authority. Unknown stage never means unstaged. NoStage is information, NOT send authorization:
    /// the caller must still apply its existing ordinary/enhanced sender policy.
    /// A staged undo is committed by the send. Without <paramref name="consent"/> that is permitted only by
    /// <see cref="SessionControlContinuationRule.SendsWithoutAsking"/>, decided here from this call's own read;
    /// <paramref name="sends"/> null (kind not stated) always asks. Every other check is the same on both paths,
    /// and the permit binds the send to the stage read here either way.</summary>
    public async Task<SessionControlContinuationPreparation> PrepareContinuationAsync(SessionControlOrigin origin,
        OpenCodeInteractionGate.Lease heldLease, SessionControlDraft draft, SessionControlContinuationConsent? consent,
        Func<SessionControlOrigin, bool> canStart, CancellationToken ct = default, ComposerSubmissionKind? sends = null)
    {
        Validate(origin, new(SessionControlKind.RevertContinuation), draft, canStart);
        if (!heldLease.MatchesScope(origin.Source.Identity, origin.SessionId) || heldLease.GetSessionControlProtection() is not null)
            return new(SessionControlStatus.Blocked, null, null, null);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, origin.Source.RevocationToken);
        try
        {
            using var client = CreateClient(origin, canStart, linked.Token);
            var state = await Read(origin, canStart, linked.Token, () => client.GetSessionControlStateAsync(origin.SessionId, linked.Token)).ConfigureAwait(false);
            if (state.Revert is not { } stage)
                return new(consent is null ? SessionControlStatus.NoStage : SessionControlStatus.ConfirmationRequired, state, null, null);
            if (!heldLease.CanControlSession()) return new(SessionControlStatus.Blocked, state, null, null);
            var required = new SessionControlContinuationConsent(origin, stage.Fingerprint, draft.Fingerprint);
            // An answer given for another stage or draft is never replaced by the no-ask rule: it asks again.
            var unasked = consent is null && SessionControlContinuationRule.SendsWithoutAsking(origin, stage, sends);
            if (required != consent && !unasked) return new(SessionControlStatus.ConfirmationRequired, state, required, null);
            return new(SessionControlStatus.Ready, state, null, new(origin, heldLease, draft, stage));
        }
        catch (Exception e) when (ReadFailure(e) || e is Lost)
        { return new(SessionControlStatus.ConfirmationRequired, null, null, null); }
    }

    /// <summary>Use as the validated prompt/command client's synchronous starter. Exactly one send; no commit call.
    /// null composerKind is the ordinary sender; enhanced sends install BOTH protections atomically.
    /// canStart must still check exact draft/action authority and full operation origin.</summary>
    public bool TryStartContinuation(SessionControlContinuationPermit permit, OpenCodeInteractionGate.Lease heldLease,
        Guid operationId, SessionControlDraft draft, ComposerSubmissionKind? composerKind,
        Func<SessionControlOrigin, bool> canStart, Action start, CancellationToken ct = default, PromptSubmissionIdentity? prompt = null)
    {
        ArgumentNullException.ThrowIfNull(permit); ArgumentNullException.ThrowIfNull(start);
        if (!ReferenceEquals(permit.Lease, heldLease) || !heldLease.MatchesScope(permit.Origin.Source.Identity, permit.Origin.SessionId)
            || permit.Draft != draft || Interlocked.Exchange(ref permit.Consumed, 1) != 0) return false;
        return Fence(permit.Origin, canStart, ct, () =>
        {
            if (composerKind is { } kind) heldLease.BeginComposerContinuation(operationId, kind, permit.Stage.Fingerprint, prompt);
            else heldLease.BeginSessionControl(operationId, SessionControlKind.RevertContinuation, permit.Stage.Fingerprint, prompt);
            permit.OperationId = operationId;
            permit.Paired = composerKind is not null;
            start();
        });
    }

    /// <summary>ownsOperation checks the original stable source/binding/local operation owner, independent of
    /// later draft edits. It does not authorize draft restoration or prove commit from a command 204.</summary>
    public bool CompleteContinuation(SessionControlContinuationPermit permit, OpenCodeInteractionGate.Lease heldLease,
        Guid operationId, NotificationInteractionStatus submissionStatus, NotificationInteractionStatus continuationStatus,
        Func<SessionControlOrigin, bool> ownsOperation)
    {
        if (!ReferenceEquals(permit.Lease, heldLease) || operationId == Guid.Empty || permit.OperationId != operationId) return false;
        return Fence(permit.Origin, ownsOperation, CancellationToken.None, () =>
        {
            if (permit.Paired) heldLease.CompleteComposerContinuation(operationId, submissionStatus, continuationStatus);
            else heldLease.CompleteSessionControl(operationId, continuationStatus);
        });
    }

    private async Task<SessionControlPreviewResult> FreshAsync(SessionControlOrigin origin, SessionControlRequest request,
        SessionControlDraft draft, Func<SessionControlOrigin, bool> current, OpenCodeClient client, CancellationToken ct)
    {
        Task<T> Get<T>(Func<Task<T>> start) => Read(origin, current, ct, start);
        var state = await Get(() => client.GetSessionControlStateAsync(origin.SessionId, ct)).ConfigureAwait(false);
        bool RootMatches(SessionControlState candidate) => candidate.ParentId is null && candidate.Directory == request.Directory
            && candidate.Title == request.ExpectedTitle;
        var rootAction = request.Kind is SessionControlKind.DeleteRoot or SessionControlKind.RenameRoot or SessionControlKind.ArchiveRoot or SessionControlKind.UnarchiveRoot;
        if (rootAction)
        {
            if (!RootMatches(state)) return new(SessionControlStatus.ConfirmationRequired, null);
            // Installed V2 remove interrupts and awaits execution itself; update has no idle/history precondition.
            return new(SessionControlStatus.Ready, new(origin, request, draft, state, null, null,
                SessionControlJson.Hash(new { state.SessionId, state.Directory, state.Title, state.ParentId, state.IsArchived, request, draft })));
        }
        SessionControlModels? catalog = null; SessionControlDefaultModel? inherited = null;
        if (request.Kind == SessionControlKind.SwitchModel)
        {
            catalog = await Get(() => client.GetSelectableModelsAsync(state.Directory, ct)).ConfigureAwait(false);
            if (catalog.Directory != state.Directory || request.Model is null || !catalog.Models.Any(m => m.Offers(request.Model)))
                return new(SessionControlStatus.Blocked, null);
            if (state.Model is null && !origin.ApplyingSendSelection)
            {
                inherited = await Get(() => client.GetDefaultModelAsync(state.Directory, ct)).ConfigureAwait(false);
                if (inherited.Directory != state.Directory) return new(SessionControlStatus.Blocked, null);
            }
            if (state.ParentId is not null || origin.LocalSubmissionInProgress) return new(SessionControlStatus.Blocked, null);
            // switchModel changes subsequent provider turns. Streaming/inbox/history completeness
            // cannot invalidate a configuration choice; the shared lease and fresh catalog still do.
            var selectionFingerprint = SessionControlJson.Hash(new { state.SessionId, state.Directory,
                state.Model, request, draft, selected = catalog.Models.Single(m => m.Offers(request.Model)).Fingerprint,
                inherited = inherited?.Model?.Fingerprint });
            return new(SessionControlStatus.Ready, new(origin, request, draft, state, catalog, inherited, selectionFingerprint));
        }
        // 撤回 / 恢复 have their own entry (RevertAsync); a continuation uses the already-held-lease seam.
        return new(SessionControlStatus.Blocked, null);
    }

    private static void RejectRevert(SessionControlRequest request)
    {
        if (request.Kind is SessionControlKind.StageRevert or SessionControlKind.ClearRevert)
            throw new ArgumentException("Use RevertAsync for a staged revert.", nameof(request));
    }

    private static void Validate(SessionControlOrigin origin, SessionControlRequest request, SessionControlDraft draft,
        Func<SessionControlOrigin, bool> current)
    {
        ArgumentNullException.ThrowIfNull(origin); ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(draft); ArgumentNullException.ThrowIfNull(current);
        // Running-session controls are not model/history preview operations.
        if (!Enum.IsDefined(request.Kind) || request.Kind is SessionControlKind.Interrupt or SessionControlKind.Background || string.IsNullOrWhiteSpace(draft.Fingerprint)
            || !origin.SessionId.StartsWith("ses", StringComparison.Ordinal) || !NotificationArgumentCodec.IsValidRequestId(origin.SessionId))
            throw new ArgumentException("Invalid session control context.");
        if (request.Kind is SessionControlKind.DeleteRoot or SessionControlKind.RenameRoot or SessionControlKind.ArchiveRoot or SessionControlKind.UnarchiveRoot)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(request.Directory);
            if (request.Kind == SessionControlKind.RenameRoot) ArgumentException.ThrowIfNullOrWhiteSpace(request.NewTitle);
        }
    }
    private static bool Fence(SessionControlOrigin origin, Func<SessionControlOrigin, bool> current, CancellationToken ct, Action action)
    {
        bool executed = false;
        return origin.Source.TryExecute(ct, () =>
        {
            if (origin.Source.Revision != origin.Revision || !current(origin)) return;
            action(); executed = true;
        }) && executed;
    }
    private static OpenCodeClient CreateClient(SessionControlOrigin origin, Func<SessionControlOrigin, bool> current, CancellationToken ct)
    {
        OpenCodeClient? client = null;
        if (!Fence(origin, current, ct, () => client = origin.Source.CreateClient())) throw new Lost();
        return client!;
    }
    private static async Task<T> Read<T>(SessionControlOrigin origin, Func<SessionControlOrigin, bool> current,
        CancellationToken ct, Func<Task<T>> start)
    {
        Task<T>? pending = null;
        if (!Fence(origin, current, ct, () => pending = start())) throw new Lost();
        var result = await pending!.ConfigureAwait(false);
        if (!Fence(origin, current, ct, () => { })) throw new Lost();
        return result;
    }
    private static bool ReadFailure(Exception error) => error is OperationCanceledException or OpenCodeException
        or System.Net.Http.HttpRequestException or InvalidOperationException;
    private sealed class Lost : Exception { }
}
