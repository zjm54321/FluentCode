using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace FluentCode.Services.OpenCode;

public sealed partial class OpenCodeClient
{
    private const string AutomationEndpoint = "api/experimental/automation";

    public async Task<IReadOnlyList<OpenCodeAutomationInfo>> ListAutomationsAsync(string? sessionId = null,
        string? directory = null, CancellationToken ct = default)
    {
        var query = new List<KeyValuePair<string, string>>();
        if (sessionId is not null) query.Add(new("sessionID", sessionId));
        if (directory is not null) query.Add(new("directory", directory));
        using var document = await SendForJsonAsync(HttpMethod.Get, AutomationEndpoint, query, null, ct).ConfigureAwait(false);
        var items = RequireData<List<OpenCodeAutomationInfo>>(document, "GET " + AutomationEndpoint);
        foreach (var item in items) ValidateAutomationInfo(item);
        return items.AsReadOnly();
    }

    public Task<OpenCodeAutomationInfo> GetAutomationAsync(string automationId, CancellationToken ct = default)
        => SendAutomationAsync(HttpMethod.Get, AutomationPath(automationId), null, ct);

    public Task<OpenCodeAutomationInfo> CreateAutomationAsync(OpenCodeAutomationCreateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendAutomationAsync(HttpMethod.Post, AutomationEndpoint, request, ct);
    }

    public Task<OpenCodeAutomationInfo> UpdateAutomationAsync(string automationId, OpenCodeAutomationUpdateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendAutomationAsync(HttpMethod.Patch, AutomationPath(automationId), request, ct);
    }

    public Task<OpenCodeAutomationInfo> PauseAutomationAsync(string automationId, CancellationToken ct = default)
        => SendAutomationAsync(HttpMethod.Post, AutomationPath(automationId) + "/pause", null, ct);
    public Task<OpenCodeAutomationInfo> ResumeAutomationAsync(string automationId, CancellationToken ct = default)
        => SendAutomationAsync(HttpMethod.Post, AutomationPath(automationId) + "/resume", null, ct);
    public Task<OpenCodeAutomationInfo> RunAutomationNowAsync(string automationId, CancellationToken ct = default)
        => SendAutomationAsync(HttpMethod.Post, AutomationPath(automationId) + "/run", null, ct);
    public Task DeleteAutomationAsync(string automationId, CancellationToken ct = default)
        => SendForNoContentAsync(HttpMethod.Delete, AutomationPath(automationId), null, null, ct);

    private static string AutomationPath(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (!id.StartsWith("aut_", StringComparison.Ordinal)) throw new ArgumentException("Automation ID must start with aut_.", nameof(id));
        return AutomationEndpoint + "/" + Uri.EscapeDataString(id);
    }

    private async Task<OpenCodeAutomationInfo> SendAutomationAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var content = body is null ? null : CreateJsonContent(body);
        using var document = await SendForJsonAsync(method, path, null, content, ct).ConfigureAwait(false);
        var item = RequireData<OpenCodeAutomationInfo>(document, method.Method + " " + GetEndpointTemplate(path));
        ValidateAutomationInfo(item);
        return item;
    }

    private static void ValidateAutomationInfo(OpenCodeAutomationInfo item)
    {
        if (item is null || item.Id is null || !item.Id.StartsWith("aut_", StringComparison.Ordinal)
            || item.Name is null || item.ProjectId is null || item.Directory is null || item.Tz is null
            || item.RunCount < 0 || item.Status is not ("active" or "paused" or "done")
            || item.LastOutcome is not (null or "fired" or "late" or "skipped" or "disabled" or "failed" or "expired")
            || item.Trigger is null || item.Action is null
            || !(item.Trigger.Type switch
            {
                "at" => item.Trigger.At is not null, "every" => item.Trigger.Every is not null,
                "cron" => item.Trigger.Cron is not null, "event" => item.Trigger.Server is not null && item.Trigger.Event is not null,
                _ => false,
            })
            || !(item.Action.Type switch
            {
                "prompt" => item.Action.Prompt is not null && item.Action.To is { } target
                    && ((target.Session is not null && target.Subagent is null && target.Model is null)
                        || (target.Session is null && target.Subagent is not null)),
                "code" => item.Action.Code is not null, "shell" => item.Action.Command is not null,
                _ => false,
            }))
            throw new OpenCodeProtocolException("响应不符合 Automation.Info 契约（api/experimental/automation）。");
    }
}
