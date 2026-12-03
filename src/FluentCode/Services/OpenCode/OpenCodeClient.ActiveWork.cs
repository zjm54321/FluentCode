using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FluentCode.Services.OpenCode;

public sealed partial class OpenCodeClient
{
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
