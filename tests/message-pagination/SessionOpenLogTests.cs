using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using FluentCode.Pages;
using FluentCode.Services.OpenCode;

// The release timing record of session opens (session-open.log): line formats, the size cap, what can never
// reach the file, and the page hooks that feed it. Invented neutral ids only.
internal static partial class Program
{
    private static readonly Regex OpenLogPrefix = new(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z v=[0-9.]+ ", RegexOptions.CultureInvariant);

    private static string OpenLogPath(string name)
    {
        var directory = Path.Combine(Path.GetTempPath(), "session-open-" + Guid.NewGuid().ToString("N"));
        return Path.Combine(directory, "logs", name);
    }

    private static string[] OpenLogLines(string path) => File.Exists(path)
        ? File.ReadAllText(path, Encoding.UTF8).Split('\n', StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>();

    private static async Task SessionOpenLogFormats()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            // A decimal comma and a different calendar must not leak into the record.
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var kept = new OpenCodeSessionOpenKept(10, 4, 12 * 1024 * 1024 + 300 * 1024);
            var request = new OpenCodeSessionOpenRequest(30, 531_234, 12.4, 40.6, 9.2, 0.6, 3.49);
            Check(OpenCodeSessionOpenLog.FormatOpen(OpenCodeSessionOpenKind.Cold, "s3", kept, request, 30, 14.2, 92.5)
                == "open kind=cold tag=s3 tabs=10 kept=4 kept_mib=12.3 msgs=30 bytes=531234 headers_ms=12 body_ms=41 parse_ms=9 queue_ms=1 accept_ms=3 apply_ms=14 frame_ms=92 view=miss",
                "cold open line: fixed key order, invariant culture, whole milliseconds");
            Check(OpenCodeSessionOpenLog.FormatOpen(OpenCodeSessionOpenKind.Warm, "s1", kept, request, 130, 6, 11)
                == "open kind=warm tag=s1 tabs=10 kept=4 kept_mib=12.3 msgs=130 apply_ms=6 frame_ms=11 view=miss"
                && OpenCodeSessionOpenLog.FormatOpen(OpenCodeSessionOpenKind.Tail, "s2", kept, null, 30, 5, 9)
                == "open kind=tail tag=s2 tabs=10 kept=4 kept_mib=12.3 msgs=30 apply_ms=5 frame_ms=9 view=miss",
                "an open drawn from memory carries no request field, even when one is offered");
            Check(OpenCodeSessionOpenLog.FormatOpen(OpenCodeSessionOpenKind.Warm, "s1", kept, null, 130, 1, 2, viewHit: true)
                == "open kind=warm tag=s1 tabs=10 kept=4 kept_mib=12.3 msgs=130 apply_ms=1 frame_ms=2 view=hit",
                "view-cache hit is an additive non-identifying field; warm kind and prior keys stay intact");
            Check(OpenCodeSessionOpenLog.FormatReconcile(true, "s1", request, 2)
                == "reconcile result=connected tag=s1 msgs=30 bytes=531234 headers_ms=12 body_ms=41 parse_ms=9 queue_ms=1 accept_ms=3 apply_ms=2"
                && OpenCodeSessionOpenLog.FormatReconcile(false, "s1", request, 2).StartsWith("reconcile result=replaced tag=s1 ", StringComparison.Ordinal),
                "reconcile line names its result and carries the request fields");
            Check(OpenCodeSessionOpenLog.FormatPage(OpenCodeSessionPageKind.Grow, "s4", request, 7).StartsWith("grow tag=s4 msgs=30 bytes=531234 ", StringComparison.Ordinal)
                && OpenCodeSessionOpenLog.FormatPage(OpenCodeSessionPageKind.Older, "s4", request, 7).EndsWith(" accept_ms=3 apply_ms=7", StringComparison.Ordinal)
                && OpenCodeSessionOpenLog.FormatPage(OpenCodeSessionPageKind.Prefetch, "s4", request, null)
                    == "prefetch tag=s4 msgs=30 bytes=531234 headers_ms=12 body_ms=41 parse_ms=9 queue_ms=1 accept_ms=3"
                && OpenCodeSessionOpenLog.FormatPage(OpenCodeSessionPageKind.BackgroundRefresh, "s4", request, null).StartsWith("bg-refresh tag=s4 ", StringComparison.Ordinal),
                "grow/older/prefetch/bg-refresh lines: apply_ms only where a page reached the view");
            Check(OpenCodeSessionOpenLog.FormatRefreshSummary(27, 1_423_000, 180.5, 912.4) == "refresh-summary count=27 mean_bytes=1423000 mean_ms=180 max_ms=912",
                "refresh summary line");
            Check(OpenCodeSessionOpenLog.FormatOpen(OpenCodeSessionOpenKind.Cold, "s1", new(-1, -2, -3), new(-1, -5, double.NaN, double.PositiveInfinity, -4, 1e40, -0.2), -7, double.NaN, -1)
                == "open kind=cold tag=s1 tabs=0 kept=0 kept_mib=0.0 msgs=0 bytes=0 headers_ms=0 body_ms=0 parse_ms=0 queue_ms=2147483647 accept_ms=0 apply_ms=0 frame_ms=0 view=miss",
                "negative and non-finite inputs cannot break the line grammar");
        }
        finally { CultureInfo.CurrentCulture = culture; }

        // Refresh summary: at most one line per minute of refreshing, and the rest at flush.
        var path = OpenLogPath("summary.log");
        long ticks = 0;
        var clock = new DateTimeOffset(2030, 1, 2, 3, 4, 5, 678, TimeSpan.FromHours(8));
        var log = new OpenCodeSessionOpenLog(() => clock, () => ticks);
        log.Configure(() => path, "1.2.3");
        var second = System.Diagnostics.Stopwatch.Frequency;
        for (var i = 0; i < 30; i++) { log.NoteRefresh(1000 + i, 100 + i); ticks += 2 * second; } // 58 s of refreshing
        await log.FlushAsync(TimeSpan.FromSeconds(5));
        Check(OpenLogLines(path).Length == 1 && OpenLogLines(path)[0] == "2030-01-01T19:04:05.678Z v=1.2.3 refresh-summary count=30 mean_bytes=1014 mean_ms=114 max_ms=129",
            "a pending summary is written at flush, stamped in UTC with the product version");
        ticks = 0;
        for (var i = 0; i < 91; i++) { log.NoteRefresh(2000, 50); ticks += 2 * second; } // 180 s: two full minutes and a rest
        await log.FlushAsync(TimeSpan.FromSeconds(5));
        var summaries = OpenLogLines(path).Skip(1).ToArray();
        Check(summaries.Length == 3 && summaries[0].EndsWith("refresh-summary count=31 mean_bytes=2000 mean_ms=50 max_ms=50", StringComparison.Ordinal)
            && summaries[1].EndsWith(" count=31 mean_bytes=2000 mean_ms=50 max_ms=50", StringComparison.Ordinal)
            && summaries[2].EndsWith(" count=29 mean_bytes=2000 mean_ms=50 max_ms=50", StringComparison.Ordinal),
            "three minutes of refreshing give one summary per minute, never one per refresh");
    }

    private static async Task SessionOpenLogFile()
    {
        // Nothing configured (every headless host, and the app before launch): lines are dropped, no file appears.
        var silent = new OpenCodeSessionOpenLog();
        silent.WriteOpen(OpenCodeSessionOpenKind.Cold, "ses_a", default, null, 1, 1, 1);
        await silent.FlushAsync(TimeSpan.FromSeconds(5));

        // Privacy: marker text through every input that could carry it.
        const string marker = "MARKER";
        var path = OpenLogPath("privacy.log");
        var log = new OpenCodeSessionOpenLog();
        log.Configure(() => path, "9.8.7-" + marker + " /home/" + marker + " https://" + marker + ".invalid");
        var ids = new[] { "ses_" + marker, marker + " title with spaces", "/work/" + marker, "https://" + marker + ".invalid:49375/x?y=" + marker, "provider/" + marker + "-model", marker + "\nopen kind=cold tag=s9" };
        foreach (var id in ids)
        {
            log.WriteOpen(OpenCodeSessionOpenKind.Cold, id, new(3, 2, 4096), new(30, 500, 1, 2, 3, 4, 5), 30, 6, 7);
            log.WriteOpen(OpenCodeSessionOpenKind.Warm, id, new(3, 2, 4096), null, 30, 6, 7);
            log.WriteReconcile(false, id, new(30, 500, 1, 2, 3, 4, 5), 6);
            foreach (var kind in Enum.GetValues<OpenCodeSessionPageKind>()) log.WritePage(kind, id, new(30, 500, 1, 2, 3, 4, 5), 6);
        }
        Check(log.Tag(ids[0]) == "s1" && log.Tag(ids[5]) == "s6" && log.Tag(ids[0]) == "s1" && log.Tag(null) == "s0" && log.Tag("") == "s0",
            "a session is its ordinal within this run, stable across repeated opens");
        Check(OpenCodeSessionOpenLog.FormatOpen(OpenCodeSessionOpenKind.Warm, "ses_" + marker, default, null, 0, 0, 0).Contains(" tag=s0 ", StringComparison.Ordinal)
            && OpenCodeSessionOpenLog.FormatPage(OpenCodeSessionPageKind.Older, "s12 " + marker, default, null).StartsWith("older tag=s0 ", StringComparison.Ordinal),
            "only the ordinal form of a tag can reach a line, whatever a caller passes");
        Check(!File.Exists(path), "writing never happens on the calling thread");
        await log.FlushAsync(TimeSpan.FromSeconds(5));
        var text = File.ReadAllText(path, Encoding.UTF8);
        var lines = OpenLogLines(path);
        Check(lines.Length == ids.Length * 7 && !text.Contains(marker, StringComparison.OrdinalIgnoreCase) && !text.Contains("ses_", StringComparison.Ordinal)
            && !text.Contains('/') && !text.Contains("invalid", StringComparison.Ordinal) && !text.Contains('\r'),
            "no id, title, directory, host, URL or model text reaches the file");
        Check(lines.All(line => OpenLogPrefix.IsMatch(line) && line.Contains(" v=9.8.7 ", StringComparison.Ordinal)
            && Regex.IsMatch(line, @"^\S+ v=\S+ (open|reconcile|grow|older|prefetch|bg-refresh)( [a-z_]+=[a-z0-9.]+)+$", RegexOptions.CultureInvariant)),
            "every line: UTC timestamp, version, event name, key=value pairs and nothing else");

        // Coalescing: a burst is one write, about a second later, without any flush.
        var burst = OpenLogPath("burst.log");
        var slow = new OpenCodeSessionOpenLog();
        slow.Configure(() => burst, "1.0.0");
        for (var i = 0; i < 50; i++) slow.WritePage(OpenCodeSessionPageKind.Older, "ses_a", new(i, 1, 1, 1, 1, 1, 1), null);
        Check(!File.Exists(burst), "a burst is queued, not written line by line");
        for (var i = 0; i < 100 && OpenLogLines(burst).Length < 50; i++) await Task.Delay(50);
        Check(OpenLogLines(burst).Length == 50 && OpenLogLines(burst)[49].Contains(" msgs=49 ", StringComparison.Ordinal), "the queued burst arrives in order by itself");

        // Size cap: the oldest half goes, whole lines stay, the newest line is always there.
        var capped = OpenLogPath("cap.log");
        var big = new OpenCodeSessionOpenLog();
        big.Configure(() => capped, "1.0.0");
        var written = 0;
        long largest = 0;
        for (var batch = 0; batch < 40; batch++)
        {
            for (var i = 0; i < 200; i++) big.WritePage(OpenCodeSessionPageKind.Older, "ses_a", new(written++, 1, 1, 1, 1, 1, 1), 1);
            await big.FlushAsync(TimeSpan.FromSeconds(5));
            largest = Math.Max(largest, new FileInfo(capped).Length);
        }
        var cappedLines = OpenLogLines(capped);
        Check(largest <= OpenCodeSessionOpenLog.MaxBytes && largest > OpenCodeSessionOpenLog.MaxBytes / 2,
            $"the file never passes {OpenCodeSessionOpenLog.MaxBytes} bytes (largest seen: {largest})");
        Check(cappedLines.All(line => OpenLogPrefix.IsMatch(line)) && cappedLines[^1].Contains(" msgs=" + (written - 1) + " ", StringComparison.Ordinal)
            && !cappedLines.Any(line => line.Contains(" msgs=0 ", StringComparison.Ordinal)) && cappedLines.Length > 500,
            "dropping the oldest half keeps whole lines and the newest ones");
        Check(OpenCodeSessionOpenLog.NewestLines("a\nbb\nccc\n"u8, 7).SequenceEqual("bb\nccc\n"u8) && OpenCodeSessionOpenLog.NewestLines("a\nbb\nccc\n"u8, 6).SequenceEqual("ccc\n"u8)
            && OpenCodeSessionOpenLog.NewestLines("a\nbb\nccc\n"u8, 3).IsEmpty && OpenCodeSessionOpenLog.NewestLines("a\nbb\n"u8, 99).SequenceEqual("a\nbb\n"u8),
            "the kept tail starts at a line boundary");

        // I/O failure: a path that cannot be a file is swallowed, and a throwing resolver too.
        var blocked = OpenLogPath("blocked.log");
        Directory.CreateDirectory(blocked); // A directory sits where the file should be.
        var failing = new OpenCodeSessionOpenLog();
        failing.Configure(() => blocked, "1.0.0");
        failing.WritePage(OpenCodeSessionPageKind.Older, "ses_a", default, null);
        await failing.FlushAsync(TimeSpan.FromSeconds(5));
        failing.Configure(() => throw new InvalidOperationException("resolver"), "1.0.0");
        failing.WritePage(OpenCodeSessionPageKind.Older, "ses_a", default, null);
        await failing.FlushAsync(TimeSpan.FromSeconds(5));
        Check(Directory.Exists(blocked), "an unwritable target or a failing path resolver costs the lines, never an exception");
    }

    private static async Task SessionOpenLogPageHooks()
    {
        var path = OpenLogPath("page.log");
        OpenCodeSessionOpenLog.Shared.Configure(() => path, "1.0.0");
        try
        {
            var backend = new BindingBackend(); using var client = backend.Client(); var page = new OpenCodePage(); page.TestActivate("ses_seed", client);
            backend.Rows["ses_A"] = Enumerable.Range(1, 140).Reverse().Select(i => Live("prose " + i) with { Id = "msg_a" + i }).ToList();
            backend.Paged.Add("ses_A");
            await page.TestSwitchAsync("ses_A", "/A");
            await page.TestSwitchAsync("ses_B", "/B");
            await page.TestSwitchAsync("ses_A", "/A");
            await page.TestLoadOlderAsync();
            await page.TestLatestAsync();
            await OpenCodeSessionOpenLog.Shared.FlushAsync(TimeSpan.FromSeconds(5));
            var lines = OpenLogLines(path).Select(line => line[(line.IndexOf(" v=1.0.0 ", StringComparison.Ordinal) + 9)..]).ToArray();
            Console.WriteLine("CONTROLLED session-open record: " + string.Join(" | ", lines));
            const string request = @" bytes=[1-9]\d* headers_ms=\d+ body_ms=\d+ parse_ms=\d+ queue_ms=\d+ accept_ms=\d+ apply_ms=\d+";
            var tag = Regex.Match(lines.Length > 0 ? lines[0] : "", @" tag=(s[1-9]\d*) ").Groups[1].Value;
            Check(tag.Length > 1 && lines.Length == 7 && Regex.IsMatch(lines[0], @"^open kind=cold tag=s\d+ tabs=0 kept=0 kept_mib=0\.0 msgs=30" + request + @" frame_ms=\d+ view=miss$")
                && Regex.IsMatch(lines[2], @"^open kind=cold tag=s\d+ tabs=0 kept=1 kept_mib=0\.\d msgs=1 bytes=[1-9]\d* ")
                && !lines[2].Contains(" tag=" + tag + " ", StringComparison.Ordinal),
                "a cold open is one line with its request, written at its first frame");
            Check(Regex.IsMatch(lines[1], @"^grow tag=" + tag + " msgs=100" + request + "$"),
                "the older page that follows the first frame is a grow line with its request and apply time");
            Check(Regex.IsMatch(lines[3], @"^open kind=warm tag=" + tag + @" tabs=0 kept=1 kept_mib=0\.\d msgs=130 apply_ms=\d+ frame_ms=\d+ view=miss$"),
                "a return from memory is a warm line for the same ordinal, without request fields");
            Check(Regex.IsMatch(lines[4], @"^reconcile result=connected tag=" + tag + " msgs=100" + request + "$"),
                "the refresh that meets the kept rows is a reconcile line with its request");
            Check(Regex.IsMatch(lines[5], @"^older tag=" + tag + " msgs=10" + request + "$"),
                "an older page by scrolling is one line with the request and its apply time");
            Check(Regex.IsMatch(lines[6], @"^refresh-summary count=1 mean_bytes=[1-9]\d* mean_ms=\d+ max_ms=\d+$"),
                "an ordinary refresh only feeds the summary; the refresh that follows a warm open is not counted as ordinary");
            Check(!File.ReadAllText(path).Contains("ses_", StringComparison.Ordinal) && !File.ReadAllText(path).Contains("prose", StringComparison.Ordinal)
                && !File.ReadAllText(path).Contains("at130", StringComparison.Ordinal),
                "the page hooks pass no id, cursor or text into the record");
        }
        finally { OpenCodeSessionOpenLog.Shared.Configure(null, null); }
    }
}
