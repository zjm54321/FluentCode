using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FluentCode.Services.OpenCode;

public sealed partial class OpenCodeClient
{
    /// <summary>Global QoL tool PTYs, without directory or session filters. Null means HTTP 404.</summary>
    internal async Task<bool?> HasRunningToolPtysAsync(CancellationToken cancellationToken)
    {
        const string endpoint = "api/experimental/persistent-pty";
        try
        {
            using var document = await SendForJsonAsync(HttpMethod.Get, endpoint, null, null, cancellationToken).ConfigureAwait(false);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("data", out var ptys) || ptys.ValueKind != JsonValueKind.Array)
                throw InvalidPtysResponse();

            // Inspect only work markers; never retain commands, paths, env or session IDs.
            bool running = false;
            foreach (var pty in ptys.EnumerateArray())
            {
                if (pty.ValueKind != JsonValueKind.Object || !pty.TryGetProperty("status", out var status)
                    || status.ValueKind != JsonValueKind.String || status.GetString() is not ("running" or "exited"))
                    throw InvalidPtysResponse();
                if (pty.TryGetProperty("killed", out var killed)
                    && killed.ValueKind is not (JsonValueKind.Null or JsonValueKind.True or JsonValueKind.False))
                    throw InvalidPtysResponse();
                if (pty.TryGetProperty("tool", out var tool)
                    && tool.ValueKind is not (JsonValueKind.Null or JsonValueKind.Object))
                    throw InvalidPtysResponse();

                if (status.GetString() == "running" && killed.ValueKind != JsonValueKind.True
                    && tool.ValueKind == JsonValueKind.Object && tool.TryGetProperty("retainOnExit", out var retain)
                    && retain.ValueKind == JsonValueKind.True)
                    running = true;
            }
            return running;
        }
        catch (OpenCodeApiException error) when (error.StatusCode == 404) { return null; }

        static OpenCodeProtocolException InvalidPtysResponse() =>
            new("后台终端响应缺少 data/status 或类型/状态无效（GET api/experimental/persistent-pty）。");
    }

    /// <summary>Global experimental jobs, without a directory, session or job kind filter. Null means HTTP 404.</summary>
    internal async Task<bool?> HasRunningJobsAsync(CancellationToken cancellationToken)
    {
        const string endpoint = "api/experimental/job";
        var query = new[] { new KeyValuePair<string, string>("status", "running") };
        try
        {
            using var document = await SendForJsonAsync(HttpMethod.Get, endpoint, query, null, cancellationToken).ConfigureAwait(false);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("data", out var jobs) || jobs.ValueKind != JsonValueKind.Array)
                throw InvalidJobsResponse();

            // Only the status projection is used; never retain commands, paths, or other job payloads.
            bool running = false;
            foreach (var job in jobs.EnumerateArray())
            {
                if (job.ValueKind != JsonValueKind.Object || !job.TryGetProperty("status", out var status)
                    || status.ValueKind != JsonValueKind.String)
                    throw InvalidJobsResponse();
                switch (status.GetString())
                {
                    case "running": running = true; break;
                    case "completed" or "error" or "cancelled": break;
                    default: throw InvalidJobsResponse();
                }
            }
            return running;
        }
        catch (OpenCodeApiException error) when (error.StatusCode == 404) { return null; }

        static OpenCodeProtocolException InvalidJobsResponse() =>
            new("后台任务响应缺少 data/status 或状态无效（GET api/experimental/job）。");
    }
}
