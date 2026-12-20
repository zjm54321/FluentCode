using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FluentCode.Services.Background;
using FluentCode.Services.OpenCode;

internal static class UiThreadFreezeWatchdogTests
{
    internal static void Run()
    {
        var checks = 0;
        void Check(bool value, string label) { if (!value) throw new InvalidOperationException(label); checks++; }
        long now = 0;
        var visible = true;
        var probes = new Queue<Action>();
        var entries = new List<(OpenCodeRuntimeLog.Event Kind, int Duration, int Depth)>();
        using var watchdog = new UiThreadFreezeWatchdog(callback => { probes.Enqueue(callback); return true; },
            () => visible, () => 257, (kind, duration, depth) => entries.Add((kind, duration, depth)), () => now, useTimer: false);
        watchdog.Check();
        Check(probes.Count == 0, "paused core sends no probes");
        watchdog.SetPaused(false);
        for (var i = 0; i < 10; i++) { now += 1000; watchdog.Check(); probes.Dequeue()(); }
        Check(entries.Count == 0, "responsive UI logs no freeze");
        now += 1000; watchdog.Check();
        now += 10_000; watchdog.Check();
        Check(entries.Count == 0 && probes.Count == 1, "a timer gap at the suspend threshold drops the in-flight probe without a freeze");
        now += 1000; watchdog.Check();
        Check(probes.Count == 2, "after a timer gap the next check posts a fresh probe");
        probes.Dequeue()();
        Check(entries.Count == 0, "late acknowledgement of the pre-suspend probe logs no recovery");
        now += 1000; watchdog.Check();
        Check(entries.Count == 0 && probes.Count == 1, "one in-flight probe and exact threshold");
        now += 1000; watchdog.Check(); watchdog.Check();
        Check(entries.Count == 1 && entries[0] == (OpenCodeRuntimeLog.Event.UiFreeze, 2000, 257), "one numeric freeze record at threshold");
        now += 999; probes.Dequeue()();
        Check(entries.Count == 2 && entries[1] == (OpenCodeRuntimeLog.Event.UiRecovered, 2999, 257), "fresh probe still logs a real UI freeze and recovery while background checks run");
        now += 1000; watchdog.Check();
        for (var i = 0; i < 31; i++) { now += 1000; watchdog.Check(); }
        Check(entries.Count == 6 && entries.Skip(2).Select(entry => entry.Duration).SequenceEqual(new[] { 2000, 5000, 15000, 30000 }),
            "long UI-only stalls have bounded escalation, not per-tick spam");
        now += 10_001; probes.Dequeue()();
        Check(entries.Count == 6, "an acknowledgement arriving before the first post-gap timer tick does not log a false recovery");
        watchdog.Check();
        visible = false; watchdog.SetPaused(true);
        var oldProbe = probes.Dequeue();
        now += 100000; watchdog.Check(); oldProbe();
        Check(probes.Count == 0 && entries.Count == 6, "hidden window sends no probes or false recovery");
        visible = true; watchdog.SetPaused(false); watchdog.Check();
        oldProbe = probes.Dequeue(); watchdog.Dispose();
        now += 100000; watchdog.Check(); oldProbe();
        Check(probes.Count == 0 && entries.Count == 6, "dispose retires timer and late acknowledgements");

        // Exercise the actual disk formatter: the API has no text/identity payload for freeze records.
        var path = Path.Combine(Path.GetTempPath(), "freeze-log-" + Guid.NewGuid().ToString("N"), "runtime.log");
        var log = new OpenCodeRuntimeLog();
        log.Configure(() => path);
        log.Write(OpenCodeRuntimeLog.Source.Ui, OpenCodeRuntimeLog.Event.UiFreeze, durationMs: 2000, queueDepth: 257);
        log.Write(OpenCodeRuntimeLog.Source.Ui, OpenCodeRuntimeLog.Event.UiRecovered, durationMs: 2999, queueDepth: 0);
        log.FlushAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        var lines = File.ReadAllLines(path);
        Check(lines.Length == 2 && lines[0].Contains("message=UiFreeze durationMs=2000 queueDepth=257")
            && lines[1].Contains("message=UiRecovered durationMs=2999 queueDepth=0"), "actual runtime log writes only fixed labels and numbers");
        foreach (var line in lines)
        {
            var fields = line.Split(' ');
            Check(fields.Length == 6 && DateTimeOffset.TryParse(fields[0], out _)
                && fields[2] == "source=Ui", "freeze/recovery records contain no session, title, path, prompt, or secret field");
        }
        Console.WriteLine($"PASS UI freeze watchdog: {checks} assertions; deterministic clock, no sleeps, real runtime log formatter.");
    }
}
