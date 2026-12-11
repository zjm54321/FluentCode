using System;
using System.IO;
using System.Linq;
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
            Check(rolled.StartsWith(retained) && !rolled.Contains("old first line") && rolled.EndsWith("hresult=0x000002BB status=503\n"),
                "keeps whole UTF-8 lines, drops oldest half and preserves the newest record");
        }
        finally
        {
            release.Set();
            await log.FlushAsync(TimeSpan.FromSeconds(5));
            folder.Delete(recursive: true);
        }
    }
}
