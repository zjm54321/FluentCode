using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.OpenCode;
using static FluentCode.Services.OpenCode.OpenCodeRuntimeLog;

static partial class Checks
{
    private static async Task RuntimeLog()
    {
        var folder = Directory.CreateTempSubdirectory("fluentcode-runtime-");
        var path = Path.Combine(folder.FullName, "runtime.log");
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var log = new OpenCodeRuntimeLog();
        log.Configure(() =>
        {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return path;
        });
        try
        {
            var enqueue = Task.Run(() => log.Write(Source.App, Event.Diagnostic,
                diagnostic: "user prompt\r\nlevel=ERROR Authorization: Bearer SECRET-42\u2028forged"));
            Check(entered.Wait(TimeSpan.FromSeconds(5)), "path resolution reached the background writer");
            await enqueue.WaitAsync(TimeSpan.FromSeconds(2));
            log.Write(Source.Ui, Event.HandledException, error: true, hresult: -1);
            log.Write(Source.App, Event.Diagnostic, diagnostic: "opaqueSecretWithNoSpaces");
            log.Write(Source.App, Event.Diagnostic, diagnostic: "opencode-configuration-failed");
            Check(!File.Exists(path), "enqueue completes while the path resolver is blocked");
            release.Set();
            await log.FlushAsync(TimeSpan.FromSeconds(5));
            var initial = File.ReadAllLines(path, new UTF8Encoding(false, true));
            Check(initial.Length == 4, "one line per entry even when the attempted diagnostic contains control characters");
            Check(initial[0].EndsWith("level=WARN source=App message=redacted-diagnostic")
                && initial[2].EndsWith("message=redacted-diagnostic")
                && initial.All(line => !line.Contains("SECRET-42") && !line.Contains("opaqueSecret") && !line.Contains("user prompt")),
                "free text, bearer token and token-shaped labels are discarded");
            Check(initial[1].EndsWith("level=ERROR source=Ui message=HandledException hresult=0xFFFFFFFF")
                && initial[3].EndsWith("message=opencode-configuration-failed"), "fixed labels and numeric metadata are preserved");

            string[] knownEndpoints = ["api/session/active", "api/experimental/job", "api/experimental/persistent-pty",
                "api/session/{sessionID}", "api/session/{sessionID}/permission/{requestID}/reply"];
            foreach (var endpoint in knownEndpoints) log.Write(Source.Http, Event.Status, status: 400, endpoint: endpoint);
            string?[] unsafeEndpoints = [null, "opaqueSecretWithNoSpaces", "api/session/ses_secret",
                "api/session/active?sessionID=ses_secret", "api/experimental/persistent-pty?directory=SECRET-PATH",
                "api/session/{sessionID}/prompt?command=SECRET-COMMAND", "api/SECRET-PATH",
                "api/session/active\r\nlevel=ERROR secret=SECRET-42", "api/session/active\u2028SECRET-42"];
            foreach (var endpoint in unsafeEndpoints) log.Write(Source.Http, Event.Status, status: 500, endpoint: endpoint);
            await log.FlushAsync(TimeSpan.FromSeconds(5));
            var endpointEntries = File.ReadAllLines(path).Skip(4).ToArray();
            Check(endpointEntries.Length == knownEndpoints.Length + unsafeEndpoints.Length, "endpoint injection never adds log lines");
            Check(endpointEntries.Take(knownEndpoints.Length).Select(line => line[(line.IndexOf("endpoint=") + 9)..]).SequenceEqual(knownEndpoints),
                "exact fixed endpoint labels are preserved");
            Check(endpointEntries.Skip(knownEndpoints.Length).All(line => line.EndsWith("endpoint=other"))
                && endpointEntries.All(line => !line.Contains("SECRET") && !line.Contains("ses_secret") && !line.Contains("opaqueSecret")),
                "free-form paths, IDs, queries, secrets and control characters are redacted to other");

            // Start just below the cap with complete multibyte lines, then force one rolling trim.
            const string retained = "recent line 中文\n";
            var repeats = (MaxBytes - 8000) / Encoding.UTF8.GetByteCount(retained);
            File.WriteAllText(path, "old first line\n" + string.Concat(Enumerable.Repeat(retained, repeats)), new UTF8Encoding(false));
            Check(new FileInfo(path).Length > MaxBytes / 2, "rolling fixture has an old half");
            for (var i = 0; i < 700; i++) log.Write(Source.Http, Event.Status, status: 503, hresult: i);
            await log.FlushAsync(TimeSpan.FromSeconds(5));
            var bytes = File.ReadAllBytes(path);
            var rolled = new UTF8Encoding(false, true).GetString(bytes);
            Check(bytes.Length <= MaxBytes && bytes.Length >= MaxBytes / 2, "file remains within cap after trimming");
            Check(rolled.StartsWith(retained) && !rolled.Contains("old first line") && rolled.EndsWith("hresult=0x000002BB status=503 endpoint=other\n"),
                "keeps whole UTF-8 lines, drops oldest half and preserves the newest record");
        }
        finally
        {
            release.Set();
            await log.FlushAsync(TimeSpan.FromSeconds(5));
            folder.Delete(recursive: true);
        }
    }

    private static async Task RuntimeLogHttpEndpoints()
    {
        var folder = Directory.CreateTempSubdirectory("fluentcode-http-log-");
        var path = Path.Combine(folder.FullName, "runtime.log");
        Shared.Configure(() => path);
        try
        {
            using var http = new HttpClient(new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
                { Content = new StringContent("""{"command":"SECRET-COMMAND","env":"SECRET-ENV","sessionID":"ses_secret"}""") })));
            using var client = Client(http);
            foreach (var run in new Func<Task>[]
            {
                async () => { await client.GetActiveSessionsAsync(); },
                async () => { await client.HasRunningJobsAsync(default); },
                async () => { await client.HasRunningToolPtysAsync(default); },
                async () => { await client.GetSessionInfoAsync("ses_secret"); },
            })
            {
                bool rejected = false;
                try { await run(); }
                catch (OpenCodeApiException error) { rejected = error.StatusCode == 400; }
                Check(rejected, "HTTP failure remains an API error while logging its safe endpoint");
            }
            await Shared.FlushAsync(TimeSpan.FromSeconds(5));
            var entries = File.ReadAllLines(path);
            Check(entries.Length == 4 && entries.Select(line => line[(line.IndexOf("endpoint=") + 9)..]).SequenceEqual(new[]
                { "api/session/active", "api/experimental/job", "api/experimental/persistent-pty", "api/session/{sessionID}" }),
                "SendAsync HTTP status warnings identify each fixed global/detail route");
            Check(entries.All(line => line.Contains("source=Http message=Status status=400 endpoint=")
                && !line.Contains("SECRET") && !line.Contains("ses_secret") && !line.Contains("?")), "HTTP warnings never log body, IDs or query");
        }
        finally
        {
            await Shared.FlushAsync(TimeSpan.FromSeconds(5));
            Shared.Configure(() => null);
            folder.Delete(recursive: true);
        }
    }
}
