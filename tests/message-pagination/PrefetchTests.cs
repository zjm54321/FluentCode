using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using FluentCode.Pages;
using FluentCode.Services.OpenCode;

// Newest pages read in the background for tab sessions that are not on screen, and the refresh of a kept
// session whose run ended: which requests are sent, in which order, what is kept, and that nothing else
// changes. Invented neutral ids only.
internal static partial class Program
{
    private static (BindingBackend Backend, OpenCodePage Page, OpenCodeClient Client) PrefetchFixture(params string[] tabs)
    {
        var backend = new BindingBackend(); var client = backend.Client(); var page = new OpenCodePage(); page.TestActivate("ses_seed", client);
        foreach (var id in tabs) { page.TestTab(id); backend.Rows[id] = KeptRows(1, 3); }
        return (backend, page, client);
    }

    private static (int Acks, int Executions, int Applied, int Notices, string Rows) PrefetchPublished(OpenCodePage page)
        => (page.AckPublications, page.ExecutionEvents.Count + page.ExecutionPublications, page.TestAppliedCount, page.Notices.Count, KeptIds(page));

    private static void PrefetchRun(OpenCodePage page, OpenCodePage.StreamBoundary stream, string id, params string[] events)
    {
        foreach (var type in events) page.TestReceive(stream, Wire("session." + type, "{\"sessionID\":\"" + id + "\"}"));
    }

    private static async Task PrefetchTabs()
    {
        var tabs = new[] { "ses_T1", "ses_T2", "ses_T3", "ses_T4", "ses_T5" };
        var (backend, page, client) = PrefetchFixture(tabs); using var owned = client;
        await page.TestSwitchAsync("ses_T3", "/T3");
        Check(page.TestCachedBindings == 0 && backend.Sent() == "state ses_T3 page ses_T3", "fixture: only the session on screen has been read");
        var before = PrefetchPublished(page); var sent = backend.Log.Count;
        page.TestPrefetchTabs = true;
        page.TestQueuePrefetch(); await page.TestGrownAsync();
        Check(backend.Sent(sent) == "state ses_T2 page ses_T2 state ses_T4 page ses_T4 state ses_T1 page ses_T1 state ses_T5 page ses_T5",
            "the neighbours of the selected tab are read first, then the rest in tab order: one state read and one message read each");
        Check(tabs.Where(id => id != "ses_T3").All(id => page.TestKeptKind(id) == "tail" && backend.Asked(id) == "30" && page.TestKeptIds(id) == "m1,m2,m3"),
            "each tab is kept as its newest page, asked for with the first page size");
        Check(PrefetchPublished(page) == before && page.TestEmptyText == "" && !page.TestPreview,
            "nothing is published: view acknowledgements, execution state, applies, notices and the rows on screen are unchanged");
        page.TestQueuePrefetch(); await page.TestGrownAsync();
        Check(backend.Log.Count == sent + 8, "a tab that was read is not read again by a later trigger");

        // A prefetched window behaves as a kept newest page: shown at once, then joined or replaced by its refresh.
        backend.Rows["ses_T2"] = KeptRows(1, 5);
        var state = backend.Hold("ses_T2", false); var messages = backend.Hold("ses_T2", true); var back = page.TestSwitchAsync("ses_T2", "/T2");
        Check(KeptIds(page) == "m1,m2,m3" && page.TestPreview && page.TestEmptyText == "", "a prefetched tab is on screen before any answer");
        state.Result.SetResult(backend.State("ses_T2")); messages.Result.SetResult(backend.Messages("ses_T2")); await back;
        Check(KeptIds(page) == "m1,m2,m3,m4,m5" && !page.TestHistoryGap && backend.Asked("ses_T2") == "30 30", "a refresh that continues the prefetched rows joins them");
        backend.Rows["ses_T4"] = KeptRows(20, 22);
        await page.TestSwitchAsync("ses_T4", "/T4");
        Check(KeptIds(page) == "m20,m21,m22" && !page.TestHistoryGap && page.TestHistoryComplete && page.TestKeptKind("ses_T3") == "full",
            "a refresh that does not continue them replaces them: no hole, no gap mark, chain from the response");
    }

    private static async Task PrefetchYieldsToSwitch()
    {
        {
            var (backend, page, client) = PrefetchFixture("ses_T1", "ses_T2", "ses_T3", "ses_T4", "ses_T5"); using var owned = client;
            page.TestPrefetchTabs = true;
            var state2 = backend.Hold("ses_T2", false); var page2 = backend.Hold("ses_T2", true);
            await page.TestSwitchOnlyAsync("ses_T3", "/T3"); await page2.Started.Task;
            Check(backend.Sent() == "state ses_T3 page ses_T3 state ses_T2 page ses_T2" && page.TestPrefetchBusy,
                "after the first frame of the session on screen the first neighbour is read, and only that one");
            var state5 = backend.Hold("ses_T5", false); var to5 = page.TestSwitchOnlyAsync("ses_T5", "/T5");
            state2.Result.SetResult(backend.State("ses_T2")); page2.Result.SetResult(backend.Messages("ses_T2"));
            await KeptUntil(() => page.TestKeptKind("ses_T2") == "tail"); await Task.Delay(60);
            Check(page.TestKeptKind("ses_T2") == "tail" && !backend.Sent().Contains("ses_T4", StringComparison.Ordinal) && page.TestPrefetchBusy,
                "a read in flight finishes during a switch, and the next one waits until the switch has painted");
            state5.Result.SetResult(backend.State("ses_T5")); await to5; await page.TestGrownAsync();
            Check(backend.Sent().EndsWith(" state ses_T4 page ses_T4 state ses_T1 page ses_T1", StringComparison.Ordinal) && backend.Asked("ses_T5") == "30"
                && page.TestKeptKind("ses_T4") == "tail" && page.TestKeptKind("ses_T1") == "tail" && page.TestKeptKind("ses_T3") == "full",
                "the queue resumes after that first frame; the session opened meanwhile is not read in the background");
        }
        {
            // The session is opened while its background read is in flight: the read is dropped.
            var (backend, page, client) = PrefetchFixture("ses_T1", "ses_T2"); using var owned = client;
            page.TestPrefetchTabs = true;
            var state2 = backend.Hold("ses_T2", false); var page2 = backend.Hold("ses_T2", true);
            await page.TestSwitchOnlyAsync("ses_T1", "/T1"); await page2.Started.Task;
            backend.Rows["ses_T2"] = KeptRows(1, 4);
            await page.TestSwitchOnlyAsync("ses_T2", "/T2"); await page.TestSwitchOnlyAsync("ses_T1", "/T1");
            state2.Result.SetResult(backend.State("ses_T2")); page2.Result.SetResult(Json(new { data = KeptRows(1, 3), cursor = new { next = (string?)null } }));
            await page.TestGrownAsync();
            Check(page.TestKeptIds("ses_T2") == "m1,m2,m3,m4" && page.TestKeptKind("ses_T2") == "full",
                "rows read before the session was opened cannot overwrite the window the visit left");
        }
    }

    private static async Task PrefetchSkips()
    {
        {
            var (backend, page, client) = PrefetchFixture("ses_T1", "ses_R", "ses_F", "ses_E"); using var owned = client;
            backend.Rows["ses_R"] = KeptRows(1, 3).Select(message => message with { Id = "msg_r" + message.Id![1..] }).ToList();
            backend.Boundaries["ses_R"] = "msg_r2";
            backend.Rows["ses_E"] = new();
            var failing = backend.Hold("ses_F", true);
            page.TestPrefetchTabs = true;
            await page.TestSwitchOnlyAsync("ses_T1", "/T1"); await failing.Started.Task;
            failing.Result.SetException(new HttpRequestException("offline fixture")); await page.TestGrownAsync();
            Check(backend.Sent() == "state ses_T1 page ses_T1 state ses_R page ses_R state ses_F page ses_F state ses_E page ses_E"
                && page.TestCachedBindings == 0 && page.Notices.Count == 0,
                "a session with a staged revert, a failed read and an empty session leave no window and show nothing");
            var sent = backend.Log.Count;
            page.TestQueuePrefetch(); await page.TestGrownAsync();
            Check(backend.Sent(sent) == "state ses_F page ses_F" && page.TestKeptKind("ses_F") == "tail", "only the failed read is tried again by the next trigger");
        }
        {
            var (backend, page, client) = PrefetchFixture("ses_T1", "ses_T2", "ses_T3"); using var owned = client;
            page.TestPrefetchTabs = true;
            var state2 = backend.Hold("ses_T2", false);
            await page.TestSwitchOnlyAsync("ses_T1", "/T1"); await state2.Started.Task;
            page.TestReplaceSource();
            state2.Result.SetResult(backend.State("ses_T2")); await page.TestGrownAsync();
            Check(page.TestKeptKind("ses_T2") is null && !backend.Sent().Contains("ses_T3", StringComparison.Ordinal) && !page.TestPrefetchBusy,
                "a read that returns to another source is dropped, and what was queued with it");
        }
        {
            // Three other sessions hold 33 MiB; of the tabs (10 MiB, 10 MiB, small) only the first still fits in 48 MiB.
            var (backend, page, client) = PrefetchFixture("ses_T1", "ses_T2", "ses_T3", "ses_T4"); using var owned = client;
            foreach (var id in new[] { "ses_N1", "ses_N2", "ses_N3" })
            {
                backend.Rows[id] = new() { Live(new string('x', 11 * KeptMiB / 2)) with { Id = "m1" } };
                await page.TestSwitchAsync(id, "/" + id[4..]);
            }
            backend.Rows["ses_T2"] = new() { Live(new string('x', 5 * KeptMiB)) with { Id = "m1" } };
            backend.Rows["ses_T3"] = new() { Live(new string('x', 5 * KeptMiB)) with { Id = "m1" } };
            page.TestPrefetchTabs = true;
            await page.TestSwitchAsync("ses_T1", "/T1");
            Check(page.TestKeptKind("ses_T2") == "tail" && page.TestKeptKind("ses_T3") is null && backend.Asked("ses_T4") == ""
                && new[] { "ses_N1", "ses_N2", "ses_N3" }.All(id => page.TestKeptKind(id) == "full") && page.TestCachedBytes <= 48L * KeptMiB,
                "a prefetched page is kept only while it fits; the first that does not fit ends the round, and no window that was shown gives way");
        }
    }

    private static async Task PrefetchSettledSession()
    {
        var path = OpenLogPath("prefetch.log");
        OpenCodeSessionOpenLog.Shared.Configure(() => path, "1.0.0");
        try
        {
            var (backend, page, client) = PrefetchFixture("ses_T1", "ses_T2"); using var owned = client;
            backend.Rows["ses_N"] = KeptRows(4, 6); backend.Cursors["ses_N"] = "older"; backend.OlderRows["ses_N"] = KeptRows(1, 3);
            await page.TestSwitchAsync("ses_N", "/N");
            page.TestPrefetchTabs = true;
            await page.TestSwitchAsync("ses_T1", "/T1");
            Check(page.TestKeptKind("ses_T2") == "tail" && page.TestKeptIds("ses_N") == "m1,m2,m3,m4,m5,m6" && page.TestKeptKind("ses_N") == "full",
                "fixture: a prefetched tab and a visited session with an older block");
            var stream = page.TestBeginLiveEvents();
            var before = PrefetchPublished(page); var sent = backend.Log.Count;

            backend.Rows["ses_T2"] = KeptRows(1, 4);
            PrefetchRun(page, stream, "ses_T2", "execution.started", "execution.succeeded", "idle"); await page.TestGrownAsync();
            Check(backend.Sent(sent) == "state ses_T2 page ses_T2" && page.TestKeptIds("ses_T2") == "m1,m2,m3,m4" && page.TestKeptKind("ses_T2") == "tail",
                "a tab whose run ended is read once, however many terminal events the run sends");
            backend.Rows["ses_N"] = KeptRows(5, 8);
            PrefetchRun(page, stream, "ses_N", "execution.started", "execution.failed"); await page.TestGrownAsync();
            Check(page.TestKeptIds("ses_N") == "m1,m2,m3,m4,m5,m6,m7,m8" && page.TestKeptKind("ses_N") == "full",
                "a kept whole window whose rows the new page continues keeps them and takes the page");
            backend.Rows["ses_N"] = KeptRows(20, 21);
            PrefetchRun(page, stream, "ses_N", "execution.started", "execution.interrupted"); await page.TestGrownAsync();
            Check(page.TestKeptIds("ses_N") == "m20,m21" && page.TestKeptKind("ses_N") == "tail", "a page that does not continue them replaces the window: never old rows above a hole");
            sent = backend.Log.Count;
            PrefetchRun(page, stream, "ses_X", "execution.started", "execution.succeeded"); await page.TestGrownAsync();
            Check(backend.Log.Count == sent, "a session that is neither a tab nor kept is not read");
            Check(PrefetchPublished(page) == before, "background refreshes publish nothing and leave the session on screen alone");
            backend.Boundaries["ses_T2"] = "msg_x1";
            PrefetchRun(page, stream, "ses_T2", "execution.started", "idle"); await page.TestGrownAsync();
            Check(page.TestKeptKind("ses_T2") is null, "a revert staged meanwhile removes the kept window instead of refreshing it");

            await OpenCodeSessionOpenLog.Shared.FlushAsync(TimeSpan.FromSeconds(5));
            var lines = OpenLogLines(path).Select(line => line[(line.IndexOf(" v=1.0.0 ", StringComparison.Ordinal) + 9)..]).ToArray();
            Console.WriteLine("CONTROLLED prefetch record: " + string.Join(" | ", lines));
            const string request = @" bytes=[1-9]\d* headers_ms=\d+ body_ms=\d+ parse_ms=\d+ queue_ms=\d+ accept_ms=\d+$";
            Check(lines.Count(line => Regex.IsMatch(line, @"^prefetch tag=s\d+ msgs=3" + request)) == 1
                && lines.Count(line => Regex.IsMatch(line, @"^bg-refresh tag=s\d+ msgs=\d+" + request)) == 4,
                "a prefetch and each background refresh write one line with their request and no apply time");
        }
        finally { OpenCodeSessionOpenLog.Shared.Configure(null, null); }
    }

    private static async Task PrefetchLargeTail()
    {
        var (backend, page, client) = PrefetchFixture("ses_T1", "ses_T2"); using var owned = client;
        backend.Rows["ses_T2"] = Enumerable.Range(0, 30).Select(i => Live(new string('x', 350000))
            with { Id = "m" + (i + 1), Time = new() { Created = i + 1 } }).Reverse().ToList();
        page.TestPrefetchTabs = true;
        await page.TestSwitchAsync("ses_T1", "/T1");
        var ids = page.TestKeptIds("ses_T2");
        Check(page.TestKeptKind("ses_T2") == "tail" && ids.EndsWith("m30", StringComparison.Ordinal)
            && ids.Split(',').Length is > 0 and < 30 && page.TestCachedBytes <= 48L * KeptMiB,
            "large prefetched page keeps a bounded newest contiguous tail instead of rejecting the tab");
        var stream = page.TestBeginLiveEvents();
        for (var i = 0; i < 13; i++)
        {
            PrefetchRun(page, stream, "ses_T2", "execution.started", "execution.succeeded", "idle");
            await page.TestGrownAsync();
            Check(page.TestKeptKind("ses_T2") == "tail" && page.TestKeptIds("ses_T2") == ids
                && page.TestCachedBytes <= 48L * KeptMiB, "large-tail background refresh remains cached " + i);
        }
        var held = backend.Hold("ses_T2", false);
        var returning = page.TestSwitchAsync("ses_T2", "/T2");
        Check(page.TestPreview && page.TestEmptyText == "", "large-tail tab still opens immediately from cache after thirteen refreshes");
        held.Result.SetResult(backend.State("ses_T2")); await returning;
    }
}
