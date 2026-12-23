using System;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace FluentCode.Services.OpenCode;

/// <summary>Pure formatting of v2.6.7 PublicSessionTransfer. No network, UI, file reads or DTO round-trip loss.</summary>
public static class OpenCodeSessionExportFormatter
{
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    internal static JsonElement Validate(JsonElement root, string? sessionId = null)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("info", out var info)
            || info.ValueKind != JsonValueKind.Object || Text(info, "id") is not { Length: > 0 } id
            || sessionId is not null && id != sessionId || !data.TryGetProperty("messages", out var messages)
            || messages.ValueKind != JsonValueKind.Array)
            throw new OpenCodeProtocolException("会话导出响应缺少有效的 data/info/messages。");
        return data;
    }

    public static string Json(string transferJson)
    {
        using var document = Parse(transferJson);
        Validate(document.RootElement);
        return JsonSerializer.Serialize(document.RootElement, Pretty) + "\n";
    }

    public static string SuggestedFileName(string? title, string sessionId, bool markdown)
    {
        var name = SanitizeName(title);
        if (name.Length == 0) name = SanitizeName(sessionId);
        if (name.Length == 0) name = "session";
        // Windows device names are reserved even with an extension.
        var stem = name.Split('.')[0];
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase)
            || stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && stem[3] is >= '1' and <= '9')
            name = "_" + name;
        return name + (markdown ? ".md" : ".json");
    }

    private static string SanitizeName(string? value)
    {
        var name = new string((value ?? "").Select(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (name.Length > 120) name = name[..120].TrimEnd().TrimEnd('.');
        return name;
    }

    public static string Markdown(string transferJson)
    {
        using var document = Parse(transferJson);
        var data = Validate(document.RootElement);
        var info = data.GetProperty("info");
        var result = new StringBuilder();
        result.Append("# ").Append(Escape(Text(info, "title") ?? Text(info, "id")!)).Append("\n\n");
        Fact(result, "Session ID", Text(info, "id"));
        Fact(result, "Directory", Text(Field(info, "location"), "directory"));
        Fact(result, "Created", Timestamp(Field(info, "time"), "created"));
        Fact(result, "Updated", Timestamp(Field(info, "time"), "updated"));
        result.Append('\n');
        foreach (var message in data.GetProperty("messages").EnumerateArray())
        {
            var type = Text(message, "type") ?? "message";
            result.Append("## ").Append(Escape(type switch { "user" => "User", "assistant" => "Assistant", _ => type }))
                .Append("\n\n");
            Fact(result, "Message ID", Text(message, "id"));
            Fact(result, "Created", Timestamp(Field(message, "time"), "created"));
            Fact(result, "Agent", Text(message, "agent"));
            var model = Field(message, "model");
            Fact(result, "Model", Text(model, "id"));
            result.Append('\n');
            var rendered = false;
            if (Text(message, "text") is { Length: > 0 } text) { result.Append(text).Append("\n\n"); rendered = true; }
            if (Text(message, "description") is { Length: > 0 } description && type != "assistant")
                Fact(result, "Description", description);
            if (Field(message, "content") is { ValueKind: JsonValueKind.Array } content)
                foreach (var part in content.EnumerateArray()) { Part(result, part); rendered = true; }
            if (Field(message, "files") is { ValueKind: JsonValueKind.Array } files)
                foreach (var file in files.EnumerateArray()) { Attachment(result, file); rendered = true; }
            if (type == "shell")
            {
                result.Append("### Shell\n\n");
                Code(result, Text(message, "command") ?? "", "");
                Code(result, Field(message, "output").GetRawTextOrEmpty(), "json");
                rendered = true;
            }
            if (type == "compaction" && Text(message, "summary") is { } summary) { result.Append(summary).Append("\n\n"); rendered = true; }
            if (!rendered) result.Append("_No message content._\n\n");
            // Preserve failures and uncommon message facts without assuming a newer union shape.
            if (Field(message, "error") is { ValueKind: not (JsonValueKind.Undefined or JsonValueKind.Null) } error)
            { result.Append("### Error\n\n"); Code(result, error.GetRawText(), "json"); }
        }
        return result.ToString();
    }

    private static void Part(StringBuilder result, JsonElement part)
    {
        switch (Text(part, "type"))
        {
            case "text":
                result.Append(Text(part, "text") ?? "").Append("\n\n"); break;
            case "reasoning":
                result.Append("### Reasoning\n\n");
                Code(result, Text(part, "text") ?? "", ""); break;
            case "tool":
                result.Append("### Tool: ").Append(Escape(Text(part, "name") ?? "tool")).Append("\n\n");
                var state = Field(part, "state");
                Fact(result, "Status", Text(state, "status"));
                // Input, summaries, output, attachments, warnings and errors stay complete.
                Code(result, state.GetRawTextOrEmpty(), "json"); break;
            case "file":
            case "image":
                Attachment(result, part); break;
            default:
                Code(result, part.GetRawText(), "json"); break;
        }
    }

    private static void Attachment(StringBuilder result, JsonElement file)
    {
        result.Append("### Attachment\n\n");
        Fact(result, "Name", Text(file, "name") ?? Text(file, "filename"));
        Fact(result, "MIME", Text(file, "mime"));
        // Literal references, never active links to untrusted schemes. Inline data is a reference, not a file write.
        var reference = Text(file, "url") ?? Text(file, "uri") ?? Text(file, "path");
        if (reference is not null) Code(result, reference, "");
        else Code(result, file.GetRawText(), "json");
    }

    private static string Escape(string value) => value.Replace("\r", " ").Replace("\n", " ")
        .Replace("\\", "\\\\").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
        .Replace("`", "\\`").Replace("*", "\\*").Replace("_", "\\_").Replace("[", "\\[").Replace("]", "\\]")
        .Replace("#", "\\#");
    private static void Fact(StringBuilder result, string label, string? value)
    { if (value is not null) result.Append("- **").Append(label).Append(":** ").Append(Escape(value)).Append('\n'); }
    private static void Code(StringBuilder result, string value, string language)
    {
        var longest = 0; var run = 0;
        foreach (var c in value) { run = c == '`' ? run + 1 : 0; longest = Math.Max(longest, run); }
        var fence = new string('`', Math.Max(3, longest + 1));
        result.Append(fence).Append(language).Append('\n').Append(value).Append('\n').Append(fence).Append("\n\n");
    }
    private static JsonElement Field(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) ? value : default;
    private static string? Text(JsonElement obj, string name)
        => Field(obj, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
    private static string? Timestamp(JsonElement obj, string name)
    {
        var value = Field(obj, name);
        if (value.ValueKind == JsonValueKind.String) return value.GetString();
        if (value.ValueKind != JsonValueKind.Number) return null;
        if (value.TryGetInt64(out var milliseconds))
            try { return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).ToString("O", System.Globalization.CultureInfo.InvariantCulture); }
            catch (ArgumentOutOfRangeException) { }
        return value.GetRawText();
    }
    private static string GetRawTextOrEmpty(this JsonElement value)
        => value.ValueKind == JsonValueKind.Undefined ? "" : value.GetRawText();
    private static JsonDocument Parse(string json)
    {
        try { return JsonDocument.Parse(json); }
        catch (JsonException) { throw new OpenCodeProtocolException("会话导出不是有效 JSON。"); }
    }
}
