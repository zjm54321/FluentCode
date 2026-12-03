using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentCode.Pages;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;

// The small first page of a session and the older page that follows its first frame: what is requested, in
// which order, and that later pages join without a hole, a lost row or a doubled row. Invented neutral ids only.
internal static partial class Program
{
    private static string FirstRange(OpenCodePage page)
    {
        var ids = page.TestRetainedRows.Select(message => int.Parse(message.Id![1..])).ToList();
        return ids.Count == 0 ? "none" : ids.Zip(ids.Skip(1)).All(pair => pair.Second == pair.First + 1) ? ids[0] + ".." + ids[^1] : "broken:" + string.Join(",", ids);
    }

    private static (BindingBackend Backend, OpenCodePage Page, OpenCodeClient Client) FirstFixture(string id, int rows, int size = 0)
    {
        var backend = new BindingBackend(); var client = backend.Client(); var page = new OpenCodePage(); page.TestActivate("ses_seed", client);
        backend.Rows[id] = KeptRows(1, rows, size); backend.Paged.Add(id);
        return (backend, page, client);
    }

    private static async Task FirstPageColdOpen()
    {
        {
            var (backend, page, client) = FirstFixture("ses_A", 250); using var owned = client;
            var first = backend.Hold("ses_A", true); var grow = backend.Hold("ses_A", true);
            var open = page.TestSwitchOnlyAsync("ses_A", "/A"); await first.Started.Task;
            Check(backend.Asked("ses_A") == "30" && backend.StateCount["ses_A"] == 1 && page.TestRetainedRows.Count == 0,
                "a cold open sends one state read and one request for the newest 30 messages");
            first.Result.SetResult(backend.Messages("ses_A", 30)); await open;
            Check(FirstRange(page) == "221..250" && page.TestLastApplied().Count == 30 && page.TestEmptyText == "" && !page.TestHistoryComplete,
                "the page is on screen from that one answer");
            Check(backend.Asked("ses_A") == "30 at30/100" && grow.Started.Task.IsCompleted && page.TestAnchors == 0,
                "after the first frame exactly one older page is requested with the cursor of the first answer");
            page.TestFollowBottom(true);
            grow.Result.SetResult(backend.Messages("ses_A", 100, "at30")); await page.TestGrownAsync();
            Check(FirstRange(page) == "121..250" && page.TestLastApplied().Count == 130 && page.TestNextCursor == "at130" && page.TestAnchors == 0,
                "the older page goes in above; a view that follows the bottom keeps following it (no reading anchor is set)");
            await page.TestLatestAsync();
            Check(backend.Asked("ses_A") == "30 at30/100 100" && FirstRange(page) == "121..250" && !page.TestHistoryGap && page.TestNextCursor == "at130",
                "the next refresh asks for 100 and joins by overlap: no gap, no row lost or doubled, cursor chain untouched");
            await page.TestLoadOlderAsync();
            Check(backend.Asked("ses_A").EndsWith(" 100 at130/100", StringComparison.Ordinal) && FirstRange(page) == "21..250",
                "scrolling up continues the chain where the older page left it");
            backend.Rows["ses_A"] = KeptRows(1, 253);
            await page.TestLatestAsync();
            Check(FirstRange(page) == "21..253" && !page.TestHistoryGap, "new rows are appended to the same loaded history");
        }
        {
            var (backend, page, client) = FirstFixture("ses_B", 250); using var owned = client;
            var first = backend.Hold("ses_B", true); var grow = backend.Hold("ses_B", true);
            var open = page.TestSwitchOnlyAsync("ses_B", "/B"); await first.Started.Task;
            first.Result.SetResult(backend.Messages("ses_B", 30)); await open;
            page.TestFollowBottom(false); // Explicit reader scroll after the bottom-first cold open.
            grow.Result.SetResult(backend.Messages("ses_B", 100, "at30")); await page.TestGrownAsync();
            Check(FirstRange(page) == "121..250" && page.TestAnchors == 1,
                "a reader who is not at the bottom keeps the row at the top of the viewport when the older page goes in");
        }
        {
            var (backend, page, client) = FirstFixture("ses_C", 12); using var owned = client;
            await page.TestSwitchAsync("ses_C", "/C");
            Check(backend.Asked("ses_C") == "30" && FirstRange(page) == "1..12" && page.TestHistoryComplete && page.TestNextCursor is null,
                "a session shorter than the first page is complete after one request; no older page is asked for");
        }
        {
            var (backend, page, client) = FirstFixture("ses_D", 250); using var owned = client;
            await page.TestSwitchAsync("ses_D", "/D");
            page.TestBeginSend(7); page.TestEndSend(7, reset: true);
            Check(page.TestRetainedRows.Count == 0, "fixture: an accepted send resets the loaded history");
            await page.TestLatestAsync(); await page.TestGrownAsync();
            Check(backend.Asked("ses_D") == "30 at30/100 100" && FirstRange(page) == "151..250",
                "the refresh after a history reset keeps today's depth of 100; only the refresh of a switch is small");
        }
    }

    private static async Task FirstPageExecutionBaseline()
    {
        OpenCodeMessage Idle(int number) => new() { Id = "m" + number, Type = OpenCodeMessageTypes.Idle, Outcome = OpenCodeSessionOutcomes.Succeeded };
        List<OpenCodeMessage> Rows(int to, params int[] idles) => KeptRows(1, to).Select(message => idles.Contains(int.Parse(message.Id![1..])) ? Idle(int.Parse(message.Id![1..])) : message).ToList();
        {
            // The running turn is longer than the first page: the last finished run (m200) is only in the older page.
            var (backend, page, client) = FirstFixture("ses_A", 250); using var owned = client;
            backend.Rows["ses_A"] = Rows(250, 200);
            var first = backend.Hold("ses_A", true); var grow = backend.Hold("ses_A", true);
            var open = page.TestSwitchOnlyAsync("ses_A", "/A"); await first.Started.Task;
            first.Result.SetResult(backend.Messages("ses_A", 30)); await open;
            Check(page.ExecutionPublications == 0 && page.ExecutionEvents.Count == 0, "a first page without a finished run records no baseline");
            grow.Result.SetResult(backend.Messages("ses_A", 100, "at30")); await page.TestGrownAsync();
            Check(page.ExecutionPublications == 1 && page.ExecutionEvents.Count == 0, "the older page supplies the baseline and reports nothing");
            backend.Rows["ses_A"] = Rows(251, 200, 251);
            await page.TestLatestAsync();
            Check(page.ExecutionEvents.Count == 1 && page.ExecutionEvents[0].MessageId == "m251" && page.ExecutionEvents[0].State == OpenCodeExecutionState.Completed,
                "so the end of the running turn is reported, as it was with a first page of 100");
        }
        {
            // A baseline taken from the first page is not replaced by an older run.
            var (backend, page, client) = FirstFixture("ses_B", 250); using var owned = client;
            backend.Rows["ses_B"] = Rows(250, 200, 240);
            await page.TestSwitchAsync("ses_B", "/B");
            Check(FirstRange(page) == "121..250" && page.ExecutionPublications == 1 && page.ExecutionEvents.Count == 0,
                "fixture: the first page holds a finished run, and the older page with an earlier one has been merged");
            backend.Rows["ses_B"] = Rows(251, 200, 240, 251);
            await page.TestLatestAsync();
            Check(page.ExecutionEvents.Count == 1 && page.ExecutionEvents[0].MessageId == "m251", "a finished run in the first page stays the baseline; the next one is reported once");
        }
        {
            // A working session without a baseline reports the first finished run it sees. The run in the older page
            // is history, so the older page must leave such a session alone: no completion, and it stays working.
            var (backend, page, client) = FirstFixture("ses_C", 250); using var owned = client;
            backend.Rows["ses_C"] = Rows(250, 200);
            var first = backend.Hold("ses_C", true); var grow = backend.Hold("ses_C", true);
            var open = page.TestSwitchOnlyAsync("ses_C", "/C"); await first.Started.Task;
            first.Result.SetResult(backend.Messages("ses_C", 30)); await open;
            page.TestAcceptedWorking("prompt_c"); // Marks the selected session, ses_C.
            var events = page.ExecutionEvents.Count;
            grow.Result.SetResult(backend.Messages("ses_C", 100, "at30")); await page.TestGrownAsync();
            Check(FirstRange(page) == "121..250" && page.ExecutionEvents.Count == events && page.ExecutionPublications == 0 && page.TestWorking,
                "for a working session the older page neither reports nor records the earlier run");
            backend.Rows["ses_C"] = Rows(251, 200, 251);
            await page.TestLatestAsync();
            Check(page.ExecutionEvents.Count == events + 1 && page.ExecutionEvents[^1].MessageId == "m251"
                && page.ExecutionEvents[^1].State == OpenCodeExecutionState.Completed && !page.TestWorking,
                "and the end of its own run is the one completion that is reported");
        }
    }

    private static async Task FirstPageRefreshBeforeOlderPage()
    {
        foreach (var following in new[] { false, true })
        {
            var (backend, page, client) = FirstFixture("ses_A", 250); using var owned = client;
            var first = backend.Hold("ses_A", true); var grow = backend.Hold("ses_A", true);
            var open = page.TestSwitchOnlyAsync("ses_A", "/A"); await first.Started.Task;
            first.Result.SetResult(backend.Messages("ses_A", 30)); await open;
            page.TestFollowBottom(following);
            await page.TestLatestAsync();
            Check(backend.Asked("ses_A") == "30 at30/100 100" && FirstRange(page) == "151..250" && !page.TestHistoryGap && page.TestNextCursor == "at100",
                "a refresh of 100 that arrives before the older page holds the whole loaded page with rows above: it joins, no gap");
            Check(page.TestAnchors == (following ? 0 : 1),
                following ? "rows inserted above leave a view that follows the bottom alone" : "rows inserted above keep the reader's top row (the older-page anchor)");
            grow.Result.SetResult(backend.Messages("ses_A", 100, "at30")); await page.TestGrownAsync();
            Check(FirstRange(page) == "121..250" && page.TestNextCursor == "at100" && page.Notices.Count == 0,
                "the late older page adds only the rows that are still missing and does not move the newer cursor");
            await page.TestLoadOlderAsync();
            Check(backend.Asked("ses_A") == "30 at30/100 100 at100/100" && FirstRange(page) == "51..250" && !page.TestHistoryGap,
                "the next older page overlaps what is loaded and is joined without a doubled row");
        }
        {
            // The older page fails: the next refresh of 100 still deepens the history, by the same rule.
            var (backend, page, client) = FirstFixture("ses_F", 250); using var owned = client;
            var first = backend.Hold("ses_F", true); var grow = backend.Hold("ses_F", true);
            var open = page.TestSwitchOnlyAsync("ses_F", "/F"); await first.Started.Task;
            first.Result.SetResult(backend.Messages("ses_F", 30)); await open;
            grow.Result.SetException(new System.Net.Http.HttpRequestException("offline fixture")); await page.TestGrownAsync();
            Check(FirstRange(page) == "221..250" && page.TestNextCursor == "at30", "a failed older page leaves the first page and its cursor as they were");
            await page.TestLatestAsync();
            Check(FirstRange(page) == "151..250" && !page.TestHistoryGap && page.TestNextCursor == "at100", "the following refresh joins from above");
        }
    }

    private static async Task FirstPageKeptWindows()
    {
        {
            var (backend, page, client) = FirstFixture("ses_A", 250); using var owned = client;
            await page.TestSwitchAsync("ses_A", "/A"); await page.TestSwitchAsync("ses_B", "/B");
            Check(page.TestKeptKind("ses_A") == "full" && page.TestCachedRows == 130, "fixture: first page and older page are kept as one whole window");
            backend.Rows["ses_A"] = KeptRows(1, 262);
            var state = backend.Hold("ses_A", false); var back = page.TestSwitchAsync("ses_A", "/A");
            Check(FirstRange(page) == "121..250" && page.TestPreview, "a kept whole window is on screen before any answer");
            state.Result.SetResult(backend.State("ses_A")); await back;
            Check(backend.Asked("ses_A") == "30 at30/100 100" && FirstRange(page) == "121..262" && !page.TestHistoryGap && page.TestNextCursor == "at130",
                "its refresh asks for 100 as before, joins, and no further older page is requested");
        }
        {
            // 45 rows of about 0.3 MiB estimate each: above 12 MiB as a whole, so only the newest page is kept.
            var (backend, page, client) = FirstFixture("ses_T", 45, 3 * KeptMiB / 20); using var owned = client;
            await page.TestSwitchAsync("ses_T", "/T");
            Check(FirstRange(page) == "1..45" && backend.Asked("ses_T") == "30 at30/100", "fixture: 45 large rows are loaded by first page and older page");
            await page.TestSwitchAsync("ses_B", "/B");
            Check(page.TestKeptKind("ses_T") == "tail" && page.TestCachedRows == 30, "fixture: kept as its newest page");
            backend.Rows["ses_T"] = KeptRows(1, 45, 3 * KeptMiB / 20).Prepend(Live("new") with { Id = "m46" }).ToList();
            var state = backend.Hold("ses_T", false); var messages = backend.Hold("ses_T", true); var back = page.TestSwitchAsync("ses_T", "/T");
            Check(FirstRange(page) == "16..45" && page.TestPreview, "a kept newest page is on screen before any answer");
            await messages.Started.Task;
            Check(backend.Asked("ses_T") == "30 at30/100 30", "its refresh asks for the first page size");
            state.Result.SetResult(backend.State("ses_T")); messages.Result.SetResult(backend.Messages("ses_T", 30)); await back;
            Check(backend.Asked("ses_T") == "30 at30/100 30 at30/100" && FirstRange(page) == "1..46" && !page.TestHistoryGap && page.TestHistoryComplete,
                "then the older page follows, as on a cold open, and the rows join");
        }
    }

    private static async Task FirstPageRecord()
    {
        var path = OpenLogPath("first-page.log");
        OpenCodeSessionOpenLog.Shared.Configure(() => path, "1.0.0");
        try
        {
            var (backend, page, client) = FirstFixture("ses_A", 250); using var owned = client;
            await page.TestSwitchAsync("ses_A", "/A");
            await OpenCodeSessionOpenLog.Shared.FlushAsync(TimeSpan.FromSeconds(5));
            var lines = OpenLogLines(path).Select(line => line[(line.IndexOf(" v=1.0.0 ", StringComparison.Ordinal) + 9)..]).ToArray();
            Console.WriteLine("CONTROLLED first page record: " + string.Join(" | ", lines));
            Check(lines.Length == 2 && lines[0].StartsWith("open kind=cold tag=s", StringComparison.Ordinal) && lines[0].Contains(" msgs=30 bytes=", StringComparison.Ordinal),
                "the cold open line carries the request of 30");
            Check(System.Text.RegularExpressions.Regex.IsMatch(lines.Length > 1 ? lines[1] : "",
                    @"^grow tag=s\d+ msgs=100 bytes=[1-9]\d* headers_ms=\d+ body_ms=\d+ parse_ms=\d+ queue_ms=\d+ accept_ms=\d+ apply_ms=\d+$"),
                "the older page after the first frame is a grow line with its request and apply time");
        }
        finally { OpenCodeSessionOpenLog.Shared.Configure(null, null); }
    }
}
