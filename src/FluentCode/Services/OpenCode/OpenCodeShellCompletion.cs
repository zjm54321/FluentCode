using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;

namespace FluentCode.Services.OpenCode;

/// <summary>Machine-origin shell output retained after the live shell registry is collected.</summary>
internal sealed record OpenCodeShellCompletion(string Id, string? Command, string Output, string State, double? Exit, bool Finished)
{
    internal static OpenCodeShellCompletion? Read(OpenCodeMessage message)
    {
        if (message.Type is not ("synthetic" or "system") || Text(message.Metadata, "source") != "shell") return null;
        var text = message.Text ?? string.Join("\n", (message.Content ?? new()).Where(part => part.Type == "text").Select(part => part.Text));
        var body = text;
        var wrapped = OpenCodeBackgroundResult.TryRead(text, "shell", out var attributes, out var output);
        if (wrapped) body = output;
        else if (OpenCodeBackgroundResult.HasUnifiedWrapper(text)) return null;
        var id = Text(message.Metadata, "shellID") ?? Text(message.Metadata, "jobID") ?? attributes?.GetValueOrDefault("id");
        if (string.IsNullOrWhiteSpace(id)) return null;
        double? exit = message.Metadata is { ValueKind: JsonValueKind.Object } metadata && metadata.TryGetProperty("exit", out var value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var code) ? code : null;
        var timeout = message.Metadata is { ValueKind: JsonValueKind.Object } meta && meta.TryGetProperty("timeout", out var timedOut) && timedOut.ValueKind == JsonValueKind.True;
        var state = timeout ? "timeout" : Text(message.Metadata, "state") ?? Text(message.Metadata, "status") ?? attributes?.GetValueOrDefault("state") ?? (exit.HasValue ? "completed" : string.Empty);
        var finished = exit.HasValue || state is "completed" or "exited" or "succeeded" or "success" or "done" or "failed" or "error"
            or "killed" or "interrupted" or "timeout" or "aborted" or "cancelled" or "canceled";
        return new(id, attributes?.GetValueOrDefault("command") ?? message.Description,
            message.Output?.Output ?? Text(message.Metadata, "output") ?? body, state, exit, finished);
    }

    private static string? Text(JsonElement? value, string name)
        => value is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;
}

/// <summary>Read the producer's outer frame only; result text is not XML and is never decoded as such.</summary>
internal static class OpenCodeBackgroundResult
{
    private const string Unified = "background-result";

    internal static bool HasUnifiedWrapper(string text) => Opens(text.TrimStart(), Unified);

    internal static bool TryRead(string text, string kind,
        out Dictionary<string, string>? attributes, out string body)
    {
        attributes = null;
        body = string.Empty;
        var trimmed = text.TrimStart();
        var unified = Opens(trimmed, Unified);
        var tag = unified ? Unified : kind;
        if (!unified && (kind is not ("shell" or "subagent" or "image") || !Opens(trimmed, tag))) return false;
        var closing = "</" + tag + ">";
        var end = trimmed.TrimEnd().Length - closing.Length;
        if (end <= tag.Length + 1 || !trimmed.AsSpan(end, closing.Length).Equals(closing, StringComparison.OrdinalIgnoreCase)) return false;

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var index = tag.Length + 1;
        for (; index < end; index++)
        {
            if (trimmed[index] == '>') break;
            if (!char.IsWhiteSpace(trimmed[index])) return false;
            while (index < end && char.IsWhiteSpace(trimmed[index])) index++;
            if (index >= end) return false;
            if (trimmed[index] == '>') break;

            var start = index;
            while (index < end && (char.IsAsciiLetterOrDigit(trimmed[index]) || trimmed[index] is '_' or '-')) index++;
            if (index == start || index + 1 >= end || trimmed[index] != '=' || trimmed[index + 1] is not ('"' or '\'')) return false;
            var name = trimmed[start..index];
            var quote = trimmed[index + 1];
            start = index + 2;
            index = trimmed.IndexOf(quote, start, end - start);
            if (index < 0) return false;
            // Shell commands and subagent descriptions are interpolated verbatim as the producer's
            // last attribute. If an embedded quote isn't an attribute boundary, use the frame's
            // final quote before the newline-delimited body.
            if ((kind == "shell" && name == "command" || kind == "subagent" && name == "description")
                && !StartsAttribute(trimmed.AsSpan(index + 1, end - index - 1)))
            {
                var frame = trimmed.IndexOf(quote + ">\n", start, end - start, StringComparison.Ordinal);
                if (frame >= 0) index = frame;
            }
            if (!values.TryAdd(name, WebUtility.HtmlDecode(trimmed[start..index]))) return false;
        }
        if (index == end || unified && values.GetValueOrDefault("kind") != kind) return false;

        attributes = values;
        body = trimmed[(index + 1)..end].Trim('\r', '\n');
        return true;
    }

    private static bool Opens(string text, string tag)
        => text.Length > tag.Length + 1 && text[0] == '<'
            && text.AsSpan(1, tag.Length).Equals(tag, StringComparison.OrdinalIgnoreCase)
            && (char.IsWhiteSpace(text[tag.Length + 1]) || text[tag.Length + 1] == '>');

    private static bool StartsAttribute(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty || !char.IsWhiteSpace(text[0])) return false;
        text = text.TrimStart();
        var i = 0;
        while (i < text.Length && (char.IsAsciiLetterOrDigit(text[i]) || text[i] is '_' or '-')) i++;
        return i > 0 && i + 1 < text.Length && text[i] == '=' && text[i + 1] is '"' or '\'';
    }
}
