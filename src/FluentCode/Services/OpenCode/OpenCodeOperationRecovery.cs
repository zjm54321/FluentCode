using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.Notifications;

namespace FluentCode.Services.OpenCode;

public enum OpenCodeOperationRecoveryStatus { Matched, NotMatched, ReadFailed, NotApplicable }
/// <summary>A current authoritative observation, not a replay or a claim about a late request's future arrival.</summary>
public sealed record OpenCodeOperationRecoveryResult(RetainedSessionOperation Operation,
    OpenCodeOperationRecoveryStatus Status, bool ProtectionRetained, SessionControlState? State = null);

/// <summary>One bounded read while the caller holds the exact session lease. Page navigation cannot settle it;
/// source revocation can cancel the read. The read never starts a mutation or releases another operation.</summary>
public static class OpenCodeOperationRecovery
{
    public static readonly TimeSpan ReadBound = TimeSpan.FromSeconds(10);

    public static string ModelFingerprint(string sessionId, SessionControlModelRef model)
        => SessionControlJson.Hash(new { SessionId = sessionId, Kind = SessionControlKind.SwitchModel.ToString(),
            Model = model with { Variant = model.Variant ?? "default" } });

    public static bool CanRead(RetainedSessionOperation operation)
        => operation is { Composer: null, Control.Kind: SessionControlKind.SwitchModel or SessionControlKind.Interrupt
            or SessionControlKind.RenameRoot or SessionControlKind.DeleteRoot or SessionControlKind.ArchiveRoot };

    public static string RootFingerprint(string sessionId, SessionControlKind kind, string? title = null)
        => SessionControlJson.Hash(new { SessionId = sessionId, Kind = kind.ToString(), Title = kind == SessionControlKind.RenameRoot ? title : null });

    public static async Task<OpenCodeOperationRecoveryResult> ReadAndResolveAsync(OpenCodeInteractionGate.Lease lease,
        OpenCodeClient client, string endpointIdentity, string sessionId, RetainedSessionOperation operation,
        CancellationToken sourceRevocation = default)
    {
        ArgumentNullException.ThrowIfNull(lease); ArgumentNullException.ThrowIfNull(client); ArgumentNullException.ThrowIfNull(operation);
        if (!lease.MatchesScope(endpointIdentity, sessionId) || lease.GetRetainedOperation() != operation || !CanRead(operation))
            return new(operation, OpenCodeOperationRecoveryStatus.NotApplicable, lease.GetRetainedOperation() is not null);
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
}
