using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace FluentCode.Services.OpenCode.ComputerUse;

internal interface IOpenCodeCuaNativeRuntime : IAsyncDisposable
{
    Task<JsonElement> ExecuteAsync(string method, JsonObject parameters, CancellationToken ct);
    Task ReleaseHeldInputsAsync(CancellationToken ct);
}

internal sealed class OpenCodeCuaNativeRuntime : IOpenCodeCuaNativeRuntime
{
    private const string PipePrefix = @"\\.\pipe\";
    private const int ControlBytes = 8192;
    private readonly Process _connector;
    private readonly Task _stderr;
    private NamedPipeClientStream? _pipe;
    private OpenCodeCuaNativeProtocol.FrameReader? _reader;
    private bool _ready, _disposed;

    private OpenCodeCuaNativeRuntime(Process connector)
    {
        _connector = connector;
        _stderr = connector.StandardError.BaseStream.CopyToAsync(Stream.Null);
    }

    internal static async Task<IOpenCodeCuaNativeRuntime> StartAsync(OpenCodeCuaRuntimeStaging staging, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var runtime = await staging.StageAsync(ct).ConfigureAwait(false);
        var launcherId = Guid.NewGuid().ToString("N");
        var start = new ProcessStartInfo(runtime.Executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = runtime.Directory,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var arg in new[] { "--serve", "--instance-id", launcherId, "--runtime-key", runtime.RuntimeKey,
                     "--connect-timeout-ms", "30000", "--grace-ms", "5000" })
            start.ArgumentList.Add(arg);

        using var identity = WindowsIdentity.GetCurrent();
        using var host = Process.GetCurrentProcess();
        var sid = identity.User?.Value ?? throw new InvalidOperationException("无法确定当前 Windows 用户。");
        var scope = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{sid}:{host.SessionId}")));
        var pipeName = $"dsh-cua-{scope}-{runtime.RuntimeKey}";
        ct.ThrowIfCancellationRequested();
        var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 Windows CUA 助手。");
        var connection = new OpenCodeCuaNativeRuntime(process);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(32));
        try
        {
            // The connector uses Console.WriteLine (CRLF); the pipe below uses strict LF.
            var stdout = new OpenCodeCuaNativeProtocol.FrameReader(process.StandardOutput.BaseStream, allowCrLf: true);
            var connector = await stdout.ReadAsync(ControlBytes, deadline.Token).ConfigureAwait(false);
            var server = Ready(connector, runtime.RuntimeKey);
            if (OpenCodeCuaJson.String(connector, "launcherId") != launcherId
                || OpenCodeCuaJson.String(connector, "endpoint") != PipePrefix + pipeName)
                throw InvalidFrame();
            var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
            connection._pipe = pipe;
            await pipe.ConnectAsync(deadline.Token).ConfigureAwait(false);
            connection._reader = new(pipe);
            await OpenCodeCuaNativeProtocol.WriteFrameAsync(pipe, OpenCodeCuaNativeProtocol.Hello(runtime.RuntimeKey), deadline.Token).ConfigureAwait(false);
            var ready = await connection._reader.ReadAsync(ControlBytes, deadline.Token).ConfigureAwait(false);
            if (Ready(ready, runtime.RuntimeKey) != server) throw InvalidFrame();
            connection._ready = true;
            return connection;
        }
        catch
        {
            try { await connection.DisposeAsync().ConfigureAwait(false); }
            catch (Exception) { /* Preserve the startup failure after attempting cleanup. */ }
            throw;
        }
    }

    private static (int Pid, string InstanceId) Ready(JsonElement frame, string key)
    {
        if (OpenCodeCuaJson.String(frame, "type") != "ready" || OpenCodeCuaJson.String(frame, "runtimeKey") != key
            || !frame.TryGetProperty("protocol", out var protocol) || !protocol.ValueEquals(1)
            || !frame.TryGetProperty("pid", out var pid) || pid.ValueKind != JsonValueKind.Number
            || !pid.TryGetInt32(out var process) || process <= 0
            || OpenCodeCuaJson.String(frame, "instanceId") is not { } instance || !Guid.TryParseExact(instance, "N", out _))
            throw InvalidFrame();
        return (process, instance);
    }

    public async Task<JsonElement> ExecuteAsync(string method, JsonObject parameters, CancellationToken ct)
    {
        if (!_ready || _pipe is null || _reader is null) throw InvalidFrame();
        ct.ThrowIfCancellationRequested();
        using var wire = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        var id = Guid.NewGuid().ToString("N");
        try
        {
            // Do not cancel halfway through a frame. Once queued, cancel with the native control message
            // and drain exactly that request's response before releaseHeldInputs or another operation.
            await OpenCodeCuaNativeProtocol.WriteFrameAsync(_pipe, new { id, method, @params = parameters }, wire.Token).ConfigureAwait(false);
            var read = _reader.ReadAsync(OpenCodeCuaNativeProtocol.MaxResponseBytes, wire.Token);
            JsonElement response;
            try { response = await read.WaitAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                try
                {
                    using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                    await OpenCodeCuaNativeProtocol.WriteFrameAsync(_pipe, new { type = "cancel", id }, grace.Token).ConfigureAwait(false);
                    response = await read.WaitAsync(grace.Token).ConfigureAwait(false);
                    if (OpenCodeCuaJson.String(response, "id") != id) throw InvalidFrame();
                }
                catch
                {
                    await wire.CancelAsync().ConfigureAwait(false);
                    try { await read.ConfigureAwait(false); }
                    catch (Exception) { /* The failed pipe is retired below. */ }
                    throw;
                }
            }
            if (OpenCodeCuaJson.String(response, "id") != id) throw InvalidFrame();
            ct.ThrowIfCancellationRequested();
            if (OpenCodeCuaJson.HasFields(response, "id", "result")) return response.GetProperty("result");
            if (OpenCodeCuaJson.HasFields(response, "id", "error") && response.GetProperty("error") is var error
                && OpenCodeCuaJson.HasFields(error, "code", "message")
                && OpenCodeCuaJson.String(error, "code") is { Length: > 0 and <= 48 } code)
            {
                // Raw helper error messages can contain target app data. Only report a safe symbolic code.
                foreach (var ch in code)
                    if (!char.IsAsciiLetterUpper(ch) && ch != '_') throw InvalidFrame();
                if (code is "NATIVE_CLEANUP" or "INPUT_CLEANUP_FAILED")
                    throw new IOException("Windows CUA 助手未确认操作已停止或输入已释放。");
                throw new OpenCodeCuaRefusal($"Windows CUA 助手报告 {code}；请检查窗口状态，不要盲目重试。");
            }
            throw InvalidFrame();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested && !wire.IsCancellationRequested) { throw; }
        catch (OpenCodeCuaRefusal) { throw; }
        catch
        {
            _ready = false;
            // A framing/transport failure is not replayable. EOF triggers connection-scoped input release.
            _pipe.Dispose();
            throw;
        }
    }

    public async Task ReleaseHeldInputsAsync(CancellationToken ct)
    {
        if (!_ready)
            throw new IOException("CUA 连接已断开；无法确认原生输入已释放。"); // Native EOF still attempts cleanup.
        var released = await ExecuteAsync("releaseHeldInputs", new(), ct).ConfigureAwait(false);
        if (released.ValueKind != JsonValueKind.Array) throw InvalidFrame();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_ready && _pipe is { } pipe && _reader is { } reader)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                await OpenCodeCuaNativeProtocol.WriteFrameAsync(pipe, new { type = "close" }, deadline.Token).ConfigureAwait(false);
                var closed = await reader.ReadAsync(ControlBytes, deadline.Token).ConfigureAwait(false);
                if (!OpenCodeCuaJson.HasFields(closed, "type") || OpenCodeCuaJson.String(closed, "type") != "closed")
                    throw InvalidFrame();
            }
        }
        finally
        {
            try { _pipe?.Dispose(); }
            finally
            {
                try
                {
                    try { _connector.StandardInput.Close(); } // EOF releases this connector's shared-server Job lease.
                    catch (IOException) when (_connector.HasExited) { }
                    using var exit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    try { await _connector.WaitForExitAsync(exit.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException)
                    {
                        if (!_connector.HasExited) _connector.Kill();
                        using var killed = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        await _connector.WaitForExitAsync(killed.Token).ConfigureAwait(false);
                        throw new IOException("Windows CUA 连接器未按期退出，已终止连接器。");
                    }
                    if (_connector.ExitCode != 0) throw new IOException("Windows CUA 连接器异常退出。");
                }
                finally
                {
                    _connector.Dispose();
                    try { await _stderr.ConfigureAwait(false); }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
                }
            }
        }
    }

    private static InvalidDataException InvalidFrame() => new("Windows CUA 助手响应不符合原生协议。");
}
