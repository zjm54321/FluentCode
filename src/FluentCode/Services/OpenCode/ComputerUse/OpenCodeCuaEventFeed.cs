using System;
using System.Threading;

namespace FluentCode.Services.OpenCode.ComputerUse;

internal enum OpenCodeCuaControlKind { Command, Cancel, Detached }

internal sealed record OpenCodeCuaControl(OpenCodeCuaControlKind Kind, OpenCodeCuaBinding Binding, string? CommandId);

/// <summary>Fan-out only; connection numbers identify uninterrupted intervals of the page's existing SSE stream.</summary>
internal sealed class OpenCodeCuaEventFeed
{
    private long _generation;
    internal long Generation => Volatile.Read(ref _generation);
    internal static bool IsConnected(long generation) => (generation & 1) != 0;
    internal event Action<long>? ConnectionChanged;
    internal event Action<long, OpenCodeCuaControl>? Control;

    internal void SetConnected(bool connected)
    {
        if (IsConnected(Generation) == connected) return;
        var generation = Interlocked.Increment(ref _generation);
        ConnectionChanged?.Invoke(generation);
    }

    internal void Publish(OpenCodeEvent item)
    {
        var generation = Generation;
        if (!IsConnected(generation) || item.Type != "rpc.opencode.qol.cua.control"
            || !OpenCodeCuaJson.TryUuid(item.Data, "connectionID", out var connectionId)
            || OpenCodeCuaJson.String(item.Data, "sessionID") is not { Length: >= 3 and <= 256 } sessionId
            || !sessionId.StartsWith("ses", StringComparison.Ordinal)) return;
        var binding = new OpenCodeCuaBinding(connectionId, sessionId);
        switch (OpenCodeCuaJson.String(item.Data, "type"))
        {
            case "detached" when OpenCodeCuaJson.HasFields(item.Data, "type", "connectionID", "sessionID"):
                Control?.Invoke(generation, new(OpenCodeCuaControlKind.Detached, binding, null));
                break;
            case "command" or "cancel" when OpenCodeCuaJson.HasFields(item.Data, "type", "connectionID", "sessionID", "commandID")
                && OpenCodeCuaJson.TryUuid(item.Data, "commandID", out var commandId):
                var kind = OpenCodeCuaJson.String(item.Data, "type") == "command" ? OpenCodeCuaControlKind.Command : OpenCodeCuaControlKind.Cancel;
                Control?.Invoke(generation, new(kind, binding, commandId));
                break;
        }
    }
}
