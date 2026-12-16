using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.OpenCode.ComputerUse;

namespace FluentCode.Services.OpenCode
{
    // No second SSE connection: the real feed consumes detached events from the page stream.
    public sealed record OpenCodeEvent(string Type, JsonElement Data, DateTimeOffset ReceivedAt);
}

internal sealed class CuaHandler(OpenCodeCuaEventFeed feed) : HttpMessageHandler
{
    internal readonly ConcurrentDictionary<string, OpenCodeCuaBinding> Bindings = new();
    internal readonly ConcurrentDictionary<string, int> Attaches = new();
    internal readonly ConcurrentDictionary<string, OpenCodeCuaCommand> Commands = new();
    internal readonly ConcurrentDictionary<string, JsonElement> Responses = new();
    internal readonly ConcurrentQueue<(Uri Uri, string? Auth, JsonElement Input)> Requests = new();
    internal readonly ConcurrentQueue<HttpStatusCode> AttachFailures = new();
    internal readonly ConcurrentQueue<HttpStatusCode> HeartbeatFailures = new();
    internal readonly ConcurrentQueue<OpenCodeCuaBinding> Heartbeats = new();
    internal bool LegacyAttach;
    internal int Unsupported;
    internal string? EarlyCommand;
    internal int UnexpectedEventConnections;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.RequestUri!.AbsolutePath.EndsWith("/api/event", StringComparison.Ordinal))
        {
            Interlocked.Increment(ref UnexpectedEventConnections);
            throw new InvalidOperationException("CUA must reuse page SSE.");
        }
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        var root = body.RootElement;
        if (!OpenCodeCuaJson.HasFields(root, "input")) throw new InvalidOperationException("Expected exact input envelope.");
        var input = root.GetProperty("input").Clone();
        Requests.Enqueue((request.RequestUri, request.Headers.Authorization?.ToString(), input));
        var method = request.RequestUri.Segments[^1];
        var session = input.GetProperty("sessionID").GetString()!;
        object output;
        switch (method)
        {
            case "attach":
                Attaches.AddOrUpdate(session, 1, (_, count) => count + 1);
                if (AttachFailures.TryDequeue(out var status)) return new(status);
                if (Volatile.Read(ref Unsupported) != 0) return new(HttpStatusCode.NotFound);
                if (LegacyAttach && (input.TryGetProperty("clientInstanceID", out _) || input.TryGetProperty("replaceConnectionID", out _)))
                    return new(HttpStatusCode.BadRequest) { Content = new StringContent(
                        """{"type":"rpc.invalid_input"}""", Encoding.UTF8, "application/json") };
                var binding = new OpenCodeCuaBinding(Guid.NewGuid().ToString(), session);
                Bindings[session] = binding;
                if (EarlyCommand is { } early) Signal(binding, "command", early);
                output = new { protocolVersion = 1, connectionID = binding.ConnectionId, sessionID = session,
                    acceptedMethods = OpenCodeCuaNativeProtocol.Methods };
                break;
            case "heartbeat":
                RequireBinding(input, session);
                if (HeartbeatFailures.TryDequeue(out var failure)) return new(failure);
                Heartbeats.Enqueue(Bindings[session]);
                output = new { ok = true };
                break;
            case "detach":
                RequireBinding(input, session);
                Bindings.TryRemove(session, out _);
                output = new { ok = true };
                break;
            case "pull":
                RequireBinding(input, session);
                var command = Commands[input.GetProperty("commandID").GetString()!];
                output = new { method = command.Method, @params = command.Parameters };
                break;
            case "respond":
                RequireBinding(input, session);
                Responses[input.GetProperty("commandID").GetString()!] = input;
                output = new { ok = true };
                break;
            default: throw new InvalidOperationException("Unexpected CUA RPC method.");
        }
        return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { output }), Encoding.UTF8, "application/json") };
    }

    private void RequireBinding(JsonElement input, string session)
    {
        if (!Bindings.TryGetValue(session, out var binding) || input.GetProperty("connectionID").GetString() != binding.ConnectionId)
            throw new InvalidOperationException("Wrong CUA binding.");
    }

    internal string Submit(string session, string method, object parameters)
    {
        var id = Guid.NewGuid().ToString();
        Commands[id] = new(method, JsonSerializer.SerializeToElement(parameters));
        Signal(Bindings[session], "command", id);
        return id;
    }

    internal void Signal(OpenCodeCuaBinding binding, string type, string? command = null)
    {
        var data = new JsonObject { ["type"] = type, ["connectionID"] = binding.ConnectionId, ["sessionID"] = binding.SessionId };
        if (command is not null) data["commandID"] = command;
        feed.Publish(new("rpc.opencode.qol.cua.control", JsonSerializer.SerializeToElement(data), DateTimeOffset.UtcNow));
    }
}

internal sealed class FakeCuaRuntime : IOpenCodeCuaNativeRuntime
{
    internal readonly ConcurrentDictionary<string, int> Calls = new();
    internal readonly ConcurrentDictionary<string, JsonObject> Parameters = new();
    internal int Released, Disposed, Cancelled;
    internal string? BlockMethod;
    internal string? FailMethod { get; set; }
    internal static readonly JsonElement Selected = JsonSerializer.SerializeToElement(new
    {
        appHandle = "handle", name = "Test App", running = true,
        authorization = new { id = "opaque", name = "Test App", iconPath = "unused",
            attributes = new System.Collections.Generic.Dictionary<string, string[]> {
                ["windows.aumid"] = ["Vendor.TestApp"], ["windows.executablePath"] = [@"C:\Apps\Test.exe"] } },
        applicationIcon = "private-icon",
    });

    public async Task<JsonElement> ExecuteAsync(string method, JsonObject parameters, CancellationToken ct)
    {
        Calls.AddOrUpdate(method, 1, (_, count) => count + 1);
        Parameters[method] = parameters.DeepClone().AsObject();
        if (method == FailMethod) throw new System.IO.IOException("inert unknown transport outcome");
        if (method == BlockMethod)
        {
            try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
            catch (OperationCanceledException) { Interlocked.Increment(ref Cancelled); throw; }
        }
        return method switch
        {
            "getApp" => Selected,
            "getCapabilities" => JsonSerializer.SerializeToElement(new { permissions = new { accessibility = true, screenRecording = true }, sessionLocked = false }),
            _ => JsonSerializer.SerializeToElement(new { dispatched = true }),
        };
    }

    public Task ReleaseHeldInputsAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref Released);
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        Interlocked.Increment(ref Disposed);
        return ValueTask.CompletedTask;
    }
}
