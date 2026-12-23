using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FluentCode.Services.OpenCode;

/// <summary>OpenCode v2.6.7 Automation.Info; times accept epoch milliseconds and ISO-8601.</summary>
public sealed record OpenCodeAutomationInfo
{
    [JsonPropertyName("id"), JsonRequired] public string Id { get; init; } = "";
    [JsonPropertyName("name"), JsonRequired] public string Name { get; init; } = "";
    [JsonPropertyName("projectID"), JsonRequired] public string ProjectId { get; init; } = "";
    [JsonPropertyName("sessionID")] public string? SessionId { get; init; }
    [JsonPropertyName("directory"), JsonRequired] public string Directory { get; init; } = "";
    [JsonPropertyName("trigger"), JsonRequired] public OpenCodeAutomationTrigger Trigger { get; init; } = new();
    [JsonPropertyName("tz"), JsonRequired] public string Tz { get; init; } = "";
    [JsonPropertyName("action"), JsonRequired] public OpenCodeAutomationAction Action { get; init; } = new();
    [JsonPropertyName("expires"), JsonConverter(typeof(AutomationNullableTimeConverter))] public DateTimeOffset? Expires { get; init; }
    [JsonPropertyName("status"), JsonRequired] public string Status { get; init; } = "";
    [JsonPropertyName("nextDueAt"), JsonConverter(typeof(AutomationNullableTimeConverter))] public DateTimeOffset? NextDueAt { get; init; }
    [JsonPropertyName("runCount"), JsonRequired] public int RunCount { get; init; }
    [JsonPropertyName("lastRunAt"), JsonConverter(typeof(AutomationNullableTimeConverter))] public DateTimeOffset? LastRunAt { get; init; }
    [JsonPropertyName("lastOutcome")] public string? LastOutcome { get; init; }
    [JsonPropertyName("lastOutput")] public string? LastOutput { get; init; }
    [JsonPropertyName("timeout")] public string? Timeout { get; init; }
    [JsonPropertyName("running")] public bool Running { get; init; }
    [JsonIgnore] public string? StateJson { get; init; }
    [JsonPropertyName("state"), JsonConverter(typeof(AutomationRawJsonConverter))] public JsonElement? State
    {
        get => AutomationJson.Parse(StateJson);
        init => StateJson = value?.GetRawText();
    }
    [JsonIgnore] public DateTimeOffset CreatedAt { get; init; }
    [JsonIgnore] public DateTimeOffset UpdatedAt { get; init; }
    [JsonPropertyName("time"), JsonRequired] public OpenCodeAutomationTime Time
    {
        get => new() { Created = CreatedAt, Updated = UpdatedAt };
        init { if (value is null) throw new JsonException("Missing automation time."); CreatedAt = value.Created; UpdatedAt = value.Updated; }
    }
}

public sealed record OpenCodeAutomationTime
{
    [JsonPropertyName("created"), JsonRequired, JsonConverter(typeof(AutomationTimeConverter))] public DateTimeOffset Created { get; init; }
    [JsonPropertyName("updated"), JsonRequired, JsonConverter(typeof(AutomationTimeConverter))] public DateTimeOffset Updated { get; init; }
}

public sealed record OpenCodeAutomationTrigger
{
    [JsonPropertyName("type"), JsonRequired] public string Type { get; init; } = "";
    [JsonPropertyName("at")] public string? At { get; init; }
    [JsonPropertyName("every")] public string? Every { get; init; }
    [JsonPropertyName("cron")] public string? Cron { get; init; }
    [JsonPropertyName("tz")] public string? Tz { get; init; }
    [JsonPropertyName("server")] public string? Server { get; init; }
    [JsonPropertyName("event")] public string? Event { get; init; }
    [JsonIgnore] public string? ArgsJson { get; init; }
    [JsonPropertyName("args")] public JsonElement? Args { get => AutomationJson.Parse(ArgsJson); init => ArgsJson = value?.GetRawText(); }
}

public sealed record OpenCodeAutomationAction
{
    [JsonPropertyName("type"), JsonRequired] public string Type { get; init; } = "";
    [JsonPropertyName("prompt")] public string? Prompt { get; init; }
    [JsonIgnore] public string? TargetSessionId { get; init; }
    [JsonIgnore] public string? TargetSubagent { get; init; }
    [JsonIgnore] public string? TargetModel { get; init; }
    [JsonPropertyName("to")] public OpenCodeAutomationTarget? To
    {
        get => TargetSessionId is null && TargetSubagent is null && TargetModel is null ? null
            : new() { Session = TargetSessionId, Subagent = TargetSubagent, Model = TargetModel };
        init { TargetSessionId = value?.Session; TargetSubagent = value?.Subagent; TargetModel = value?.Model; }
    }
    [JsonPropertyName("code")] public string? Code { get; init; }
    [JsonIgnore] public string? ArgsJson { get; init; }
    [JsonPropertyName("args")] public JsonElement? Args { get => AutomationJson.Parse(ArgsJson); init => ArgsJson = value?.GetRawText(); }
    [JsonPropertyName("command")] public string? Command { get; init; }
}

public sealed record OpenCodeAutomationTarget
{
    [JsonPropertyName("session")] public string? Session { get; init; }
    [JsonPropertyName("subagent")] public string? Subagent { get; init; }
    [JsonPropertyName("model")] public string? Model { get; init; }
}

public sealed record OpenCodeAutomationCreateRequest
{
    [JsonPropertyName("sessionID")] public string? SessionId { get; init; }
    [JsonPropertyName("directory")] public string? Directory { get; init; }
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    [JsonPropertyName("trigger")] public OpenCodeAutomationTrigger Trigger { get; init; } = new();
    [JsonPropertyName("action")] public OpenCodeAutomationAction Action { get; init; } = new();
    [JsonPropertyName("expires")] public string? Expires { get; init; }
    [JsonPropertyName("timeout")] public string? Timeout { get; init; }
    [JsonIgnore] public string? StateJson { get; init; }
    [JsonPropertyName("state")] public JsonElement? State { get => AutomationJson.Parse(StateJson); init => StateJson = value?.GetRawText(); }
}

/// <summary>Omitted fields remain unchanged. Clear/reset flags explicitly remove persisted values.</summary>
public sealed record OpenCodeAutomationUpdateRequest
{
    [JsonPropertyName("name")] public string? Name { get; init; }
    [JsonPropertyName("trigger")] public OpenCodeAutomationTrigger? Trigger { get; init; }
    [JsonPropertyName("action")] public OpenCodeAutomationAction? Action { get; init; }
    [JsonIgnore] public string? Expires { get; init; }
    [JsonIgnore] public string? Timeout { get; init; }
    [JsonIgnore] public string? StateJson { get; init; }
    [JsonIgnore] public bool ClearExpires { get; init; }
    [JsonIgnore] public bool ClearTimeout { get; init; }
    [JsonIgnore] public bool ResetState { get; init; }
    [JsonPropertyName("expires")] public object? ExpiresValue => ClearExpires ? false : Expires;
    [JsonPropertyName("timeout")] public object? TimeoutValue => ClearTimeout ? false : Timeout;
    [JsonPropertyName("state")] public JsonElement? State => ResetState ? AutomationJson.Parse("null") : AutomationJson.Parse(StateJson);
}

internal static class AutomationJson
{
    internal static JsonElement? Parse(string? json) => json is null ? null : JsonSerializer.Deserialize<JsonElement>(json);
    internal static DateTimeOffset ReadTime(ref Utf8JsonReader reader)
    {
        try
        {
            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var millis))
                return DateTimeOffset.FromUnixTimeMilliseconds(millis);
            if (reader.TokenType == JsonTokenType.String && DateTimeOffset.TryParse(reader.GetString(),
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time))
                return time;
        }
        catch (ArgumentOutOfRangeException) { }
        throw new JsonException("Invalid automation UTC timestamp.");
    }
}

internal sealed class AutomationTimeConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => AutomationJson.ReadTime(ref reader);
    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) => writer.WriteNumberValue(value.ToUnixTimeMilliseconds());
}

internal sealed class AutomationNullableTimeConverter : JsonConverter<DateTimeOffset?>
{
    public override DateTimeOffset? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.TokenType == JsonTokenType.Null ? null : AutomationJson.ReadTime(ref reader);
    public override void Write(Utf8JsonWriter writer, DateTimeOffset? value, JsonSerializerOptions options)
    { if (value is { } time) writer.WriteNumberValue(time.ToUnixTimeMilliseconds()); else writer.WriteNullValue(); }
}

internal sealed class AutomationRawJsonConverter : JsonConverter<JsonElement?>
{
    public override bool HandleNull => true;
    public override JsonElement? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        return document.RootElement.Clone();
    }
    public override void Write(Utf8JsonWriter writer, JsonElement? value, JsonSerializerOptions options)
    { if (value is { } json) json.WriteTo(writer); else writer.WriteNullValue(); }
}
