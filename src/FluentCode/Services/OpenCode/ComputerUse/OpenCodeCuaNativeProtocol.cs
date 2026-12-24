using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace FluentCode.Services.OpenCode.ComputerUse;

internal sealed class OpenCodeCuaRefusal(string message) : Exception(message);

/// <summary>Host-side translation between the public Windows CUA v1 and the pinned native helper.</summary>
internal static class OpenCodeCuaNativeProtocol
{
    internal const int MaxRequestBytes = 1024 * 1024;
    internal const int MaxResponseBytes = 8 * 1024 * 1024;
    internal const int MaxEncodedPng = 5 * 1024 * 1024;
    private const int JsonLimit = 512 * 1024;
    internal static readonly JsonSerializerOptions JsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    internal static IReadOnlyList<string> Methods { get; } = Array.AsReadOnly(new[]
    {
        "getCapabilities", "listApps", "findApps", "getApp", "launchApp", "activate", "show", "listWindows", "getState",
        "listActions", "getActionSchema", "performAction", "invoke", "mouseMove", "toggleMouse", "click", "setValue",
        "selectText", "typeText", "paste", "pressKey", "sendKeyEvent", "scroll", "drag", "screenshot",
    });

    internal static object Hello(string runtimeKey)
    {
        var gap = new { quietForMs = 100, maxWaitMs = 1000, events = "all" };
        return new
        {
            type = "hello", protocol = 1, runtimeKey,
            config = new
            {
                maxRequestBytes = MaxRequestBytes, maxResponseBytes = MaxResponseBytes, axTimeoutMs = 5000,
                textEventIntervalMs = 1, screenshotTimeoutMs = 5000, timeoutMs = 10000, graceMs = 5000,
                pollIntervalMs = 100, maxClickHoldMs = 5000, inputGap = new { show = "off", activate = gap, useSystemInput = gap },
                recentActivityWindowMs = "off",
            },
        };
    }

    internal static void CheckPolicy(OpenCodeCuaCommand command, bool allowSystemInput)
    {
        if (!Methods.Contains(command.Method, StringComparer.Ordinal) || command.Parameters.ValueKind != JsonValueKind.Object)
            throw new OpenCodeCuaRefusal("不支持此 Windows CUA 操作。");
        if (command.Parameters.TryGetProperty("useSystemInput", out var flag)
            && flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new OpenCodeCuaRefusal("useSystemInput 必须为布尔值。");
        if (!allowSystemInput && (flag.ValueKind == JsonValueKind.True || command.Method is
            "activate" or "show" or "launchApp" or "pressKey" or "sendKeyEvent" or "typeText" or "paste" or "scroll"))
            throw new OpenCodeCuaRefusal("设置中的「允许前景系统键鼠输入」已关闭，不能执行可能激活窗口或抢占焦点的操作；请改用后台 UI Automation。");
        if (!allowSystemInput && command.Method == "performAction" && OpenCodeCuaJson.String(command.Parameters, "action") is { } action
            && (action.StartsWith("Window.", StringComparison.OrdinalIgnoreCase)
                || action.StartsWith("Transform.", StringComparison.OrdinalIgnoreCase)
                || action.StartsWith("Dock.", StringComparison.OrdinalIgnoreCase)))
            throw new OpenCodeCuaRefusal("设置中的「允许前景系统键鼠输入」已关闭，不能执行可能改变窗口状态或抢占焦点的动作；请改用后台元素操作。");
    }

    internal static JsonObject NativeParameters(OpenCodeCuaCommand command)
    {
        var parameters = JsonNode.Parse(command.Parameters.GetRawText())!.AsObject();
        // These fields belong to the host, not to model arguments.
        switch (command.Method)
        {
            case "findApps":
                parameters["maxAppMatches"] = 20;
                break;
            case "paste":
                parameters["maxClipboardBytes"] = 32 * 1024 * 1024;
                parameters["pasteReadTimeoutMs"] = 1000;
                parameters["maxElements"] = 2000;
                parameters["maxDepth"] = 30;
                break;
            case "getState":
                parameters["maxElements"] = TraversalLimit(command.Parameters, "maxElements", 2000);
                parameters["maxDepth"] = TraversalLimit(command.Parameters, "maxDepth", 30);
                break;
            case "drag":
                parameters["durationMs"] = 400;
                parameters["steps"] = 20;
                break;
        }
        return parameters;
    }

    private static int TraversalLimit(JsonElement value, string key, int maximum)
        => value.TryGetProperty(key, out var limit) && limit.ValueKind == JsonValueKind.Number && limit.TryGetInt32(out var number)
            ? Math.Clamp(number, 1, maximum) : maximum;

    internal static JsonNode Normalize(string method, JsonElement raw, bool allowSystemInput, IReadOnlyList<string> acceptedMethods)
    {
        JsonNode result = method switch
        {
            "getCapabilities" => new JsonObject
            {
                ["platform"] = "windows", ["permissions"] = Object(raw.GetProperty("permissions"), ["accessibility", "screenRecording"]),
                ["appLevelAccessibility"] = false, ["systemInput"] = allowSystemInput, ["keyboard"] = new JsonArray("window"),
                ["sessionLocked"] = Copy(raw.GetProperty("sessionLocked")),
                ["methods"] = new JsonArray(acceptedMethods.Select(method => (JsonNode?)JsonValue.Create(method)).ToArray()),
                ["coordinateSpace"] = "screenshot-pixels", ["browser"] = false,
            },
            "listApps" or "findApps" => new JsonArray(raw.EnumerateArray().Select(AppListing).ToArray()),
            "getApp" => Object(raw, ["appHandle", "name", "running"], ["bundleId"]),
            "listWindows" => Windows(raw),
            "getState" => State(raw),
            "listActions" => Copy(raw)!,
            "getActionSchema" => Object(raw, ["type", "properties", "required", "additionalProperties"]),
            "show" => Object(raw, ["windowId", "dispatched", "foregroundChanged"]),
            "mouseMove" => Object(raw, ["dispatched", "hoverRoute", "systemPointerMoved"], ["foregroundChanged"]),
            "screenshot" => Screenshot(raw),
            _ => Object(raw, ["dispatched"], ["foregroundChanged"]),
        };
        var nodes = 0;
        if (!Bounded(result, 0, ref nodes)
            || JsonSerializer.SerializeToUtf8Bytes(result, JsonOptions).Length > (method == "screenshot" ? MaxEncodedPng + 4096 : JsonLimit))
            throw new OpenCodeCuaRefusal("CUA 结果超过大小限制。");
        return result;
    }

    private static bool Bounded(JsonNode? value, int depth, ref int nodes)
    {
        if (++nodes > 50000 || depth > 32) return false;
        if (value is JsonArray array)
        {
            foreach (var item in array) if (!Bounded(item, depth + 1, ref nodes)) return false;
        }
        else if (value is JsonObject obj)
        {
            foreach (var item in obj)
                if (++nodes > 50000 || depth + 1 > 32 || !Bounded(item.Value, depth + 1, ref nodes)) return false;
        }
        return true;
    }

    private static JsonNode AppListing(JsonElement raw)
    {
        var result = Object(raw, ["id", "identity", "isRunning"]);
        result["displayName"] = OpenCodeCuaJson.String(raw, "displayName") ?? raw.GetProperty("name").GetString();
        if (raw.GetProperty("isRunning").ValueKind == JsonValueKind.True && raw.TryGetProperty("pid", out var pid))
            result["pid"] = Copy(pid);
        return result;
    }

    private static JsonArray Windows(JsonElement raw)
        => new(raw.EnumerateArray().Select(window => (JsonNode?)Object(window,
            ["windowId", "appName", "title", "bounds", "isOnScreen", "onCurrentSpace"])).ToArray());

    private static JsonObject State(JsonElement raw)
    {
        var result = Object(raw, ["appHandle", "windowId", "snapshotId", "tree", "truncated"], ["focusedWindowId", "hasUnreadableElements"]);
        result["windows"] = Windows(raw.GetProperty("windows"));
        return result;
    }

    private static JsonObject Screenshot(JsonElement raw)
    {
        var data = OpenCodeCuaJson.String(raw, "data");
        if (data?.Length > MaxEncodedPng) throw new OpenCodeCuaRefusal("CUA 截图超过 5 MiB Base64 限制。");
        if (OpenCodeCuaJson.String(raw, "mimeType") != "image/png" || OpenCodeCuaJson.String(raw, "coordinateSpace") != "window-pixels"
            || data is null || !IsCanonicalPng(data)
            || !Dimension(raw, "pixelWidth") || !Dimension(raw, "pixelHeight"))
            throw new OpenCodeCuaRefusal("CUA 截图不是有效的 PNG 像素响应。");
        var result = Object(raw, ["mimeType", "data", "pixelWidth", "pixelHeight", "windowId", "bounds"]);
        result["coordinateSpace"] = "screenshot-pixels";
        return result;
    }

    private static bool Dimension(JsonElement raw, string field)
        => raw.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetUInt32(out var number) && number > 0;

    private static bool IsCanonicalPng(string value)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
        if (value.Length < 12 || value.Length % 4 != 0 || !value.StartsWith("iVBORw0KGgo", StringComparison.Ordinal)) return false;
        var padding = value.EndsWith("==", StringComparison.Ordinal) ? 2 : value.EndsWith('=') ? 1 : 0;
        var last = value.Length - padding;
        for (var i = 11; i < last; i++)
            if (!alphabet.Contains(value[i])) return false;
        return padding == 0 || alphabet.IndexOf(value[last - 1]) % (padding == 1 ? 4 : 16) == 0;
    }

    private static JsonObject Object(JsonElement raw, string[] required, string[]? optional = null)
    {
        var result = new JsonObject();
        foreach (var key in required) result[key] = Copy(raw.GetProperty(key));
        if (optional is not null)
            foreach (var key in optional)
                if (raw.TryGetProperty(key, out var value)) result[key] = Copy(value);
        return result;
    }

    private static JsonNode? Copy(JsonElement value) => JsonNode.Parse(value.GetRawText());

    internal static async Task WriteFrameAsync(Stream stream, object frame, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(frame, JsonOptions);
        if (bytes.Length >= MaxRequestBytes) throw new InvalidDataException("CUA 原生请求超过大小限制。");
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await stream.WriteAsync("\n"u8.ToArray(), ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    internal sealed class FrameReader(Stream stream, bool allowCrLf = false)
    {
        private readonly byte[] _chunk = new byte[32 * 1024];
        private int _start, _end;

        internal async Task<JsonElement> ReadAsync(int maximum, CancellationToken ct)
        {
            var frame = new ArrayBufferWriter<byte>();
            while (true)
            {
                if (_start == _end)
                {
                    _start = 0;
                    _end = await stream.ReadAsync(_chunk, ct).ConfigureAwait(false);
                    if (_end == 0) throw new EndOfStreamException("CUA 原生连接提前关闭。");
                }
                var newline = Array.IndexOf(_chunk, (byte)'\n', _start, _end - _start);
                var count = (newline < 0 ? _end : newline) - _start;
                if (count >= maximum - frame.WrittenCount) throw new InvalidDataException("CUA 原生响应超过大小限制。");
                frame.Write(_chunk.AsSpan(_start, count));
                _start += count;
                if (newline < 0) continue;
                _start++;
                var bytes = frame.WrittenMemory;
                if (allowCrLf && bytes.Length > 0 && bytes.Span[^1] == '\r') bytes = bytes[..^1];
                if (bytes.Span.Contains((byte)'\r')) throw new InvalidDataException("CUA 原生 JSONL 包含无效换行。");
                _ = StrictUtf8.GetCharCount(bytes.Span); // Validate even UTF-8 inside otherwise uninspected JSON strings.
                using var document = JsonDocument.Parse(bytes);
                RejectDuplicateFields(document.RootElement);
                return document.RootElement.Clone();
            }
        }
    }

    private static void RejectDuplicateFields(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray()) RejectDuplicateFields(item);
        }
        else if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var member in value.EnumerateObject())
            {
                if (!names.Add(member.Name)) throw new InvalidDataException("CUA 原生 JSONL 字段重复。");
                RejectDuplicateFields(member.Value);
            }
        }
    }
}
