using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.Notifications;

namespace FluentCode.Services.OpenCode;

public enum OpenCodeOperationRecoveryStatus { Matched, NotMatched, Unconfirmed, ReleaseAvailable, ReleasedUnknown, ReadFailed, NotApplicable }
/// <summary>A current authoritative observation, not a replay or a claim about a late request's future arrival.</summary>
public sealed record OpenCodeOperationRecoveryResult(RetainedSessionOperation Operation,
    OpenCodeOperationRecoveryStatus Status, bool ProtectionRetained, SessionControlState? State = null)
{
    public OpenCodeInboxUser? Receipt { get; init; }
    public bool ReceiptInInbox { get; init; }
    public bool RevertReadSucceeded { get; init; }
}

/// <summary>A single-use fresh read, valid only with its still-held original lease. Not mutation success proof.</summary>
public sealed class OpenCodeOperationReleaseRead
{
    internal OpenCodeOperationReleaseRead(OpenCodeInteractionGate.Lease lease, string endpoint, string session,
        OpenCodeOperationRecoveryResult observation, CancellationToken revocation)
    { Lease = lease; Endpoint = endpoint; Session = session; Observation = observation; Revocation = revocation; }
    internal OpenCodeInteractionGate.Lease Lease { get; }
    internal string Endpoint { get; }
    internal string Session { get; }
    internal CancellationToken Revocation { get; }
    private int _used;
    public OpenCodeOperationRecoveryResult Observation { get; }
    internal bool Consume() => Interlocked.Exchange(ref _used, 1) == 0;
}
public sealed record OpenCodeOperationReleaseReview(OpenCodeOperationRecoveryResult Observation, OpenCodeOperationReleaseRead? Read);

/// <summary>One bounded read while the caller holds the exact session lease. Page navigation cannot settle it;
/// source revocation can cancel the read. The read never starts a mutation or releases another operation.</summary>
public static class OpenCodeOperationRecovery
{
    public static readonly TimeSpan ReadBound = TimeSpan.FromSeconds(10);

    public static string ModelFingerprint(string sessionId, SessionControlModelRef model)
        => SessionControlJson.Hash(new { SessionId = sessionId, Kind = SessionControlKind.SwitchModel.ToString(),
            Model = model with { Variant = model.Variant ?? "default" } });

    public static bool CanRead(RetainedSessionOperation operation)
        => CanExplicitlyRelease(operation) || operation is { Composer: null, Control.Kind: SessionControlKind.SwitchModel or SessionControlKind.Interrupt
            or SessionControlKind.RenameRoot or SessionControlKind.DeleteRoot or SessionControlKind.ArchiveRoot or SessionControlKind.UnarchiveRoot };

    public static bool CanExplicitlyRelease(RetainedSessionOperation operation)
        => (operation.Composer is null || operation.Control is null || operation.Composer.OperationId == operation.Control.OperationId)
        && (operation.Composer is { Kind: ComposerSubmissionKind.Prompt or ComposerSubmissionKind.Command }
                && operation.Control is null or { Kind: SessionControlKind.RevertContinuation }
            || operation.Composer is null && operation.Control is { Kind: SessionControlKind.RevertContinuation or SessionControlKind.Background
                or SessionControlKind.ApplySessionPreset or SessionControlKind.ClearEncryptedContents or SessionControlKind.ForkSession });

    public static bool IsPrompt(RetainedSessionOperation operation)
        => operation.Prompt is { TextFingerprint: not null }
        && operation.Composer is not { Kind: not ComposerSubmissionKind.Prompt }
        && operation.Control is not { Kind: not SessionControlKind.RevertContinuation };

    public static string RootFingerprint(string sessionId, SessionControlKind kind, string? title = null)
        => SessionControlJson.Hash(new { SessionId = sessionId, Kind = kind.ToString(), Title = kind == SessionControlKind.RenameRoot ? title : null });

    public static string ForkFingerprint(string sessionId, string? beforeMessageId)
        => SessionControlJson.Hash(new { SessionId = sessionId, Kind = SessionControlKind.ForkSession.ToString(), Before = beforeMessageId });

    public static async Task<OpenCodeOperationRecoveryResult> ReadAndResolveAsync(OpenCodeInteractionGate.Lease lease,
        OpenCodeClient client, string endpointIdentity, string sessionId, RetainedSessionOperation operation,
        CancellationToken sourceRevocation = default)
    {
        ArgumentNullException.ThrowIfNull(lease); ArgumentNullException.ThrowIfNull(client); ArgumentNullException.ThrowIfNull(operation);
        if (!lease.MatchesScope(endpointIdentity, sessionId) || lease.GetRetainedOperation() != operation || !CanRead(operation))
            return new(operation, OpenCodeOperationRecoveryStatus.NotApplicable, lease.GetRetainedOperation() is not null);
        if (IsPrompt(operation))
            return await ReadPromptAsync(lease, client, sessionId, operation, sourceRevocation, protectedOperation: true).ConfigureAwait(false);
        if (CanExplicitlyRelease(operation))
            return await ReadUnknownStateAsync(client, sessionId, operation, sourceRevocation).ConfigureAwait(false);
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(sourceRevocation);
        bound.CancelAfter(ReadBound); // Read timeout only: it never expires a protection.
        try
        {
            bound.Token.ThrowIfCancellationRequested();
            SessionControlState? state = null;
            bool matched;
            if (operation.Control!.Kind == SessionControlKind.Interrupt)
            {
                var active = await client.GetActiveSessionsAsync(bound.Token).ConfigureAwait(false);
                bool running = active.Data!.TryGetValue(sessionId, out var entry);
                if (running && entry!.Type != "running")
                    throw new OpenCodeProtocolException("Active session type is not supported for interrupt settlement.");
                matched = !running; // This foreground session only, never another session or background Job.
            }
            else
            {
                state = await client.GetSessionControlStateAsync(sessionId, bound.Token).ConfigureAwait(false);
                matched = operation.Control.Kind switch
                {
                    SessionControlKind.RenameRoot => RootFingerprint(sessionId, SessionControlKind.RenameRoot, state.Title) == operation.Control.TargetFingerprint,
                    SessionControlKind.ArchiveRoot => state.IsArchived,
                    SessionControlKind.UnarchiveRoot => !state.IsArchived,
                    SessionControlKind.DeleteRoot => false, // A valid current Session.Info means the target still exists.
                    _ => state.Model is { } model && ModelFingerprint(sessionId, model) == operation.Control.TargetFingerprint,
                };
            }
            bound.Token.ThrowIfCancellationRequested();
            if (!lease.TryResolveRetainedOperation(operation))
                return new(operation, OpenCodeOperationRecoveryStatus.NotApplicable, lease.GetRetainedOperation() is not null, state);
            return new(operation, matched ? OpenCodeOperationRecoveryStatus.Matched : OpenCodeOperationRecoveryStatus.NotMatched, false, state);
        }
        catch (OpenCodeSessionControlException error) when (operation.Control!.Kind == SessionControlKind.DeleteRoot
            && error.StatusCode == 404 && error.Kind == SessionControlErrorKind.SessionNotFound && !bound.IsCancellationRequested)
        {
            return lease.TryResolveRetainedOperation(operation)
                ? new(operation, OpenCodeOperationRecoveryStatus.Matched, false)
                : new(operation, OpenCodeOperationRecoveryStatus.NotApplicable, lease.GetRetainedOperation() is not null);
        }
        catch (Exception error) when (error is OpenCodeException or HttpRequestException or OperationCanceledException
            or InvalidOperationException or ObjectDisposedException)
        { return new(operation, OpenCodeOperationRecoveryStatus.ReadFailed, true); }
    }

    private static async Task<OpenCodeOperationRecoveryResult> ReadUnknownStateAsync(OpenCodeClient client, string sessionId,
        RetainedSessionOperation operation, CancellationToken revocation)
    {
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(revocation);
        bound.CancelAfter(ReadBound);
        try
        {
            var state = await client.GetSessionControlStateAsync(sessionId, bound.Token).ConfigureAwait(false);
            bound.Token.ThrowIfCancellationRequested();
            return new(operation, OpenCodeOperationRecoveryStatus.ReleaseAvailable, true, state);
        }
        catch (Exception error) when (error is OpenCodeException or HttpRequestException or OperationCanceledException
            or InvalidOperationException or ObjectDisposedException)
        { return new(operation, OpenCodeOperationRecoveryStatus.ReadFailed, true); }
    }

    public static async Task<OpenCodeOperationReleaseReview> ReadForExplicitReleaseAsync(OpenCodeInteractionGate.Lease lease,
        OpenCodeClient client, string endpointIdentity, string sessionId, RetainedSessionOperation operation,
        CancellationToken sourceRevocation = default)
    {
        if (!CanExplicitlyRelease(operation) || !lease.MatchesScope(endpointIdentity, sessionId) || lease.GetRetainedOperation() != operation)
            return new(new(operation, OpenCodeOperationRecoveryStatus.NotApplicable, true), null);
        var observation = await ReadAndResolveAsync(lease, client, endpointIdentity, sessionId, operation, sourceRevocation).ConfigureAwait(false);
        var available = observation.Status is OpenCodeOperationRecoveryStatus.ReleaseAvailable or OpenCodeOperationRecoveryStatus.Unconfirmed
            && observation.State is not null && !sourceRevocation.IsCancellationRequested && lease.GetRetainedOperation() == operation;
        return new(observation, available ? new(lease, endpointIdentity, sessionId, observation, sourceRevocation) : null);
    }

    /// <summary>Called only for the user's explicit risk confirmation, never for a read completion or navigation.</summary>
    public static bool TryReleaseUnknown(OpenCodeInteractionGate.Lease lease, OpenCodeOperationReleaseRead read)
        => ReferenceEquals(lease, read.Lease) && !read.Revocation.IsCancellationRequested
        && lease.MatchesScope(read.Endpoint, read.Session) && lease.GetRetainedOperation() == read.Observation.Operation
        && read.Consume() && lease.TryResolveRetainedOperation(read.Observation.Operation);

    /// <summary>The legacy plaintext sender deliberately has no retained slot. Its read cannot release any other protection.</summary>
    public static Task<OpenCodeOperationRecoveryResult> ReadUnprotectedPromptAsync(OpenCodeInteractionGate.Lease lease,
        OpenCodeClient client, string endpointIdentity, string sessionId, RetainedSessionOperation operation, CancellationToken sourceRevocation = default)
        => !lease.MatchesScope(endpointIdentity, sessionId) || !IsPrompt(operation) || operation.Control is not null
            ? Task.FromResult(new OpenCodeOperationRecoveryResult(operation, OpenCodeOperationRecoveryStatus.NotApplicable, false))
            : ReadPromptAsync(lease, client, sessionId, operation, sourceRevocation, protectedOperation: false);

    private static async Task<OpenCodeOperationRecoveryResult> ReadPromptAsync(OpenCodeInteractionGate.Lease lease,
        OpenCodeClient client, string sessionId, RetainedSessionOperation operation, CancellationToken revocation, bool protectedOperation)
    {
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(revocation);
        bound.CancelAfter(ReadBound);
        try
        {
            var identity = operation.Prompt!;
            OpenCodeInboxUser? receipt = null;
            var inbox = await client.GetInboxAsync(sessionId, bound.Token).ConfigureAwait(false);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in inbox)
            {
                if (item.Id is null || !NotificationArgumentCodec.IsValidRequestId(item.Id) || item.SessionId != sessionId
                    || item.Type is not (OpenCodeInboxItemTypes.User or OpenCodeInboxItemTypes.Synthetic or OpenCodeInboxItemTypes.Compaction or OpenCodeInboxItemTypes.Move)
                    || !ids.Add(item.Id)) throw SessionControlJson.Invalid();
                if (item.Id != identity.MessageId) continue;
                if (item.Type != OpenCodeInboxItemTypes.User || item.Payload is not { } payload
                    || item.Time is null || item.Delivery is not (OpenCodeDeliveryModes.Steer or OpenCodeDeliveryModes.Queue)) throw SessionControlJson.Invalid();
                var text = SessionControlJson.Text(SessionControlJson.Required(payload, "text"));
                if (OpenCodePreparedPrompt.HashText(text) != identity.TextFingerprint) throw SessionControlJson.Invalid();
                receipt = new() { Id = item.Id, SessionId = sessionId, Time = item.Time, Type = OpenCodeInboxItemTypes.User,
                    Payload = payload.Deserialize<OpenCodeUserPromptPayload>(OpenCodeJson.Options), Delivery = item.Delivery };
            }
            var inInbox = receipt is not null;
            if (receipt is null)
            {
                var message = await client.GetPromptMessageAsync(sessionId, identity.MessageId, bound.Token).ConfigureAwait(false);
                if (message is not null)
                {
                    if (OpenCodePreparedPrompt.HashText(message.Text!) != identity.TextFingerprint) throw SessionControlJson.Invalid();
                    receipt = new() { Id = message.Id, SessionId = sessionId, Time = message.Time, Type = OpenCodeInboxItemTypes.User,
                        Payload = new() { Text = message.Text } };
                }
            }
            bound.Token.ThrowIfCancellationRequested();
            if (receipt is null)
            {
                SessionControlState? current = null;
                if (protectedOperation)
                    try { current = await client.GetSessionControlStateAsync(sessionId, bound.Token).ConfigureAwait(false); }
                    catch (Exception error) when (error is OpenCodeException or HttpRequestException or OperationCanceledException or InvalidOperationException) { }
                return new(operation, OpenCodeOperationRecoveryStatus.Unconfirmed, protectedOperation, current) { RevertReadSucceeded = current is not null };
            }
            if (protectedOperation && !lease.TryResolveRetainedOperation(operation))
                return new(operation, OpenCodeOperationRecoveryStatus.NotApplicable, lease.GetRetainedOperation() is not null);
            // Admission is now established. This separate read describes CURRENT revert, not receipt causality.
            SessionControlState? state = null;
            if (operation.Control is not null)
                try { state = await client.GetSessionControlStateAsync(sessionId, bound.Token).ConfigureAwait(false); }
                catch (Exception error) when (error is OpenCodeException or HttpRequestException or OperationCanceledException or InvalidOperationException) { }
            return new(operation, OpenCodeOperationRecoveryStatus.Matched, false, state)
            { Receipt = receipt, ReceiptInInbox = inInbox, RevertReadSucceeded = state is not null };
        }
        catch (Exception error) when (error is OpenCodeException or HttpRequestException or OperationCanceledException
            or InvalidOperationException or ObjectDisposedException or JsonException)
        { return new(operation, OpenCodeOperationRecoveryStatus.ReadFailed, protectedOperation); }
    }
}
