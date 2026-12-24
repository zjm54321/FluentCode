using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace FluentCode.Services.OpenCode.ComputerUse;

internal sealed record OpenCodeCuaPeerStatus(
    bool Running = false,
    string? AppName = null,
    bool HasGrant = false,
    IReadOnlyList<OpenCodeCuaAppIdentity>? SessionGrants = null,
    IReadOnlyList<OpenCodeCuaAppIdentity>? ActiveApps = null);

/// <summary>One live binding owns its grants, native connection, selected handles and coordinate observations.</summary>
internal sealed class OpenCodeCuaSession(
    string sessionId,
    IReadOnlyList<string> acceptedMethods,
    OpenCodeCuaAppGrantStore grants,
    Func<string, OpenCodeCuaAppIdentity, CancellationToken, Task<OpenCodeCuaGrantDecision>>? consent,
    bool allowSystemInput,
    Func<CancellationToken, Task<IOpenCodeCuaNativeRuntime>> startRuntime,
    Action<OpenCodeCuaPeerStatus> status,
    IOpenCodeCuaForegroundGuard? foregroundGuard = null)
{
    private readonly Dictionary<string, OpenCodeCuaAppIdentity> _apps = new(StringComparer.Ordinal);
    private readonly OpenCodeCuaSessionGrants _sessionGrants = new();
    private readonly IOpenCodeCuaForegroundGuard _foregroundGuard = foregroundGuard ?? OpenCodeCuaForegroundGuard.System;
    private OpenCodeCuaCoordinates _coordinates = new();
    private IOpenCodeCuaNativeRuntime? _runtime;
    private OpenCodeCuaAppIdentity? _lastApp;

    internal async Task<JsonNode> ExecuteAsync(OpenCodeCuaCommand command, CancellationToken ct)
    {
        var appHandle = OpenCodeCuaJson.String(command.Parameters, "appHandle");
        OpenCodeCuaAppIdentity? target = null;
        try
        {
            OpenCodeCuaNativeProtocol.CheckPolicy(command, allowSystemInput);
            if (!acceptedMethods.Contains(command.Method, StringComparer.Ordinal))
                throw new OpenCodeCuaRefusal("此连接未接受该 Windows CUA 操作。");
            if (command.Method is not ("getCapabilities" or "listApps" or "findApps" or "getApp" or "getActionSchema")
                && (appHandle is null || !_apps.TryGetValue(appHandle, out target) || !IsAllowed(target)))
                throw new OpenCodeCuaRefusal("此应用未获本机授权，请先重新选择应用。");

            ReportStatus(running: true, target?.DisplayName);
            var parameters = OpenCodeCuaNativeProtocol.NativeParameters(command);
            var window = OpenCodeCuaJson.String(command.Parameters, "windowId");
            _coordinates.Prepare(parameters);
            if (command.Method == "screenshot" && appHandle is not null && window is not null)
                _coordinates.InvalidateScreenshot(appHandle, window);
            _runtime ??= await startRuntime(ct).ConfigureAwait(false);
            JsonElement raw;
            using (var fg = !allowSystemInput && OpenCodeCuaForegroundGuard.IsMutatingMethod(command.Method)
                ? await _foregroundGuard.ProtectAsync(command.Method, ct).ConfigureAwait(false) : null)
            {
                ct.ThrowIfCancellationRequested();
                // Startup and the quiet-input wait can both outlive a remembered grant.
                if (target is not null && !IsAllowed(target)) throw new OpenCodeCuaRefusal("此应用的本机授权已撤销。");
                raw = await _runtime.ExecuteAsync(command.Method, parameters, ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            if (command.Method == "getApp")
            {
                target = OpenCodeCuaAppIdentity.ReadNative(raw);
                if (!target.IsValid) throw new OpenCodeCuaRefusal("此 Windows 应用没有可授权的标识。");
                ReportStatus(running: true, target.DisplayName);
                if (!IsAllowed(target)) await RequestGrantAsync(target, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                var handle = OpenCodeCuaJson.String(raw, "appHandle");
                if (string.IsNullOrEmpty(handle)) throw new OpenCodeCuaRefusal("CUA 助手没有返回应用句柄。");
                _apps[handle] = target; // Do not publish or accept the helper's handle before consent.
            }
            var result = OpenCodeCuaNativeProtocol.Normalize(command.Method, raw, allowSystemInput, acceptedMethods);
            if (appHandle is not null) _coordinates.Observe(command.Method, appHandle, window, result);
            if (target is not null) ct.ThrowIfCancellationRequested();
            if (target is not null) _lastApp = target;
            return result;
        }
        finally
        {
            ReportStatus(running: false, _lastApp?.DisplayName);
        }
    }

    private void ReportStatus(bool running, string? appName)
    {
        List<OpenCodeCuaAppIdentity> activeApps = [];
        foreach (var app in _apps.Values)
            if (!activeApps.Any(existing => existing.Matches(app))) activeApps.Add(app);
        status(new(running, appName, _lastApp is not null, _sessionGrants.Snapshot(), activeApps.ToArray()));
    }

    private bool IsAllowed(OpenCodeCuaAppIdentity app) => _sessionGrants.Allows(app) || grants.Allows(app);

    private async Task RequestGrantAsync(OpenCodeCuaAppIdentity app, CancellationToken ct)
    {
        if (consent is null) throw new OpenCodeCuaRefusal("无法请求本机应用授权。");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(18)); // Leave time for startup and the server's 60 s deadline.
        OpenCodeCuaGrantDecision decision;
        try
        {
            var prompt = consent(sessionId, app, deadline.Token);
            try { decision = await prompt.WaitAsync(deadline.Token).ConfigureAwait(false); }
            finally
            {
                _ = prompt.ContinueWith(task => _ = task.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new OpenCodeCuaRefusal("本机应用授权已超时。"); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { throw new OpenCodeCuaRefusal("无法请求本机应用授权。"); }
        deadline.Token.ThrowIfCancellationRequested();
        switch (decision)
        {
            case OpenCodeCuaGrantDecision.AllowSession: _sessionGrants.Allow(app); break;
            case OpenCodeCuaGrantDecision.AllowAlways: grants.Remember(app); break;
            default: throw new OpenCodeCuaRefusal("本机用户未允许访问此应用。");
        }
    }

    internal async Task ResetAsync(bool clearGrants)
    {
        _apps.Clear();
        _coordinates = new();
        _lastApp = null;
        if (clearGrants) _sessionGrants.Clear();
        ReportStatus(running: false, appName: null);
        var runtime = _runtime;
        _runtime = null;
        if (runtime is null) return;
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(7));
            await runtime.ReleaseHeldInputsAsync(deadline.Token).ConfigureAwait(false);
        }
        finally { await runtime.DisposeAsync().ConfigureAwait(false); }
    }
}
