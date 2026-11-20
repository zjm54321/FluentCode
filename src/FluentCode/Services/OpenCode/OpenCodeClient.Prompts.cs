using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FluentCode.Services.OpenCode;

// Matches packages/schema/src/identifier.ts. Conversation order is the server's seq, never this ID.
internal static class OpenCodeMessageId
{
    private const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
    private static readonly object Sync = new();
    private static long _timestamp;
    private static ulong _counter;

    internal static string Create()
    {
        lock (Sync)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (now != _timestamp) { _timestamp = now; _counter = 0; }
            Span<byte> random = stackalloc byte[14];
            RandomNumberGenerator.Fill(random);
            return Format(now, ++_counter, random);
        }
    }

    internal static string Format(long timestamp, ulong counter, ReadOnlySpan<byte> random)
    {
        if (random.Length != 14) throw new ArgumentException("Expected 14 random bytes.", nameof(random));
        var stamp = unchecked((ulong)timestamp * 0x1000UL + counter) & 0xffffffffffffUL;
        Span<char> suffix = stackalloc char[14];
        for (var index = 0; index < suffix.Length; index++) suffix[index] = Alphabet[random[index] % 62];
        return "msg_" + stamp.ToString("x12", CultureInfo.InvariantCulture) + new string(suffix);
    }
}

// Private immutable transport data. Only the ID and hashes may enter shared protection/display probes.
internal sealed class OpenCodePreparedPrompt
{
    private readonly byte[] _payload;
    internal OpenCodePreparedPrompt(string sessionId, string text, string payloadFingerprint, byte[] payload, string id)
    {
        SessionId = sessionId; Text = text; PayloadFingerprint = payloadFingerprint; _payload = payload;
        Id = id; TextFingerprint = HashText(text);
        using var document = JsonDocument.Parse(payload);
        Delivery = document.RootElement.TryGetProperty("delivery", out var delivery) ? delivery.GetString() : null;
        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output))
        {
            writer.WriteStartObject();
            foreach (var property in document.RootElement.EnumerateObject()) property.WriteTo(writer);
            writer.WriteString("id", id);
            writer.WriteEndObject();
        }
        Body = output.ToArray();
        if (Body.Length > OpenCodeAttachment.MaxRequestBytes)
            throw new ArgumentException("含 Base64、文本及 JSON 转义的请求不得超过 28 MiB。");
    }
    internal string SessionId { get; }
    internal string Text { get; }
    internal string Id { get; }
    internal string PayloadFingerprint { get; }
    internal string TextFingerprint { get; }
    internal string? Delivery { get; }
    internal byte[] Body { get; }
    internal OpenCodePreparedPrompt WithId(string id) => new(SessionId, Text, PayloadFingerprint, _payload, id);
    internal static string HashText(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

public sealed partial class OpenCodeClient
{
    internal async Task<OpenCodePreparedPrompt> PreparePromptAsync(string sessionId, string text,
        IReadOnlyList<PromptFileAttachment>? files, CancellationToken ct, string? delivery = null,
        IReadOnlyList<OpenCodePromptContext>? contexts = null, string? messageId = null)
    {
        ValidateSessionId(sessionId); ArgumentNullException.ThrowIfNull(text);
        if (delivery is not null and not "steer" and not "queue") throw new ArgumentException("Delivery must be steer or queue.", nameof(delivery));
        messageId ??= OpenCodeMessageId.Create();
        ValidateInteractionId(messageId, "msg_", nameof(messageId));
        byte[] Serialize()
        {
            var validated = OpenCodeAttachment.ValidateFiles(files);
            object body = BuildPromptBody(text, validated is { Count: > 0 } ? validated : null, delivery);
            if (contexts is { Count: > 0 })
            {
                if (contexts.Any(c => !c.Matches(text))) throw new ArgumentException("Context mention no longer matches text.", nameof(contexts));
                var fields = new Dictionary<string, object> { ["text"] = text };
                if (validated is { Count: > 0 }) fields["files"] = validated;
                if (delivery is not null) fields["delivery"] = delivery;
                var agents = contexts.Where(c => !c.IsSkill).Select(c => new { name = c.Id,
                    mention = new { start = c.Start, end = c.End, text = "@" + c.Id } }).ToArray();
                var skills = contexts.Where(c => c.IsSkill).DistinctBy(c => c.Id).Select(c => new { id = c.Id,
                    mention = new { start = c.Start, end = c.End, text = "@" + c.Id } }).ToArray();
                if (agents.Length > 0) fields["agents"] = agents;
                if (skills.Length > 0) fields["skills"] = skills;
                body = fields;
            }
            return OpenCodeAttachment.SerializeRequest(body);
        }
        var payload = files is { Count: > 0 } ? await Task.Run(Serialize, ct).ConfigureAwait(false) : Serialize();
        ct.ThrowIfCancellationRequested();
        var hash = OpenCodePreparedPrompt.HashText(_baseUri.AbsoluteUri + "\0" + sessionId + "\0" + Convert.ToHexString(SHA256.HashData(payload)));
        return new(sessionId, text, hash, payload, messageId);
    }

    internal async Task<OpenCodeInboxUser> SendPreparedPromptGuardedAsync(OpenCodePreparedPrompt prompt,
        Func<Action, bool> starter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(prompt); ArgumentNullException.ThrowIfNull(starter);
        ct.ThrowIfCancellationRequested();
        using var content = CreateJsonContent(prompt.Body);
        Task<JsonDocument>? pending = null;
        var invoked = false;
        if (!starter(() =>
        {
            if (invoked) throw new InvalidOperationException("Prompt starter invoked twice.");
            invoked = true;
            pending = SendForJsonAsync(HttpMethod.Post, "api/session/" + Uri.EscapeDataString(prompt.SessionId) + "/prompt", null, content, ct);
        })) throw new OperationCanceledException(ct);
        using var document = await (pending ?? throw new InvalidOperationException("Transport starter did not execute.")).ConfigureAwait(false);
        var receipt = ParsePromptReceipt(document, prompt.SessionId);
        if (receipt.Id != prompt.Id || receipt.Payload!.Text != prompt.Text)
            throw new OpenCodeProtocolException("Prompt receipt does not match the submitted ID and text.");
        return receipt;
    }

    /// <summary>Read one exact durable user message, never a paginated window. Only the matching tagged 404 is absence.</summary>
    internal async Task<OpenCodeMessage?> GetPromptMessageAsync(string sessionId, string messageId, CancellationToken ct)
    {
        ValidateInteractionId(sessionId, "ses", nameof(sessionId));
        ValidateInteractionId(messageId, "msg_", nameof(messageId));
        try
        {
            using var document = await SendSessionControlAsync(HttpMethod.Get,
                "api/session/" + Uri.EscapeDataString(sessionId) + "/message/" + Uri.EscapeDataString(messageId),
                null, null, 200, null, sessionId, messageId, ct).ConfigureAwait(false) ?? throw SessionControlJson.Invalid();
            var data = SessionControlJson.Required(document.RootElement, "data");
            if (SessionControlJson.Text(SessionControlJson.Required(data, "id")) != messageId
                || SessionControlJson.Text(SessionControlJson.Required(data, "type")) != OpenCodeMessageTypes.User)
                throw SessionControlJson.Invalid();
            SessionControlJson.Text(SessionControlJson.Required(data, "text"));
            SessionControlJson.Number(SessionControlJson.Required(SessionControlJson.Required(data, "time"), "created"));
            return RequireData<OpenCodeMessage>(document, "GET api/session/{sessionID}/message/{messageID}");
        }
        catch (OpenCodeSessionControlException error) when (error.StatusCode == 404 && error.Kind == SessionControlErrorKind.MessageNotFound)
        { return null; }
    }
}
