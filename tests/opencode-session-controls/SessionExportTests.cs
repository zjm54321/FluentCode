using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.OpenCode;

internal static partial class Program
{
    private static async Task SessionExportTests()
    {
        const string transfer = """
            {"data":{"info":{"id":"ses_export","title":"A *title* <tag>","location":{"directory":"/work"},
            "time":{"created":0,"updated":1000}},"messages":[
            {"id":"msg_u","type":"user","text":"Hello **world**","files":[{"name":"a[1].png","mime":"image/png","url":"/work/a(1).png"}]},
            {"id":"msg_a","type":"assistant","content":[{"type":"reasoning","text":"literal ``` fence"},
            {"type":"text","text":"Answer"},
            {"type":"tool","name":"read","state":{"status":"completed","input":{"path":"a"},"content":[{"type":"text","text":"summary"}],"warnings":["optional"],"attachments":[{"url":"/a.png"}]}}]},
            {"id":"msg_empty","type":"assistant","content":[]}],"future":{"keep":true}}}
            """;
        using var handler = new ExportHandler { Body = transfer };
        using var http = new HttpClient(handler, false);
        using var client = new OpenCodeClient(http, new() { BaseUrl = "https://export.invalid", AuthenticationMode = OpenCodeAuthenticationMode.None }, true);
        Check(await client.ExportSessionAsync("ses_export") == transfer, "export preserves raw envelope");
        Check(handler.Uri!.AbsolutePath == "/api/experimental/session/ses_export/export"
            && handler.Uri.Query == "?sanitize=false" && handler.Method == HttpMethod.Get, "export exact GET wire");
        await client.ExportSessionAsync("ses_export", true);
        Check(handler.Uri!.Query == "?sanitize=true", "export explicit sanitization");
        var json = OpenCodeSessionExportFormatter.Json(transfer);
        using var pretty = JsonDocument.Parse(json);
        Check(pretty.RootElement.GetProperty("data").GetProperty("future").GetProperty("keep").GetBoolean()
            && json.Contains("\n  \"data\"", StringComparison.Ordinal), "JSON preserves unknown fields and envelope, pretty output");
        var markdown = OpenCodeSessionExportFormatter.Markdown(transfer);
        foreach (var text in new[] { "# A \\*title\\* &lt;tag&gt;", "Session ID", "/work", "1970-01-01T00:00:00",
            "Updated", "## User", "Hello **world**", "## Assistant", "### Reasoning", "````\nliteral ``` fence",
            "### Tool: read", "\"warnings\"", "summary", "/work/a(1).png", "_No message content._" })
            Check(markdown.Contains(text, StringComparison.Ordinal), "Markdown keeps " + text);
        Check(OpenCodeSessionExportFormatter.SuggestedFileName(" bad:/\\*?\"<>|\n", "ses_export", true)
            == "bad__________.md", "Windows filename characters sanitized");
        Check(OpenCodeSessionExportFormatter.SuggestedFileName(" . ", "ses_export", false) == "ses_export.json",
            "empty title falls back to session ID");
        Check(OpenCodeSessionExportFormatter.SuggestedFileName("CON.txt", "ses_export", true) == "_CON.txt.md", "device filename guarded");
        Check(OpenCodeSessionExportFormatter.SuggestedFileName(new string('a', 300), "ses_export", true).Length == 123,
            "filename bounded");
        handler.Body = "{\"data\":{\"info\":{\"id\":\"ses_export\"},\"messages\":[]}}";
        Check(OpenCodeSessionExportFormatter.Markdown(await client.ExportSessionAsync("ses_export")).StartsWith("# ses\\_export", StringComparison.Ordinal),
            "empty session exports cleanly");
        handler.Body = "{\"info\":{},\"messages\":[]}";
        await Throws<OpenCodeProtocolException>(() => client.ExportSessionAsync("ses_export"), "export requires wrapped transfer");
        handler.Body = transfer.Replace("ses_export", "ses_other", StringComparison.Ordinal);
        await Throws<OpenCodeProtocolException>(() => client.ExportSessionAsync("ses_export"), "export rejects wrong session");
        handler.Status = HttpStatusCode.InternalServerError; handler.Body = "SECRET raw body";
        var failure = await Throws<OpenCodeException>(() => client.ExportSessionAsync("ses_export"), "export typed redacted error");
        Check(!failure.ToString().Contains("SECRET", StringComparison.Ordinal), "export never echoes raw HTTP failure");
        using (var modelJson = JsonDocument.Parse(Server.ModelInfo[..^1] + ",\"experimental\":{\"defaultVariant\":\"fast\"}}"))
            Check(SessionControlJson.Model(modelJson.RootElement).DefaultVariant == "fast", "session-control catalog retains defaultVariant");
        var attachments = new List<object>();
        for (var i = 0; i < 16; i++) attachments.Add(new { type = "image", url = "/work/out-" + i + ".png", mime = "image/png" });
        var state = JsonSerializer.SerializeToElement(new { status = "completed", attachments, warnings = new[] { "optional provider warning" },
            content = new[] { new { type = "text", text = "{\"images\":[{\"path\":\"/work/extra.png\"}],\"warnings\":[\"tolerated\"]}" } } });
        var images = OpenCodeToolImageResolver.Sources(state, "generate_image", "image");
        Check(images.Count == 17 && images[15].Reference == "/work/out-15.png" && images[16].Reference == "/work/extra.png",
            "multi-attachment and structured generate_image outputs keep all images, optional warnings tolerated");

        handler.Status = HttpStatusCode.OK;
        handler.Read = request =>
        {
            var id = request.RequestUri!.AbsolutePath.Split('/')[^1];
            return "{\"data\":{\"id\":\"" + id + "\",\"parentID\":\"" + (id == "ses_grand" ? "ses_child" : "ses_root") + "\"}}";
        };
        Check(await OpenCodeSessionAncestry.IsAncestorAsync(client, "ses_grand", "ses_root"), "grandchild navigation verifies two ancestors");
        Check(await OpenCodeSessionAncestry.IsAncestorAsync(client, "ses_grand", "ses_child"), "grandchild returns to direct parent");
        handler.Read = request => "{\"data\":{\"id\":\"" + request.RequestUri!.AbsolutePath.Split('/')[^1] + "\",\"parentID\":\"ses_grand\"}}";
        Check(!await OpenCodeSessionAncestry.IsAncestorAsync(client, "ses_grand", "ses_root"), "navigation cycle fails closed");
        var reads = new List<string>();
        var descendants = new List<string>();
        await foreach (var child in OpenCodeSessionAncestry.EnumerateDescendantsAsync((query, _) =>
        {
            reads.Add(query.ParentId!);
            var childId = query.ParentId == "ses_root" ? "ses_child" : "ses_grand";
            return Task.FromResult(new OpenCodeSessionsResponse { Data = new() {
                new() { Id = childId, ParentId = query.ParentId }, new() { Id = "ses_root", ParentId = query.ParentId } } });
        }, "ses_root", maxDepth: 2)) descendants.Add(child.Id!);
        Check(descendants.Count == 2 && reads.Count == 2 && descendants[1] == "ses_grand",
            "tree loading reaches grandchildren, caps depth, visits each ID once");
        Console.WriteLine("PASS v2.6.7 session export/formatter and two-level navigation.");
    }

    private sealed class ExportHandler : HttpMessageHandler
    {
        internal string Body = "";
        internal HttpStatusCode Status = HttpStatusCode.OK;
        internal Uri? Uri;
        internal HttpMethod? Method;
        internal Func<HttpRequestMessage, string>? Read;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri = request.RequestUri; Method = request.Method;
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Read?.Invoke(request) ?? Body, Encoding.UTF8, "application/json") });
        }
    }
}
