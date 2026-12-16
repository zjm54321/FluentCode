using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.OpenCode.ComputerUse;

namespace FluentCode.Services.OpenCode.ComputerUse
{
    internal sealed record OpenCodeCuaBinding(string ConnectionId, string SessionId);
    internal sealed record OpenCodeCuaAttachment(OpenCodeCuaBinding Binding, IReadOnlyList<string> AcceptedMethods);
    internal sealed record OpenCodeCuaCommand(string Method, JsonElement Parameters);

    internal sealed class OpenCodeCuaRpcException(int status, string? code)
        : OpenCodeException($"CUA RPC 失败（HTTP {status}）。")
    {
        internal int Status => status;
        internal bool Unsupported => status == 404 || code == "rpc.method_not_found";
        internal bool Unavailable => code is "unavailable" or "rpc.unavailable";
        internal bool InvalidInput => code == "rpc.invalid_input";
        internal bool Transient => status is >= 500 and <= 599 && !Unsupported && !Unavailable && !InvalidInput;
    }

    /// <summary>Exact opencode.qol.cua v1 projection. The client supplies the existing authenticated location transport.</summary>
    internal sealed class OpenCodeCuaRpc(OpenCodeClient client, string directory)
    {
        internal async Task<OpenCodeCuaAttachment> AttachAsync(string sessionId, CancellationToken ct,
            string? clientInstanceId = null, string? replaceConnectionId = null)
        {
            var input = new JsonObject
            {
                ["protocolVersion"] = 1, ["sessionID"] = sessionId, ["directory"] = directory, ["clientName"] = "FluentCode",
            };
            if (clientInstanceId is not null) input["clientInstanceID"] = clientInstanceId;
            if (replaceConnectionId is not null) input["replaceConnectionID"] = replaceConnectionId;
            JsonElement output;
            try { output = await SendAsync("attach", input, ct).ConfigureAwait(false); }
            catch (OpenCodeCuaRpcException ex) when (ex.InvalidInput && (clientInstanceId is not null || replaceConnectionId is not null))
            {
                // Older v1 servers reject unknown fields before dispatch, so this request can be retried.
                input.Remove("clientInstanceID");
                input.Remove("replaceConnectionID");
                output = await SendAsync("attach", input, ct).ConfigureAwait(false);
            }
            if (!OpenCodeCuaJson.HasFields(output, "protocolVersion", "connectionID", "sessionID", "acceptedMethods")
                || !output.GetProperty("protocolVersion").ValueEquals(1)
                || !OpenCodeCuaJson.TryUuid(output, "connectionID", out var connectionId)
                || OpenCodeCuaJson.String(output, "sessionID") != sessionId
                || output.GetProperty("acceptedMethods") is not { ValueKind: JsonValueKind.Array } methods
                || methods.GetArrayLength() > OpenCodeCuaNativeProtocol.Methods.Count
                || methods.EnumerateArray().Any(method => method.ValueKind != JsonValueKind.String
                    || !OpenCodeCuaNativeProtocol.Methods.Contains(method.GetString(), StringComparer.Ordinal)))
                throw InvalidOutput();
            return new(new(connectionId, sessionId), methods.EnumerateArray().Select(method => method.GetString()!).ToArray());
        }

        internal Task HeartbeatAsync(OpenCodeCuaBinding binding, CancellationToken ct)
            => SendOkAsync("heartbeat", Identity(binding), ct);

        internal Task DetachAsync(OpenCodeCuaBinding binding, string? reason, CancellationToken ct)
        {
            var input = Identity(binding);
            if (reason is not null) input["reason"] = reason;
            return SendOkAsync("detach", input, ct);
        }

        internal async Task<OpenCodeCuaCommand> PullAsync(OpenCodeCuaBinding binding, string commandId, CancellationToken ct)
        {
            var output = await SendAsync("pull", Request(binding, commandId), ct).ConfigureAwait(false);
            if (!OpenCodeCuaJson.HasFields(output, "method", "params")
                || OpenCodeCuaJson.String(output, "method") is not { } method
                || !OpenCodeCuaNativeProtocol.Methods.Contains(method, StringComparer.Ordinal)
                || output.GetProperty("params") is not { ValueKind: JsonValueKind.Object } parameters)
                throw InvalidOutput();
            return new(method, parameters);
        }

        internal Task RespondAsync(OpenCodeCuaBinding binding, string commandId, JsonNode? result, string? error, CancellationToken ct)
        {
            var input = Request(binding, commandId);
            input["ok"] = error is null;
            if (error is null) input["result"] = result;
            else input["error"] = error;
            return SendOkAsync("respond", input, ct);
        }

        private async Task SendOkAsync(string method, JsonObject input, CancellationToken ct)
        {
            var output = await SendAsync(method, input, ct).ConfigureAwait(false);
            if (!OpenCodeCuaJson.HasFields(output, "ok") || output.GetProperty("ok").ValueKind != JsonValueKind.True)
                throw InvalidOutput();
        }

        private Task<JsonElement> SendAsync(string method, JsonObject input, CancellationToken ct)
            => client.CuaRpcAsync(method, directory, input, ct);

        private static JsonObject Identity(OpenCodeCuaBinding binding)
            => new() { ["connectionID"] = binding.ConnectionId, ["sessionID"] = binding.SessionId };

        private static JsonObject Request(OpenCodeCuaBinding binding, string commandId)
        {
            var input = Identity(binding);
            input["commandID"] = commandId;
            return input;
        }

        private static OpenCodeProtocolException InvalidOutput() => new("CUA RPC 响应不符合 v1 契约。");
    }

    internal static class OpenCodeCuaJson
    {
        internal static string? String(JsonElement value, string name)
            => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property)
                && property.ValueKind == JsonValueKind.String ? property.GetString() : null;

        internal static bool TryUuid(JsonElement value, string name, out string id)
        {
            id = String(value, name) ?? "";
            return id.Length == 36 && id[14] == '4' && id[19] is '8' or '9' or 'a' or 'b' or 'A' or 'B'
                && Guid.TryParseExact(id, "D", out _);
        }

        internal static bool HasFields(JsonElement value, params string[] fields)
            => value.ValueKind == JsonValueKind.Object && value.EnumerateObject().Count() == fields.Length
                && fields.All(field => value.TryGetProperty(field, out _));

        internal static bool ValueEquals(this JsonElement value, int expected)
            => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var actual) && actual == expected;
    }
}

namespace FluentCode.Services.OpenCode
{
    public sealed partial class OpenCodeClient
    {
        internal async Task<JsonElement> CuaRpcAsync(string method, string directory, JsonObject input, CancellationToken ct)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_timeout);
            // Keep canonical Base64 compact on the HTTP wire (the default encoder escapes '+').
            using var content = new StringContent(JsonSerializer.Serialize(new { input }, OpenCodeCuaNativeProtocol.JsonOptions),
                Encoding.UTF8, "application/json");
            try
            {
                using var response = await SendAsync(HttpMethod.Post, "api/rpc/opencode.qol.cua/" + method,
                    LocationQuery(directory), content, timeout.Token).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                if (!response.IsSuccessStatusCode)
                {
                    string? code = null;
                    if (status != 404 && response.Content.Headers.ContentType?.MediaType == "application/json")
                    {
                        try
                        {
                            using var error = JsonDocument.Parse(await ReadResponseBodyAsync(response.Content, timeout.Token).ConfigureAwait(false));
                            code = OpenCodeCuaJson.String(error.RootElement, "type");
                        }
                        catch (JsonException) { }
                    }
                    throw new OpenCodeCuaRpcException(status, code);
                }
                using var document = JsonDocument.Parse(await ReadResponseBodyAsync(response.Content, timeout.Token).ConfigureAwait(false));
                if (!OpenCodeCuaJson.HasFields(document.RootElement, "output"))
                    throw new OpenCodeProtocolException("CUA RPC 缺少 output。");
                return document.RootElement.GetProperty("output").Clone();
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            { throw new OpenCodeTimeoutException("CUA RPC 请求超时；不重试操作。"); }
            catch (JsonException) { throw new OpenCodeProtocolException("CUA RPC 响应不是合法 JSON。"); }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            { throw new OpenCodeTransportException("CUA RPC 连接失败；不重试操作。"); }
        }
    }
}
