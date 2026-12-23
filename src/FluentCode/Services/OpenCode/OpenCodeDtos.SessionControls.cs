using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentCode.Services.Notifications;

namespace FluentCode.Services.OpenCode;

public sealed record SessionControlModelRef(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("providerID")] string ProviderId,
    [property: JsonPropertyName("variant"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Variant = null);
public sealed record SessionControlModel(string Id, string ModelId, string ProviderId, string Name, bool Enabled,
    ImmutableArray<string> Variants, string Fingerprint)
{
    public string? DefaultVariant { get; init; }
    public bool Offers(SessionControlModelRef model) => Enabled && Id == model.Id && ProviderId == model.ProviderId
        // The server canonicalizes an omitted/base selection to "default" in session state;
        // catalogs need not list that sentinel among their named variants.
        && (model.Variant is null or "default" || Variants.Contains(model.Variant, StringComparer.Ordinal));
}
public sealed record SessionControlModels(string Directory, ImmutableArray<SessionControlModel> Models);
public sealed record SessionControlDefaultModel(string Directory, SessionControlModel? Model);
/// <summary>One entry of the server's <c>revert.files</c>: what the staged undo did to a file (path relative to the
/// project). The patch text is not kept.</summary>
public sealed record SessionControlRevertFile(string Path, string Status, int Additions, int Deletions);
/// <summary><paramref name="HasSnapshot"/> false means the server had no file snapshot for this directory (not a Git
/// repository, or the capture failed): the undo then changed no file and <see cref="Files"/> is empty.</summary>
public sealed record SessionControlRevert(string MessageId, string? PartId, bool HasSnapshot, int FileCount, string Fingerprint)
{
    public bool MayHaveFileEffects => HasSnapshot || FileCount != 0;
    public ImmutableArray<SessionControlRevertFile> Files { get; init; } = ImmutableArray<SessionControlRevertFile>.Empty;
}
/// <summary>Model == null means ABSENT/inherited, never an explicit wire null.</summary>
public sealed record SessionControlState(string SessionId, string Directory, SessionControlModelRef? Model,
    SessionControlRevert? Revert, string Fingerprint)
{
    public string? Title { get; init; }
    public string? ParentId { get; init; }
    public bool IsArchived { get; init; }
}

/// <summary>File evidence for all assistant messages after a withdrawal target, including a previously staged tail.
/// Candidate paths are the server's snapshot.files, not net turn diffs. The previous stage is read separately because
/// moving a stage restores its files even when the new request carries files:false.</summary>
public sealed record SessionRevertFileEvidence(bool TailComplete, bool RunningOrUnfinished,
    ImmutableArray<string> CandidatePaths, bool PreviousStageKnown, ImmutableArray<string> PreviousStagePaths);

/// <summary>Metadata only, read newest first for the withdrawal file plan; no text, attachments or patches are retained.</summary>
public sealed record SessionRevertFileMessage(string MessageId, string Type, bool Completed, bool HasSnapshot, ImmutableArray<string> Files);
public sealed record SessionRevertFilePage(ImmutableArray<SessionRevertFileMessage> Messages, string? NextCursor);

public enum SessionRevertFileKnowledge { NoFiles, PossibleFiles, Unknown }
public enum SessionRevertFileChoice { RestoreFiles, KeepFiles, Cancelled }

/// <summary>Pure withdrawal decision. Only a complete, settled tail and a known previous stage can prove no files.
/// Unknown evidence never invents a count. KeepFiles is offered only when files:false would restore no previous files.</summary>
public sealed record SessionRevertFileDecision(SessionRevertFileKnowledge Knowledge, ImmutableArray<string> Files, bool CanKeepFiles)
{
    public bool RequiresConfirmation => Knowledge != SessionRevertFileKnowledge.NoFiles;
    public ImmutableArray<SessionRevertFileChoice> Choices => !RequiresConfirmation
        ? ImmutableArray<SessionRevertFileChoice>.Empty
        : CanKeepFiles
            ? ImmutableArray.Create(SessionRevertFileChoice.RestoreFiles, SessionRevertFileChoice.KeepFiles, SessionRevertFileChoice.Cancelled)
            : ImmutableArray.Create(SessionRevertFileChoice.RestoreFiles, SessionRevertFileChoice.Cancelled);
}

public static class SessionRevertFilePolicy
{
    public static SessionRevertFileDecision Evaluate(SessionRevertFileEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        var canKeepFiles = evidence.PreviousStageKnown && evidence.PreviousStagePaths.IsDefaultOrEmpty;
        if (!evidence.TailComplete || evidence.RunningOrUnfinished || !evidence.PreviousStageKnown)
            return new(SessionRevertFileKnowledge.Unknown, ImmutableArray<string>.Empty, canKeepFiles);

        var paths = new SortedSet<string>(StringComparer.Ordinal);
        if (!evidence.CandidatePaths.IsDefaultOrEmpty) paths.UnionWith(evidence.CandidatePaths);
        if (!evidence.PreviousStagePaths.IsDefaultOrEmpty) paths.UnionWith(evidence.PreviousStagePaths);
        return new(paths.Count == 0 ? SessionRevertFileKnowledge.NoFiles : SessionRevertFileKnowledge.PossibleFiles,
            paths.ToImmutableArray(), canKeepFiles);
    }
}

/// <summary>What <c>experimental.session.wait</c> said. <see cref="Unsupported"/>: the server has no such route.</summary>
public enum SessionWaitOutcome { Idle, TimedOut, SessionNotFound, Unsupported, Failed }
// SessionNotFound preserves the public tag; it can reflect session/location lookup, not a bad model.
public enum SessionControlErrorKind { Unclassified, InvalidRequest, Unauthorized, SessionNotFound, MessageNotFound, SessionBusy, LocationNotFound }
/// <summary>Allowlisted error identity only, never server message/body. Unknown post-start failures retain protection.</summary>
public sealed class OpenCodeSessionControlException : OpenCodeException
{
    internal OpenCodeSessionControlException(int status, SessionControlErrorKind kind, bool verifiedPreEffect, bool isEmptySession = false)
        : base($"Session control HTTP {status} ({kind}).")
    { StatusCode = status; Kind = kind; VerifiedPreEffect = verifiedPreEffect; IsEmptySession = isEmptySession; }
    public int StatusCode { get; }
    public SessionControlErrorKind Kind { get; }
    public bool VerifiedPreEffect { get; }
    /// <summary>Only the verified fork InvalidRequestError kind=empty_session; no server text is retained.</summary>
    public bool IsEmptySession { get; }
}

/// <summary>Strict bounded-control projections; no model headers/settings or attachment URI material is retained.</summary>
internal static class SessionControlJson
{
    internal static OpenCodeProtocolException Invalid() => new("Malformed session-control response.");
    internal static JsonElement Object(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) throw Invalid();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in value.EnumerateObject()) if (!names.Add(item.Name)) throw Invalid();
        return value;
    }
    internal static JsonElement Required(JsonElement value, string name)
        => Object(value).TryGetProperty(name, out var property) ? property : throw Invalid();
    internal static string Text(JsonElement value)
        => value.ValueKind == JsonValueKind.String ? value.GetString()! : throw Invalid();
    internal static string Nonempty(JsonElement value)
        => Text(value) is { } text && !string.IsNullOrWhiteSpace(text) ? text : throw Invalid();
    internal static string? OptionalText(JsonElement value, string name)
        => Object(value).TryGetProperty(name, out var item) ? Nonempty(item) : null;
    internal static JsonElement Array(JsonElement value)
        => value.ValueKind == JsonValueKind.Array ? value : throw Invalid();
    internal static bool Boolean(JsonElement value)
        => value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : throw Invalid();
    internal static double Number(JsonElement value)
        => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number) ? number : throw Invalid();
    internal static long Integer(JsonElement value)
        => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : throw Invalid();
    internal static void Id(string value, string prefix)
    {
        if (!value.StartsWith(prefix, StringComparison.Ordinal) || !NotificationArgumentCodec.IsValidRequestId(value)) throw Invalid();
    }
    internal static string Directory(JsonElement root) => Nonempty(Required(Required(root, "location"), "directory"));

    internal static SessionControlModelRef ModelRef(JsonElement value)
    {
        Object(value);
        return new(Nonempty(Required(value, "id")), Nonempty(Required(value, "providerID")), OptionalText(value, "variant"));
    }
    internal static SessionControlModel Model(JsonElement value)
    {
        var reference = ModelRef(value);
        var modelId = Nonempty(Required(value, "modelID")); // Provider-facing ID is not the catalog alias.
        var name = Nonempty(Required(value, "name"));
        var capabilities = Required(value, "capabilities");
        Boolean(Required(capabilities, "tools"));
        foreach (var direction in new[] { "input", "output" })
            foreach (var modality in Array(Required(capabilities, direction)).EnumerateArray()) Nonempty(modality);
        var variants = ImmutableArray.CreateBuilder<string>();
        foreach (var variant in Array(Required(value, "variants")).EnumerateArray())
        {
            var id = Nonempty(Required(variant, "id"));
            ModelMetadata(variant);
            if (variants.Contains(id)) throw Invalid();
            variants.Add(id);
        }
        Number(Required(Required(value, "time"), "released"));
        foreach (var cost in Array(Required(value, "cost")).EnumerateArray())
        {
            Number(Required(cost, "input")); Number(Required(cost, "output"));
            Number(Required(Required(cost, "cache"), "read")); Number(Required(Required(cost, "cache"), "write"));
            if (cost.TryGetProperty("tier", out var tier))
            { if (Text(Required(tier, "type")) != "context") throw Invalid(); Integer(Required(tier, "size")); }
        }
        if (Nonempty(Required(value, "status")) is not ("alpha" or "beta" or "deprecated" or "active")) throw Invalid();
        var enabled = Boolean(Required(value, "enabled"));
        var limit = Required(value, "limit");
        foreach (var field in new[] { "context", "output" })
            Integer(Required(limit, field));
        if (limit.TryGetProperty("input", out var input)) Integer(input);
        foreach (var optional in new[] { "canonical", "family", "package" })
            if (value.TryGetProperty(optional, out var item)) Text(item);
        if (value.TryGetProperty("compatibility", out var compatibility)) Object(compatibility);
        ModelMetadata(value);
        var defaultVariant = value.TryGetProperty("experimental", out var experimental)
            ? OptionalText(Object(experimental), "defaultVariant") : null;
        return new(reference.Id, modelId, reference.ProviderId, name, enabled, variants.ToImmutable(), Fingerprint(value))
            { DefaultVariant = defaultVariant };
    }
    private static void ModelMetadata(JsonElement value)
    {
        foreach (var optional in new[] { "settings", "body" })
            if (value.TryGetProperty(optional, out var item)) Object(item);
        if (value.TryGetProperty("headers", out var headers))
            foreach (var header in Object(headers).EnumerateObject()) Text(header.Value);
    }
    internal static SessionControlRevert Revert(JsonElement value)
    {
        var id = Nonempty(Required(value, "messageID")); Id(id, "msg_");
        var part = OptionalText(value, "partID");
        bool snapshot = value.TryGetProperty("snapshot", out var snapshotValue);
        if (snapshot) Text(snapshotValue);
        var files = ImmutableArray.CreateBuilder<SessionControlRevertFile>();
        if (value.TryGetProperty("files", out var array))
            foreach (var file in Array(array).EnumerateArray())
            {
                var path = Text(Required(file, "file")); Text(Required(file, "patch"));
                long additions = Integer(Required(file, "additions")), deletions = Integer(Required(file, "deletions"));
                if (additions is < 0 or > int.MaxValue || deletions is < 0 or > int.MaxValue) throw Invalid();
                var status = Nonempty(Required(file, "status"));
                if (status is not ("added" or "deleted" or "modified")) throw Invalid();
                files.Add(new(path, status, (int)additions, (int)deletions));
            }
        return new(id, part, snapshot, files.Count, Fingerprint(value)) { Files = files.ToImmutable() };
    }

    internal static SessionRevertFilePage RevertFilePage(JsonElement root)
    {
        var data = Array(Required(root, "data"));
        if (data.GetArrayLength() > 100) throw Invalid();
        var messages = ImmutableArray.CreateBuilder<SessionRevertFileMessage>();
        foreach (var row in data.EnumerateArray())
        {
            var id = Nonempty(Required(row, "id")); Id(id, "msg_");
            var type = Nonempty(Required(row, "type"));
            if (type is not (OpenCodeMessageTypes.AgentSwitched or OpenCodeMessageTypes.ModelSwitched
                or OpenCodeMessageTypes.LocationSwitched or OpenCodeMessageTypes.User or OpenCodeMessageTypes.Synthetic
                or OpenCodeMessageTypes.System or OpenCodeMessageTypes.Skill or OpenCodeMessageTypes.Shell
                or OpenCodeMessageTypes.Assistant or OpenCodeMessageTypes.Compaction or OpenCodeMessageTypes.Idle)) throw Invalid();
            bool completed = true, hasSnapshot = false;
            var files = ImmutableArray.CreateBuilder<string>();
            if (type == "assistant")
            {
                var time = Required(row, "time"); Number(Required(time, "created"));
                completed = time.TryGetProperty("completed", out var end);
                if (completed) Number(end);
                if (row.TryGetProperty("snapshot", out var snapshot))
                {
                    Object(snapshot);
                    hasSnapshot = snapshot.TryGetProperty("start", out var start);
                    if (hasSnapshot) Nonempty(start);
                    if (snapshot.TryGetProperty("files", out var paths))
                        foreach (var path in Array(paths).EnumerateArray()) files.Add(Nonempty(path));
                }
            }
            messages.Add(new(id, type, completed, hasSnapshot, files.ToImmutable()));
        }
        var cursor = Required(root, "cursor"); Object(cursor);
        var next = cursor.TryGetProperty("next", out var nextValue) && nextValue.ValueKind != JsonValueKind.Null ? Nonempty(nextValue) : null;
        return new(messages.ToImmutable(), next);
    }

    internal static SessionControlState State(JsonElement root, string sessionId)
    {
        var value = Required(root, "data");
        if (Nonempty(Required(value, "id")) != sessionId) throw Invalid();
        Nonempty(Required(value, "projectID")); Number(Required(value, "cost"));
        Object(Required(value, "tokens"));
        var time = Required(value, "time");
        Number(Required(time, "created")); Number(Required(time, "updated"));
        bool archived = time.TryGetProperty("archived", out var archivedAt);
        if (archived) Number(archivedAt);
        var model = value.TryGetProperty("model", out var m) ? ModelRef(m) : null;
        var revert = value.TryGetProperty("revert", out var r) ? Revert(r) : null;
        var directory = Directory(value);
        return new(sessionId, directory, model, revert, Hash(new { sessionId, directory, model, stage = revert?.Fingerprint }))
        {
            Title = value.TryGetProperty("title", out var title) && title.ValueKind != JsonValueKind.Null ? Text(title) : null,
            ParentId = OptionalText(value, "parentID"),
            IsArchived = archived,
        };
    }

    internal static string Hash<T>(T value) => Fingerprint(JsonSerializer.SerializeToElement(value));
    internal static string Fingerprint(JsonElement value)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream)) Canonical(writer, value);
        return Convert.ToHexString(SHA256.HashData(stream.ToArray()));
    }
    private static void Canonical(Utf8JsonWriter writer, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            Object(value);
            writer.WriteStartObject();
            foreach (var property in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
            { writer.WritePropertyName(property.Name); Canonical(writer, property.Value); }
            writer.WriteEndObject();
        }
        else if (value.ValueKind == JsonValueKind.Array)
        { writer.WriteStartArray(); foreach (var item in value.EnumerateArray()) Canonical(writer, item); writer.WriteEndArray(); }
        else value.WriteTo(writer);
    }
}
