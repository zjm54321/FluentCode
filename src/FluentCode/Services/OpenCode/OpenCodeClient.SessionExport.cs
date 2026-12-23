using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace FluentCode.Services.OpenCode;

public sealed partial class OpenCodeClient
{
    /// <summary>Complete server-projected transfer, including the { data: { info, messages } } envelope.
    /// This is a read only operation; it never replays a prompt or changes session state.</summary>
    public async Task<string> ExportSessionAsync(string sessionId, bool sanitize = false, CancellationToken ct = default)
    {
        ValidateInteractionId(sessionId, "ses", nameof(sessionId));
        var path = "api/experimental/session/" + Uri.EscapeDataString(sessionId) + "/export";
        var query = new[] { new KeyValuePair<string, string>("sanitize", sanitize ? "true" : "false") };
        using var document = await SendForJsonAsync(HttpMethod.Get, path, query, null, ct).ConfigureAwait(false);
        OpenCodeSessionExportFormatter.Validate(document.RootElement, sessionId);
        return document.RootElement.GetRawText();
    }
}
