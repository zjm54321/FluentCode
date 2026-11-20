using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.OpenCode;

internal static class Program
{
    private static int assertions;
    private const string Receipt = "{\"data\":{\"id\":\"msg_ack\",\"sessionID\":\"ses_test\",\"type\":\"user\",\"payload\":{\"text\":\"accepted\"}}}";
    private const string PathSentinel = "LOCAL_PATH_MUST_NOT_LEAVE_CLIENT";

    private static async Task Main()
    {
        await AttachmentPreparation.RunAsync();
        await ClipboardImages();
        await Catalog();
        await DirectoryCatalogAndNestedCommand();
        await LiveQolCatalogContract();
        await QolClearServerCommand();
        await Mutations();
        await Attachments();
        Console.WriteLine($"PASS: command/attachment suite, {assertions} assertions; fake HTTP only; no UI or live server.");
    }

    private static void Check(bool condition, string message)
    {
        assertions++;
        if (!condition) throw new InvalidOperationException(message);
    }

    private static async Task ClipboardImages()
    {
        Check(OpenCodeClipboardImagePolicy.Classify(true, Array.Empty<string>()) == OpenCodeClipboardImageKind.Bitmap, "screenshot bitmap attaches");
        Check(OpenCodeClipboardImagePolicy.Classify(false, new[] { "photo.PNG", "photo.jpeg", "animation.webp" }) == OpenCodeClipboardImageKind.ImageFiles, "supported image file clipboard attaches case-insensitively");
        Check(OpenCodeClipboardImagePolicy.Classify(false, Array.Empty<string>()) == OpenCodeClipboardImageKind.DefaultText, "text-only clipboard leaves native paste unchanged");
        Check(OpenCodeClipboardImagePolicy.Classify(true, new[] { "photo.png", "notes.txt" }) == OpenCodeClipboardImageKind.Bitmap, "mixed bitmap/files/text prefers one bitmap, not duplicate attachments");
        Check(OpenCodeClipboardImagePolicy.Classify(false, new[] { "notes.txt", "photo.gif", "document.pdf" }) == OpenCodeClipboardImageKind.ImageFiles, "mixed files attach supported images only");
        Check(!OpenCodeClipboardImagePolicy.IsImageFile("notes.txt") && !OpenCodeClipboardImagePolicy.IsImageFile("photo.bmp")
            && OpenCodeClipboardImagePolicy.Classify(false, new[] { "notes.txt" }) == OpenCodeClipboardImageKind.DefaultText, "unsupported files do not bypass attachment format limits");
        var name = OpenCodeClipboardImagePolicy.PngName(new DateTime(2026, 10, 24, 3, 4, 5));
        Check(name == "粘贴的图片 030405.png", "generated PNG name uses padded invariant 24-hour time");
        var encoded = OpenCodeAttachment.Encode(new[] { new OpenCodeAttachmentDraft(name, "image/png", new byte[] { 1, 2, 3 }) });
        Check(encoded[0].Name == name && encoded[0].Uri == "data:image/png;base64,AQID", "clipboard PNG reuses validated image attachment flow");
        var error = await Reject<ArgumentException>(() => OpenCodeAttachment.Encode(new[]
            { new OpenCodeAttachmentDraft(name, "image/png", new byte[OpenCodeAttachment.MaxFileBytes + 1]) }));
        Check(error.Message.Contains("单个附件不得超过 10 MiB。", StringComparison.Ordinal), "clipboard size rejection reuses attachment error");
        Console.WriteLine("PASS clipboard images: bitmap/files/text/mixed classification, PNG name, validated payload, size rejection (10 assertions).");
    }

    private static async Task<T> Expect<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T expected) { assertions++; return expected; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private static Task<T> Reject<T>(Action action) where T : Exception => Expect<T>(() => { action(); return Task.CompletedTask; });

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            var response = await send(request, token);
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/prompt", StringComparison.Ordinal)
                && response.IsSuccessStatusCode && response.Content is StringContent && await response.Content.ReadAsStringAsync(token) == Receipt)
            {
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!;
                var reply = JsonNode.Parse(Receipt)!;
                reply["data"]!["id"] = body["id"]!.DeepClone(); reply["data"]!["payload"]!["text"] = body["text"]!.DeepClone();
                response.Content = new StringContent(reply.ToJsonString(), Encoding.UTF8, "application/json");
            }
            return response;
        }
    }

    private static OpenCodeClient Client(HttpClient http, TimeSpan? timeout = null) => new(http,
        new() { BaseUrl = "https://offline.invalid/prefix", Secret = "synthetic-secret", Timeout = timeout ?? TimeSpan.FromSeconds(10) }, true);

    private static async Task Catalog()
    {
        using var handler = new Handler((request, _) =>
        {
            Check(request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == "/prefix/api/command", "catalog exact GET path");
            Check(request.RequestUri!.Query == string.Empty && request.Content is null, "catalog no query/body");
            Check(request.Headers.Authorization?.ToString() == "Bearer synthetic-secret", "per-request auth reused");
            return Task.FromResult(Json("""
                {"data":[{"name":"review","description":"Review code"},{"name":"项目:check"},
                null,42,"bad",{}, {"name":3},{"name":""},{"name":"  "},{"name":"/local"},
                {"name":"two words"},{"name":"bad\nname"},{"name":"bad","description":5},
                {"name":"bad","description":null},{"name":"review","description":"duplicate"}]}
                """));
        });
        using var http = new HttpClient(handler);
        using var client = Client(http);
        var commands = await client.GetCommandsAsync();
        Check(commands.Count == 2 && commands[0] == new OpenCodeCommandInfo("review", "Review code")
            && commands[1] == new OpenCodeCommandInfo("项目:check"), "invalid rows ignored, no invented local commands, deduplicated in server order");
        Check(handler.Calls == 1, "one catalog request");
        Check(commands.All(c => c.Hints is null), "absent hints stay unknown (null), never 'no arguments'");

        // Optional argument metadata: only a well-formed array is trusted; anything else is unknown, never drops the row.
        using var hintsHttp = new HttpClient(new Handler((_, _) => Task.FromResult(Json("""
            {"data":[{"name":"none","hints":[]},{"name":"args","hints":["$1","$ARGUMENTS"]},{"name":"nullh","hints":null},
            {"name":"num","hints":[1]},{"name":"str","hints":"$1"},{"name":"blank","hints":[""]},{"name":"space","hints":["$ 1"]},
            {"name":"many","hints":["a","b","c","d","e","f","g","h","i","j","k","l","m","n","o","p","q"]}]}
            """))));
        using var hintsClient = Client(hintsHttp);
        var hinted = await hintsClient.GetCommandsAsync();
        Check(hinted.Count == 8, "malformed hints never drop a command");
        Check(hinted[0].Hints is { Count: 0 }, "explicit empty hints = known argument-free");
        Check(hinted[1].Hints is { } h && h.SequenceEqual(new[] { "$1", "$ARGUMENTS" }), "hint names kept in server order");
        Check(hinted.Skip(2).All(c => c.Hints is null), "null / non-string / non-array / blank / whitespace / over-long hints → unknown");

        foreach (var body in new[] { "{}", "{\"data\":null}", "{\"data\":{}}", "[1]", "invalid-json" })
        {
            using var badHttp = new HttpClient(new Handler((_, _) => Task.FromResult(Json(body))));
            using var badClient = Client(badHttp);
            await Expect<OpenCodeProtocolException>(() => badClient.GetCommandsAsync());
        }
        using var emptyHttp = new HttpClient(new Handler((_, _) => Task.FromResult(Json("{\"data\":[]}"))));
        using var emptyClient = Client(emptyHttp);
        Check((await emptyClient.GetCommandsAsync()).Count == 0, "empty directory valid");
        using var errorHandler = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)
            { Content = new StringContent("DO_NOT_ECHO_SECRET") }));
        using var errorHttp = new HttpClient(errorHandler);
        using var errorClient = Client(errorHttp);
        var error = await Expect<OpenCodeApiException>(() => errorClient.GetCommandsAsync());
        Check(error.StatusCode == 403 && error.ServerMessage is null && error.ErrorTag is null
            && !error.ToString().Contains("DO_NOT_ECHO_SECRET"), "catalog HTTP error sanitized");
        Check(errorHandler.Calls == 1, "catalog errors not retried");
        Console.WriteLine("PASS group 1: command catalog, malformed rows/envelopes, HTTP errors.");
    }

    private static async Task DirectoryCatalogAndNestedCommand()
    {
        var beforeAssertions = assertions;
        // Pinned core/config/plugin/command.ts:170-180 and core/test/config/command.test.ts:203-218:
        // commands/nested/docs.md is listed and executed literally as nested/docs.
        const string directory = "/srv/projects/remote work/项目 & tools?#%";
        const string catalogUrl = "https://offline.invalid/prefix/api/command?location%5Bdirectory%5D=%2Fsrv%2Fprojects%2Fremote%20work%2F%E9%A1%B9%E7%9B%AE%20%26%20tools%3F%23%25";
        const string commandUrl = "https://offline.invalid/prefix/api/session/ses_remote/command";
        const string text = "--topic docs & api";
        var requests = new List<string>();
        using var handler = new Handler(async (request, token) =>
        {
            requests.Add(request.Method + " " + request.RequestUri!.AbsoluteUri);
            Check(request.Headers.Authorization?.ToString() == "Bearer synthetic-secret", "directory-scoped requests keep per-request authorization");
            if (request.Method == HttpMethod.Get)
            {
                Check(request.RequestUri!.AbsoluteUri == catalogUrl && request.Content is null,
                    "nondefault directory catalog uses exact prefixed URL, encoded deepObject key/value, and no body");
                return Json("""
                    {"location":{"directory":"/srv/projects/remote work/项目 & tools?#%"},"data":[{"name":"nested/docs","description":"Write docs","hints":["$ARGUMENTS"]},
                    {"name":"nested/docs","description":"duplicate"},{"name":"/nested/docs"},{"name":"nested/docs/"},
                    {"name":"nested//docs"},{"name":"nested/./docs"},{"name":"nested/../docs"},
                    {"name":"nested\\docs"},{"name":"nested/two words"},{"name":"nested/bad\u0000name"}]}
                    """);
            }
            Check(request.Method == HttpMethod.Post && request.RequestUri!.AbsoluteUri == commandUrl && request.RequestUri.Query.Length == 0,
                "nested command uses session-owned POST route, not a name route or catalog-directory query");
            Check(request.Content!.Headers.ContentType?.MediaType == "application/json"
                && await request.Content.ReadAsStringAsync(token) == "{\"name\":\"nested/docs\",\"text\":\"--topic docs \\u0026 api\"}",
                "nested name and escaped arguments round-trip in exact JSON body");
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        using var http = new HttpClient(handler);
        using var client = Client(http);
        var catalog = await client.GetCommandsAsync(directory, CancellationToken.None);
        Check(catalog.Count == 1 && catalog[0].Name == "nested/docs" && catalog[0].Description == "Write docs"
            && catalog[0].Hints is { } hints && hints.SequenceEqual(new[] { "$ARGUMENTS" }),
            "nested command admitted once with unchanged description/hints; malformed relative names ignored");
        await client.ExecuteCommandAsync("ses_remote", catalog[0].Name, text);
        Check(requests.SequenceEqual(new[] { "GET " + catalogUrl, "POST " + commandUrl }),
            "nondefault catalog plus literal nested command execute once without default-directory fallback or retry");

        var before = handler.Calls;
        foreach (var invalidDirectory in new[] { null!, "", " \t" })
            await Expect<ArgumentException>(() => client.GetCommandsAsync(invalidDirectory, CancellationToken.None));
        Check(handler.Calls == before, "explicit missing/blank directory rejects before HTTP instead of selecting the backend default");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var catalogCancellation = await Expect<OperationCanceledException>(() => client.GetCommandsAsync(directory, cancelled.Token));
        Check(catalogCancellation.CancellationToken == cancelled.Token && handler.Calls == before,
            "pre-cancelled directory catalog preserves caller token with zero dispatches");
        var starterCalls = 0;
        var revoked = await Expect<OperationCanceledException>(() => client.ExecuteCommandGuardedAsync("ses_remote", "nested/docs", text, null,
            _ => { starterCalls++; return false; }, CancellationToken.None));
        Check(revoked.CancellationToken == CancellationToken.None && starterCalls == 1 && handler.Calls == before,
            "revoked source blocks nested command at final synchronous starter with zero dispatches");
        var commandCancellation = await Expect<OperationCanceledException>(() => client.ExecuteCommandGuardedAsync("ses_remote", "nested/docs", text, null,
            action => { starterCalls++; action(); return true; }, cancelled.Token));
        Check(commandCancellation.CancellationToken == cancelled.Token && starterCalls == 1 && handler.Calls == before,
            "pre-cancelled nested command never invokes the source starter or transport");
        await client.ExecuteCommandGuardedAsync("ses_remote", "nested/docs", text, null,
            action => { starterCalls++; action(); return true; }, CancellationToken.None);
        Check(starterCalls == 2 && handler.Calls == before + 1, "accepted source starter dispatches nested command exactly once");

        using var legacyHandler = new Handler((request, _) =>
        {
            Check(request.Method == HttpMethod.Get && request.RequestUri!.AbsoluteUri == "https://offline.invalid/prefix/api/command"
                && request.Content is null, "legacy cancellation-token overload keeps exact default-directory URL and no body");
            return Task.FromResult(Json("{\"data\":[]}"));
        });
        using var legacyHttp = new HttpClient(legacyHandler);
        using var legacyClient = Client(legacyHttp);
        Check((await legacyClient.GetCommandsAsync(default)).Count == 0, "legacy default literal remains source-compatible");
        Check((await legacyClient.GetCommandsAsync(CancellationToken.None)).Count == 0, "legacy positional token remains source-compatible");
        Check((await legacyClient.GetCommandsAsync(cancellationToken: CancellationToken.None)).Count == 0,
            "legacy named token remains source-compatible");
        Check(legacyHandler.Calls == 3, "each legacy call makes one catalog request");

        using var errorHandler = new Handler((request, _) =>
        {
            Check(request.RequestUri!.AbsoluteUri == catalogUrl, "failed directory lookup retains explicit location");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        using var errorHttp = new HttpClient(errorHandler);
        using var errorClient = Client(errorHttp);
        var error = await Expect<OpenCodeApiException>(() => errorClient.GetCommandsAsync(directory, CancellationToken.None));
        Check(error.StatusCode == 404 && errorHandler.Calls == 1, "directory catalog errors surface without retry/default-location fallback");
        Console.WriteLine($"PASS directory-scoped commands: exact encoded URL/JSON, nested catalog/POST, legacy overloads, cancellation/source guard, no fallback ({assertions - beforeAssertions} assertions).");
    }

    private static async Task LiveQolCatalogContract()
    {
        var before = assertions;
        // Read-only probe of the running QOL 2.1.4 service: Basic/opencode, deepObject location,
        // { location: { directory }, data: [...] }; rows contain name/description but no hints.
        const string directory = "/home/ming";
        var names = new[] { "init", "review", "deepwork", "reflect", "loop", "interview", "implement", "acp", "acp-cache", "clear-encrypted-contents" };
        using var handler = new Handler((request, _) =>
        {
            Check(request.Method == HttpMethod.Get && request.RequestUri!.AbsoluteUri == "https://offline.invalid/api/command?location%5Bdirectory%5D=%2Fhome%2Fming"
                && request.Content is null, "observed QOL catalog uses one location-scoped body-free GET");
            Check(request.Headers.Authorization?.ToString() == "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:synthetic-password")),
                "QOL service discovery credentials use Basic/opencode, not Bearer");
            return Task.FromResult(Json(JsonSerializer.Serialize(new
            {
                location = new { directory },
                data = names.Select(name => new { name, description = "Server command " + name }).ToArray(),
            })));
        });
        using var http = new HttpClient(handler);
        using var client = new OpenCodeClient(http, new()
        {
            BaseUrl = "https://offline.invalid", AuthenticationMode = OpenCodeAuthenticationMode.Basic,
            Username = "opencode", Secret = "synthetic-password",
        }, true);
        var rows = await client.GetCommandsAsync(directory, CancellationToken.None);
        Check(rows.Select(row => row.Name).SequenceEqual(names), "all ten observed QOL names survive the location/data response envelope in server order");
        Check(rows.All(row => row.Description == "Server command " + row.Name && row.Hints is null),
            "observed description-only rows remain usable; absent hints do not become known argument-free");
        Check(handler.Calls == 1, "catalog discovery needs no skills/MCP prompts/secondary catalog or fallback");
        Console.WriteLine($"PASS live QOL catalog fixture: Basic/opencode, exact location query, location/data envelope, ten hint-free commands ({assertions - before} assertions; synthetic credentials, fake HTTP).");
    }

    private static async Task QolClearServerCommand()
    {
        // QOL plugins/clear-encrypted/src/index.ts:219-228; core/src/command.ts:65-69.
        // The server slash command has no hints or structured success result; clear RPC counts are a separate contract.
        var requests = new List<string>();
        using var handler = new Handler(async (request, token) =>
        {
            requests.Add(request.Method + " " + request.RequestUri!.AbsolutePath);
            Check(request.RequestUri.Query.Length == 0 && request.Headers.Authorization?.ToString() == "Bearer synthetic-secret",
                "QOL clear command reuses normal command authorization without query");
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath == "/prefix/api/command")
            {
                Check(request.Content is null, "QOL clear discovery is a body-free catalog GET");
                return Json("""
                    {"data":[{"name":"clear-encrypted-contents","description":"Clear encrypted reasoning content from the current session while preserving chat history"}]}
                    """);
            }
            Check(request.Method == HttpMethod.Post && request.RequestUri.AbsolutePath == "/prefix/api/session/ses_test/command",
                "QOL clear executes through the generic server-command endpoint, not prompt/plugin RPC");
            var body = await request.Content!.ReadAsStringAsync(token);
            Check(body == "{\"name\":\"clear-encrypted-contents\",\"text\":\"\"}",
                "QOL clear exact argument-free command payload; no files/agents/skills or RPC-count fields");
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        using var http = new HttpClient(handler);
        using var client = Client(http);
        var command = (await client.GetCommandsAsync()).Single();
        Check(command.Name == "clear-encrypted-contents"
            && command.Description == "Clear encrypted reasoning content from the current session while preserving chat history"
            && command.Hints is null, "QOL clear discovered literally; missing hints remain unknown, not inferred argument support");
        await client.ExecuteCommandAsync("ses_test", command.Name);
        Check(requests.SequenceEqual(new[] { "GET /prefix/api/command", "POST /prefix/api/session/ses_test/command" }),
            "QOL clear catalog plus one 204 command callback only; no retries/RPC/result-count invention");
        Console.WriteLine("PASS QOL clear server command: literal catalog, empty text/no attachments, generic execution/204; fake HTTP only.");
    }

    private static async Task Mutations()
    {
        var requests = new List<(string Path, byte[] Body)>();
        using var handler = new Handler(async (request, ct) =>
        {
            Check(request.Method == HttpMethod.Post && request.RequestUri!.Query == string.Empty, "mutation single POST without order/query");
            Check(request.Content!.Headers.ContentType?.MediaType == "application/json", "JSON content type");
            requests.Add((request.RequestUri!.AbsolutePath, await request.Content!.ReadAsByteArrayAsync(ct)));
            return request.RequestUri.AbsolutePath.EndsWith("/command", StringComparison.Ordinal)
                ? new(HttpStatusCode.NoContent) : Json(Receipt);
        });
        using var http = new HttpClient(handler);
        using var client = Client(http);
        var files = OpenCodeAttachment.Encode(new[] { new OpenCodeAttachmentDraft(@"C:\" + PathSentinel + @"\hello.txt", null, Encoding.UTF8.GetBytes("hello")) });
        await client.ExecuteCommandAsync("ses_test", "review", "--staged", files);
        Check(requests[^1].Path == "/prefix/api/session/ses_test/command", "command endpoint");
        using (var document = JsonDocument.Parse(requests[^1].Body))
        {
            var root = document.RootElement;
            Check(root.EnumerateObject().Count() == 3 && root.GetProperty("name").GetString() == "review"
                && root.GetProperty("text").GetString() == "--staged", "command only name,text,files");
            Check(root.GetProperty("files")[0].GetProperty("uri").GetString() == "data:text/plain;base64,aGVsbG8=", "command attachment exact data URL");
        }
        await client.ExecuteCommandAsync("ses_test", "review");
        Check(Encoding.UTF8.GetString(requests[^1].Body) == "{\"name\":\"review\",\"text\":\"\"}", "optional command args normalized to contract-required text; absent files omitted");
        await client.ExecuteCommandAsync("ses_test", "review", "", Array.Empty<PromptFileAttachment>());
        Check(Encoding.UTF8.GetString(requests[^1].Body) == "{\"name\":\"review\",\"text\":\"\",\"files\":[]}", "explicit empty files retained");
        await client.ExecuteCommandAsync("ses_test", new string('x', 256));
        using (var document = JsonDocument.Parse(requests[^1].Body))
            Check(document.RootElement.GetProperty("name").GetString() == new string('x', 256), "exact 256-character command name remains valid");
        var ack = await client.SendPromptAsync("ses_test", "hello", files, default);
        Check(ack.Id == JsonDocument.Parse(requests[^1].Body).RootElement.GetProperty("id").GetString() && ack.SessionId == "ses_test", "attachment prompt returns the echoed client admission ID");
        using (var document = JsonDocument.Parse(requests[^1].Body))
            Check(document.RootElement.EnumerateObject().Count() == 3, "attachment prompt contains text, files and client id only");
        Check(requests.All(r => !Encoding.UTF8.GetString(r.Body).Contains(PathSentinel)
            && !Encoding.UTF8.GetString(r.Body).Contains("file:")), "neither command nor prompt sends path sentinel");

        // Literal baseline, not a test-side reimplementation of PromptBody. Also compile legacy default literal.
        const string legacyText = "line\n\"quoted\" + < & 中";
        var expected = Encoding.UTF8.GetBytes("{\"text\":\"line\\n\\u0022quoted\\u0022 \\u002B \\u003C \\u0026 \\u4E2D\",\"id\":\"msg_baseline\"}");
        await client.SendPromptAsync("ses_test", legacyText, default);
        using (var baseline = JsonDocument.Parse(requests[^1].Body))
            Check(baseline.RootElement.EnumerateObject().Count() == 2 && baseline.RootElement.GetProperty("text").GetString() == legacyText
                && baseline.RootElement.GetProperty("id").GetString()!.Length == 30, "three-argument plaintext prompt adds a generated id, preserving exact text and no files");
        await client.SendPromptAsync("ses_test", legacyText, null, default, "msg_baseline");
        Check(requests[^1].Body.SequenceEqual(expected), "null files preserve id-bearing plaintext encoding");
        await client.SendPromptAsync("ses_test", legacyText, Array.Empty<PromptFileAttachment>(), default, "msg_baseline");
        Check(requests[^1].Body.SequenceEqual(expected), "empty files preserve id-bearing plaintext encoding");

        var before = handler.Calls;
        foreach (var name in new[] { null!, "", " ", "/review", "review/", "nested//docs", "nested/./docs", "nested/../docs",
            "two words", "a\nb", "a\0b", "a\\b", ".", "..", new string('x', 257) })
            await Expect<ArgumentException>(() => client.ExecuteCommandAsync("ses_test", name));
        foreach (var id in new[] { "", "..", "other", "ses", "ses/x" })
            await Expect<ArgumentException>(() => client.ExecuteCommandAsync(id, "review"));
        Check(handler.Calls == before, "invalid names/session IDs issue zero requests");

        foreach (var command in new[] { true, false })
        {
            Task Send(OpenCodeClient c) => command ? c.ExecuteCommandAsync("ses_test", "review", files: files)
                : c.SendPromptAsync("ses_test", "hello", files, default);
            using var timedHandler = new Handler(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return new(HttpStatusCode.NoContent); });
            using var timedHttp = new HttpClient(timedHandler);
            using var timedClient = Client(timedHttp, TimeSpan.FromMilliseconds(30));
            var timed = await Expect<OpenCodeTimeoutException>(() => Send(timedClient));
            Check(timedHandler.Calls == 1 && !timed.Message.Contains("ses_test"), "timeout stays ambiguous, sanitized, never retried");

            using var brokenHandler = new Handler((_, _) => throw new HttpRequestException("SECRET_NETWORK_DETAIL"));
            using var brokenHttp = new HttpClient(brokenHandler);
            using var brokenClient = Client(brokenHttp);
            var broken = await Expect<OpenCodeTransportException>(() => Send(brokenClient));
            Check(brokenHandler.Calls == 1 && !broken.ToString().Contains("SECRET_NETWORK_DETAIL"), "disconnect stays ambiguous, sanitized, never retried");
            using var ioHttp = new HttpClient(new Handler((_, _) => throw new IOException("SECRET_IO_DETAIL")));
            using var ioClient = Client(ioHttp);
            await Expect<OpenCodeTransportException>(() => Send(ioClient));

            using var rejectedHandler = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)));
            using var rejectedHttp = new HttpClient(rejectedHandler);
            using var rejectedClient = Client(rejectedHttp);
            Check((await Expect<OpenCodeApiException>(() => Send(rejectedClient))).StatusCode == 400 && rejectedHandler.Calls == 1, "explicit HTTP rejection preserved without retry");

            using var malformedHandler = new Handler((_, _) => Task.FromResult(Json("{}")));
            using var malformedHttp = new HttpClient(malformedHandler);
            using var malformedClient = Client(malformedHttp);
            await Expect<OpenCodeProtocolException>(() => Send(malformedClient));
            Check(malformedHandler.Calls == 1, "wrong success contract remains unknown, no retry");
        }
        using var cancelled = new CancellationTokenSource();
        using var cancelHandler = new Handler((_, _) => { cancelled.Cancel(); throw new OperationCanceledException(); });
        using var cancelHttp = new HttpClient(cancelHandler);
        using var cancelClient = Client(cancelHttp);
        var cancellation = await Expect<OperationCanceledException>(() => cancelClient.ExecuteCommandAsync("ses_test", "review", cancellationToken: cancelled.Token));
        Check(cancellation.CancellationToken == cancelled.Token && cancelHandler.Calls == 1, "mid-command caller cancellation preserved, outcome not retried");
        Console.WriteLine("PASS group 2: command/prompt wire contract, legacy bytes, validation, mutation timeout/disconnect/cancel/no retry.");
    }

    private static async Task Attachments()
    {
        var bytes = new byte[] { 0, 1, 2, 251, 255 };
        var png = OpenCodeAttachment.Encode(new[] { new OpenCodeAttachmentDraft(@"C:\" + PathSentinel + @"\image.PNG", null, bytes) });
        Check(png[0].Uri == "data:image/png;base64,AAEC+/8=" && png[0].Name == "image.PNG", "exact binary data URL and Windows basename");
        var names = new[] { "/" + PathSentinel + "/file.txt", @"\\server\" + PathSentinel + @"\file.txt", @"C:file.txt", @"C:\mixed/path\file.txt" };
        foreach (var name in names)
            Check(OpenCodeAttachment.Encode(new[] { new OpenCodeAttachmentDraft(name, "text/plain", Array.Empty<byte>()) })[0].Name == "file.txt", "cross-platform basename only");
        var formats = new Dictionary<string, string>
        {
            ["png"] = "image/png", ["jpeg"] = "image/jpeg", ["jpg"] = "image/jpeg", ["gif"] = "image/gif",
            ["webp"] = "image/webp", ["txt"] = "text/plain", ["md"] = "text/markdown", ["markdown"] = "text/markdown",
            ["pdf"] = "application/pdf", ["json"] = "application/json",
        };
        foreach (var format in formats)
        {
            Check(OpenCodeAttachment.Encode(new[] { new OpenCodeAttachmentDraft("file." + format.Key, "application/octet-stream", bytes) })[0].Uri.StartsWith("data:" + format.Value + ";base64,"), "extension fallback whitelist");
            Check(OpenCodeAttachment.Encode(new[] { new OpenCodeAttachmentDraft("file.unknown", format.Value.ToUpperInvariant(), bytes) }).Count == 1, "explicit allowed MIME normalized");
        }
        var small = new OpenCodeAttachmentDraft("ok.txt", null, bytes);
        Check(OpenCodeAttachment.Encode(Array.Empty<OpenCodeAttachmentDraft>()).Count == 0, "empty draft batch");
        Check(OpenCodeAttachment.Encode(Enumerable.Repeat(small, 10).ToArray()).Count == 10, "ten attachments accepted");
        await Reject<ArgumentException>(() => OpenCodeAttachment.Encode(Enumerable.Repeat(small, 11).ToArray()));
        var max = new OpenCodeAttachmentDraft("max.txt", "text/plain", new byte[OpenCodeAttachment.MaxFileBytes]);
        Check(OpenCodeAttachment.Encode(new[] { max }).Count == 1, "exact 10 MiB file accepted");
        Check(OpenCodeAttachment.Encode(new[] { max, max }).Count == 2, "exact 20 MiB raw total accepted within serialized budget");
        await Reject<ArgumentException>(() => OpenCodeAttachment.Encode(new[] { small, max with { Bytes = new byte[OpenCodeAttachment.MaxFileBytes + 1] } }));
        await Reject<ArgumentException>(() => OpenCodeAttachment.Encode(new[] { max, max, small with { Bytes = new byte[1] } }));
        foreach (var invalid in new[]
        {
            small with { Name = "unknown.exe" }, small with { Mime = "application/x-msdownload" },
            small with { Mime = "text/html" }, small with { Name = ".." }, small with { Name = "x\ny.txt" },
            small with { Name = "C:\\" }, small with { Bytes = null! }, null!,
        }) await Reject<ArgumentException>(() => OpenCodeAttachment.Encode(new[] { small, invalid }));
        var plusBytes = new byte[OpenCodeAttachment.MaxFileBytes];
        Array.Fill(plusBytes, (byte)251);
        var expanded = await Reject<ArgumentException>(() => OpenCodeAttachment.Encode(new[] { max with { Bytes = plusBytes } }));
        Check(expanded.Message.Contains("28 MiB"), "JSON escaping inflation included, not only Base64 estimate");

        using var handler = new Handler((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("/command", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.NoContent) : Json(Receipt)));
        using var http = new HttpClient(handler);
        using var client = Client(http);
        foreach (var uri in new[] { @"C:\" + PathSentinel + @"\secret.txt", "file:///C:/" + PathSentinel + "/secret.txt",
            "http://offline.invalid/file", "https://offline.invalid/file", "data:text/html;base64,YQ==",
            "data:text/plain,hello", "data:text/plain;base64,@@@", "data:text/plain;base64,YQ==\n", "data:text/plain;base64,YR==", "data:text/plain;charset=utf-8;base64,YQ==" })
        {
            var files = new[] { png[0], new PromptFileAttachment(uri) };
            var error = await Expect<ArgumentException>(() => client.SendPromptAsync("ses_test", "", files, default));
            await Expect<ArgumentException>(() => client.ExecuteCommandAsync("ses_test", "review", files: files));
            Check(!error.ToString().Contains(PathSentinel), "attachment validation errors do not echo path");
        }
        await Expect<ArgumentException>(() => client.SendPromptAsync("ses_test", "", Enumerable.Repeat(png[0], 11).ToArray(), default));
        await Expect<ArgumentException>(() => client.ExecuteCommandAsync("ses_test", "review", files: new[] { png[0], null! }));
        var tooBig = new PromptFileAttachment("data:text/plain;base64," + Convert.ToBase64String(new byte[OpenCodeAttachment.MaxFileBytes + 1]));
        await Expect<ArgumentException>(() => client.SendPromptAsync("ses_test", "", new[] { tooBig }, default));
        var maxFiles = OpenCodeAttachment.Encode(new[] { max, max });
        await Expect<ArgumentException>(() => client.ExecuteCommandAsync("ses_test", "review", files: new[] { maxFiles[0], maxFiles[1], png[0] }));
        Check(handler.Calls == 0, "all invalid attachment batches rejected atomically at send boundary with zero requests");

        var empty = new[] { new PromptFileAttachment("data:text/plain;base64,", "empty.txt") };
        var overhead = (await client.PreparePromptAsync("ses_test", "", empty, default)).Body.Length;
        var exactText = new string('x', OpenCodeAttachment.MaxRequestBytes - overhead);
        await client.SendPromptAsync("ses_test", exactText, empty, default);
        Check(handler.Calls == 1, "exact 28 MiB serialized prompt accepted");
        await Expect<ArgumentException>(() => client.SendPromptAsync("ses_test", exactText + "x", empty, default));
        await Expect<ArgumentException>(() => client.ExecuteCommandAsync("ses_test", "review", new string('x', OpenCodeAttachment.MaxRequestBytes), empty));
        Check(handler.Calls == 1, "actual text counted; above serialized cap rejects before request");
        // Bypassing the draft still strips the supplied metadata path before it reaches transport.
        using var safeHandler = new Handler(async (request, ct) =>
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            Check(!body.Contains(PathSentinel) && !body.Contains("file:"), "direct DTO filename also strips local path");
            return Json(Receipt);
        });
        using var safeHttp = new HttpClient(safeHandler);
        using var safeClient = Client(safeHttp);
        await safeClient.SendPromptAsync("ses_test", "", new[] { empty[0] with { Name = @"C:\" + PathSentinel + @"\empty.txt" } }, default);
        Console.WriteLine("PASS group 3: data URLs, MIME/basename, quantity/raw/serialized limits, atomic zero-request rejection.");
    }
}
