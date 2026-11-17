// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FluentCode.Services.NativeUi;

/// <summary>One entry of a card selection as it is worded for display: a name without its "$" and a short value.</summary>
internal sealed record NativeUiCardSelectionEntry(string Name, string Value);

/// <summary>
/// A user message that a native card sent for a button click, split for display only: the user's own sentence and
/// the card data in plain words. <paramref name="More"/> counts further entries that are not listed.
/// The message itself is never changed: copying, editing, withdrawing and resending keep using the full text.
/// </summary>
internal sealed record NativeUiCardSelection(string Sentence, IReadOnlyList<NativeUiCardSelectionEntry> Entries, int More)
{
    /// <summary>Nothing to show beside the sentence (every value was empty).</summary>
    internal bool IsEmpty => Entries.Count == 0 && More == 0;

    /// <summary>The entries on one line: <c>choice：建议 · days：3</c>. Empty when there is nothing to show.</summary>
    internal string Summary
    {
        get
        {
            var text = new StringBuilder();
            foreach (var entry in Entries)
            {
                if (text.Length > 0) text.Append(NativeUiCardSelectionText.EntrySeparator);
                text.Append(entry.Name).Append(NativeUiCardSelectionText.NameSeparator).Append(entry.Value);
            }
            if (More > 0)
            {
                if (text.Length > 0) text.Append(NativeUiCardSelectionText.EntrySeparator);
                text.Append("另有 ").Append(More.ToString(CultureInfo.InvariantCulture)).Append(" 项");
            }
            return text.ToString();
        }
    }

    /// <summary>What a screen reader says for the data part: the label, then the entries.</summary>
    internal string Announcement => IsEmpty ? string.Empty : NativeUiCardSelectionText.Label + "，" + Summary;
}

/// <summary>
/// The text a card click sends, and its strict reading back for display (no WinUI; headless-tested).
/// Written: the user's sentence, a blank line, the marker line, then one line of JSON with the card's
/// <c>context</c> (only when there is one) and <c>formState</c>. Read: only a text whose tail is exactly that is a
/// card selection; a marker anywhere else, extra members or malformed JSON leave the text an ordinary message.
/// </summary>
internal static class NativeUiCardSelectionText
{
    /// <summary>The line that introduces the JSON on the wire. The model is told nothing else about it.</summary>
    internal const string Marker = "[交互卡片选择]";
    /// <summary>The small label the conversation shows in place of the marker.</summary>
    internal const string Label = "卡片选择";
    /// <summary>The name shown for a context that is a single value or a list (an object's members show their own names).</summary>
    internal const string ContextName = "附带";
    internal const string EntrySeparator = " · ";
    internal const string NameSeparator = "：";

    /// <summary>Entries listed before the rest is counted as "另有 N 项".</summary>
    internal const int MaxEntries = 12;
    internal const int MaxNameLength = 40;
    internal const int MaxValueLength = 80;
    internal const int MaxListItems = 5;
    internal const int MaxNestedMembers = 3;
    // A card message is refused above the catalog's string limit (16,384). Anything far longer is not one, and is
    // not parsed on the UI thread.
    private const int MaxTextLength = 131072;
    // Card values go 64 levels deep at most (catalog limit) inside the two wrapper levels.
    private const int MaxJsonDepth = 96;

    private const string ContextMember = "context";
    private const string FormStateMember = "formState";
    // Renderer bookkeeping kept in the form state (flashcard face, a timer's start value): never a user's choice.
    private const string InternalPrefix = "$ui:";

    /// <summary>
    /// The full text of a card click. JSON is written compactly and keeps every character readable: only what JSON
    /// requires is escaped (quote, backslash, control characters), plus the invisible line separators.
    /// <c>context</c> is left out when there is none.
    /// </summary>
    internal static string Compose(string message, JsonNode? context, JsonObject? formState)
    {
        ArgumentNullException.ThrowIfNull(message);
        var text = new StringBuilder(message.Length + 64);
        text.Append(message).Append("\n\n").Append(Marker).Append('\n').Append('{');
        if (context is not null)
        {
            WriteString(text, ContextMember); text.Append(':'); Write(text, context); text.Append(',');
        }
        WriteString(text, FormStateMember); text.Append(':');
        if (formState is null) text.Append("{}"); else Write(text, formState);
        return text.Append('}').ToString();
    }

    /// <summary>The user's sentence alone when <paramref name="text"/> is a card selection; otherwise the text itself.</summary>
    internal static string? Sentence(string? text) => Read(text) is { } selection ? selection.Sentence : text;

    /// <summary>Null unless the tail of <paramref name="text"/> is exactly the marker line and one JSON object with
    /// the known members. Both spellings are read: escaped (\uXXXX) and plain.</summary>
    internal static NativeUiCardSelection? Read(string? text)
    {
        // Cheap refusals first: nearly every message ends here without a scan.
        if (text is null || text.Length < Marker.Length + 8 || text.Length > MaxTextLength || text[^1] != '}') return null;
        var jsonStart = text.LastIndexOfAny(LineBreaks) + 1;
        if (jsonStart <= 0 || text[jsonStart] != '{') return null;
        var markerEnd = BreakBefore(text, jsonStart);
        var markerStart = markerEnd - Marker.Length;
        if (markerStart < 0 || string.CompareOrdinal(text, markerStart, Marker, 0, Marker.Length) != 0) return null;
        // Exactly one blank line between the sentence and the marker, and the sentence as the card sent it: trimmed.
        var blank = BreakBefore(text, markerStart);
        var sentenceEnd = blank < 0 ? -1 : BreakBefore(text, blank);
        if (sentenceEnd <= 0 || char.IsWhiteSpace(text[sentenceEnd - 1]) || char.IsWhiteSpace(text[0])) return null;

        try
        {
            using var document = JsonDocument.Parse(text.AsMemory(jsonStart), new JsonDocumentOptions { MaxDepth = MaxJsonDepth });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            JsonElement? context = null, formState = null;
            var index = 0;
            foreach (var member in root.EnumerateObject())
            {
                // In the order the card writes them, each at most once, and nothing else.
                if (index == 0 && member.NameEquals(ContextMember)) context = member.Value;
                else if (formState is null && member.NameEquals(FormStateMember)) formState = member.Value;
                else return null;
                index++;
            }
            if (formState is not { ValueKind: JsonValueKind.Object } state) return null;

            var entries = new List<NativeUiCardSelectionEntry>();
            var more = 0;
            void Add(string name, JsonElement value)
            {
                var worded = Word(value, 0);
                if (worded.Length == 0) return; // Nothing chosen: null, empty text, empty list or object.
                var entry = new NativeUiCardSelectionEntry(Name(name), worded);
                if (entries.Contains(entry)) return; // The same fact from context and from the form state.
                if (entries.Count < MaxEntries) entries.Add(entry); else more++;
            }
            if (context is { } attached)
            {
                if (attached.ValueKind == JsonValueKind.Object)
                    foreach (var member in attached.EnumerateObject()) Add(member.Name, member.Value);
                else Add(ContextName, attached);
            }
            foreach (var member in state.EnumerateObject())
                if (!member.Name.StartsWith(InternalPrefix, StringComparison.Ordinal)) Add(member.Name, member.Value);
            return new NativeUiCardSelection(text[..sentenceEnd], entries, more);
        }
        // Not JSON, or JSON text that is not valid UTF-16 (half a surrogate pair written as an escape).
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return null; }
    }

    private static readonly char[] LineBreaks = ['\n', '\r'];

    // The start of the line break that ends exactly at <end> (\r\n, \n or \r); -1 when there is none.
    private static int BreakBefore(string text, int end)
    {
        if (end >= 2 && text[end - 2] == '\r' && text[end - 1] == '\n') return end - 2;
        return end >= 1 && text[end - 1] is '\n' or '\r' ? end - 1 : -1;
    }

    // ---- wording ----------------------------------------------------------------------------------------------

    private static string Name(string raw)
    {
        var name = Clean(raw.Length > 1 && raw[0] == '$' ? raw[1..] : raw, MaxNameLength);
        return name.Length == 0 ? "（未命名）" : name;
    }

    /// <summary>A value in plain words on one line; empty when there is nothing to say.</summary>
    private static string Word(JsonElement value, int depth) => value.ValueKind switch
    {
        JsonValueKind.String => Clean(value.GetString() ?? string.Empty, MaxValueLength),
        JsonValueKind.Number => Number(value),
        JsonValueKind.True => "是",
        JsonValueKind.False => "否",
        JsonValueKind.Array => List(value, depth),
        JsonValueKind.Object => Members(value, depth),
        _ => string.Empty,
    };

    private static string Count(int count) => count.ToString(CultureInfo.InvariantCulture) + " 项";

    private static string List(JsonElement list, int depth)
    {
        var count = list.GetArrayLength();
        if (count == 0) return string.Empty;
        if (depth > 0) return Count(count);
        var parts = new List<string>();
        var shown = 0;
        foreach (var item in list.EnumerateArray())
        {
            // A list of lists or objects has no short wording: say how many there are.
            if (item.ValueKind is JsonValueKind.Array or JsonValueKind.Object) return Count(count);
            var worded = Word(item, depth + 1);
            if (worded.Length == 0) continue;
            if (shown++ < MaxListItems) parts.Add(worded);
        }
        if (parts.Count == 0) return string.Empty;
        var text = string.Join("、", parts);
        return Fit(shown > MaxListItems ? text + " 等 " + Count(shown) : text, MaxValueLength);
    }

    private static string Members(JsonElement value, int depth)
    {
        var parts = new List<string>();
        var total = 0;
        var filled = 0;
        foreach (var member in value.EnumerateObject())
        {
            total++;
            if (depth > 0) continue;
            var worded = Word(member.Value, depth + 1);
            if (worded.Length == 0) continue;
            if (filled++ < MaxNestedMembers) parts.Add(Name(member.Name) + " " + worded);
        }
        if (total == 0) return string.Empty;
        if (depth > 0) return Count(total);
        if (parts.Count == 0) return string.Empty;
        var text = string.Join("，", parts);
        return Fit(filled > parts.Count ? text + " 等 " + Count(filled) : text, MaxValueLength);
    }

    private static string Number(JsonElement value)
    {
        if (!value.TryGetDouble(out var number) || !double.IsFinite(number)) return Fit(value.GetRawText(), MaxValueLength);
        if (number == 0) return "0";
        var size = Math.Abs(number);
        if (size < 1e15 && number == Math.Floor(number)) return number.ToString("0", CultureInfo.InvariantCulture);
        return size is >= 1e-4 and < 1e15
            ? number.ToString("0.####", CultureInfo.InvariantCulture)
            : number.ToString("G4", CultureInfo.InvariantCulture);
    }

    /// <summary>One line: white space and control characters become single spaces, direction overrides are dropped.</summary>
    private static string Clean(string raw, int max)
    {
        var text = new StringBuilder(Math.Min(raw.Length, max + 2));
        var space = false;
        foreach (var rune in raw.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune) || Rune.IsControl(rune)) { space = text.Length > 0; continue; }
            // Embedding / override / isolate marks would reorder the names and values beside them on the line.
            if (rune.Value is >= 0x202A and <= 0x202E or >= 0x2066 and <= 0x2069) continue;
            if (space) { text.Append(' '); space = false; }
            text.Append(rune.ToString());
            if (text.Length > max + 2) break; // Enough to know it is over-long; the rest is never shown.
        }
        return Fit(text.ToString(), max);
    }

    private static string Fit(string text, int max)
    {
        if (text.Length <= max) return text;
        var length = max - 1;
        if (char.IsHighSurrogate(text[length - 1])) length--;
        return text[..length].TrimEnd() + "…";
    }

    // ---- writing ----------------------------------------------------------------------------------------------

    private static void Write(StringBuilder text, JsonNode? node)
    {
        switch (node)
        {
            case null:
                text.Append("null");
                break;
            case JsonObject members:
                text.Append('{');
                var first = true;
                foreach (var member in members)
                {
                    if (!first) text.Append(',');
                    first = false;
                    WriteString(text, member.Key); text.Append(':'); Write(text, member.Value);
                }
                text.Append('}');
                break;
            case JsonArray items:
                text.Append('[');
                for (var i = 0; i < items.Count; i++)
                {
                    if (i > 0) text.Append(',');
                    Write(text, items[i]);
                }
                text.Append(']');
                break;
            case JsonValue value when value.TryGetValue<string>(out var content):
                WriteString(text, content);
                break;
            default:
                text.Append(node.ToJsonString()); // Numbers and booleans: ASCII already.
                break;
        }
    }

    private static void WriteString(StringBuilder text, string value)
    {
        text.Append('"');
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            switch (c)
            {
                case '"': text.Append("\\\""); break;
                case '\\': text.Append("\\\\"); break;
                case '\n': text.Append("\\n"); break;
                case '\r': text.Append("\\r"); break;
                case '\t': text.Append("\\t"); break;
                case '\b': text.Append("\\b"); break;
                case '\f': text.Append("\\f"); break;
                default:
                    if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                        text.Append(c).Append(value[++i]);
                    // Half a surrogate pair is not text: the replacement character, as System.Text.Json writes it.
                    else if (char.IsSurrogate(c)) text.Append('\uFFFD');
                    // Control characters and the separators some readers take for a line end.
                    else if (c < ' ' || c is >= '\u007F' and <= '\u009F' or '\u2028' or '\u2029')
                        text.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    else text.Append(c);
                    break;
            }
        }
        text.Append('"');
    }
}
