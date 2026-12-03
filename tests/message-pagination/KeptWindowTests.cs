using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using FluentCode.Pages;
using FluentCode.Services.OpenCode;

// Message windows kept in memory for tab sessions and recently shown sessions (which are kept, how they
// shrink) and what the first refresh after a return does with the kept rows. Invented neutral ids only.
internal static partial class Program
{
    private const int KeptMiB = 1024 * 1024;

    /// <summary>Rows from..to as the server sends them (newest first); size > 0 gives each row that many characters.</summary>
    private static List<OpenCodeMessage> KeptRows(int from, int to, int size = 0) => Enumerable.Range(from, to - from + 1).Reverse()
        .Select(i => Live(size == 0 ? "row " + i : new string('x', size)) with { Id = "m" + i }).ToList();

    private static string KeptIds(OpenCodePage page) => string.Join(",", page.TestRetainedRows.Select(message => message.Id));

    private static async Task KeptVisit(OpenCodePage page, BindingBackend backend, string id, List<OpenCodeMessage> latest, List<OpenCodeMessage>? older = null)
    {
        // The older page follows the first frame of the switch by itself; TestSwitchAsync waits for it.
        backend.Rows[id] = latest; backend.Cursors[id] = older is null ? null : "older";
        if (older is not null) backend.OlderRows[id] = older;
        await page.TestSwitchAsync(id, "/" + id[4..]);
    }

    private static async Task KeptUntil(Func<bool> condition)
    {
        for (var i = 0; i < 400 && !condition(); i++) await Task.Delay(5);
    }

    private static async Task KeptWindowBudget()
    {
        var tabs = new[] { "ses_T1", "ses_T2", "ses_T3", "ses_T4", "ses_T5" };
        var others = new[] { "ses_N1", "ses_N2", "ses_N3", "ses_N4", "ses_N5" };
        {
            var backend = new BindingBackend(); using var client = backend.Client(); var page = new OpenCodePage(); page.TestActivate("ses_seed", client);
            foreach (var id in tabs) page.TestTab(id);
            foreach (var id in tabs.Concat(others).Append("ses_end")) await page.TestSwitchAsync(id, "/" + id[4..]);
            Check(page.TestCachedBindings == 8 && tabs.All(id => page.TestKeptKind(id) == "full")
                && page.TestKeptKind("ses_N1") is null && page.TestKeptKind("ses_N2") is null
                && others.Skip(2).All(id => page.TestKeptKind(id) == "full"),
                "every tab session keeps its window; of the other sessions only the three shown last");
            var state = backend.Hold("ses_T1", false); var messages = backend.Hold("ses_T1", true); var back = page.TestSwitchAsync("ses_T1", "/T1");
            Check(LiveText(page) == "ses_T1" && page.TestEmptyText == "" && page.TestPreview, "the oldest tab is on screen before either request answers");
            state.Result.SetResult(backend.State("ses_T1")); messages.Result.SetResult(backend.Messages("ses_T1")); await back;
            Check(page.TestKeptKind("ses_end") == "full" && page.TestKeptKind("ses_N3") is null, "the session just left takes the place of the oldest other session");
            page.TestTab("ses_T2", open: false);
            await page.TestSwitchAsync("ses_T3", "/T3");
            Check(page.TestKeptKind("ses_T2") is null && page.TestKeptKind("ses_T1") == "full" && page.TestCachedBindings == 6,
                "a closed tab's window is an ordinary one from the next switch on, and here older than three others");
        }
        {
            // One window: 12 MiB and 600 rows; above that only the newest page is kept, and nothing when that is too large too.
            var backend = new BindingBackend(); using var client = backend.Client(); var page = new OpenCodePage(); page.TestActivate("ses_seed", client);
            await KeptVisit(page, backend, "ses_bytes", KeptRows(3, 4, 5 * KeptMiB / 2), KeptRows(1, 2, KeptMiB));
            Check(KeptIds(page) == "m1,m2,m3,m4", "a 14 MiB window is shown whole while it is selected");
            await KeptVisit(page, backend, "ses_rows", KeptRows(502, 601), KeptRows(1, 501));
            Check(page.TestRetainedRows.Count == 601 && page.TestKeptKind("ses_bytes") == "tail", "a window above 12 MiB is kept as its newest page");
            await page.TestSwitchAsync("ses_B", "/B");
            Check(page.TestKeptKind("ses_rows") == "tail" && page.TestCachedRows == 102, "a window above 600 rows is kept as its newest page");
            var state = backend.Hold("ses_bytes", false); var messages = backend.Hold("ses_bytes", true); var back = page.TestSwitchAsync("ses_bytes", "/bytes");
            Check(KeptIds(page) == "m3,m4" && page.TestNextCursor is null && !page.TestHistoryComplete && page.TestPreview,
                "a newest-page window shows at once, without cursor chain and without a claim of complete history");
            state.Result.SetResult(backend.State("ses_bytes")); messages.Result.SetResult(backend.Messages("ses_bytes")); await back;
            Check(KeptIds(page) == "m1,m2,m3,m4" && page.TestNextCursor is null && page.TestHistoryComplete && !page.TestPreview,
                "its refresh joins the rows and establishes the chain from the response; the older page then follows as on a cold open");
            backend.Rows["ses_huge"] = new() { Live(new string('x', 6 * KeptMiB + 1)) };
            await page.TestSwitchAsync("ses_huge", "/huge"); await page.TestSwitchAsync("ses_B", "/B");
            Check(page.TestKeptKind("ses_huge") is null, "a newest page above 12 MiB is not kept at all");
        }
        {
            // All windows: 48 MiB. Each session here is 11 MiB: a newest page of 4 MiB and an older block of 7 MiB.
            var backend = new BindingBackend(); using var client = backend.Client(); var page = new OpenCodePage(); page.TestActivate("ses_seed", client);
            foreach (var id in tabs) page.TestTab(id);
            async Task Visit(string id) => await KeptVisit(page, backend, id, KeptRows(2, 2, 2 * KeptMiB - 4096), KeptRows(1, 1, 7 * KeptMiB / 2 - 4096));
            foreach (var id in tabs.Take(4)) await Visit(id);
            await Visit("ses_N1");
            await Visit("ses_T5");
            Check(tabs.Take(4).All(id => page.TestKeptKind(id) == "full") && page.TestKeptKind("ses_N1") == "tail" && page.TestCachedBytes <= 48L * KeptMiB,
                "over the total, another session shrinks to its newest page before any tab session, although it was shown last");
            await page.TestSwitchAsync("ses_seed2", "/seed2");
            Check(page.TestKeptKind("ses_N1") is null && page.TestKeptKind("ses_T1") == "tail" && tabs.Skip(1).All(id => page.TestKeptKind(id) == "full")
                && page.TestCachedBytes <= 48L * KeptMiB,
                "then it goes, and after it the tab shown longest ago shrinks; the tab just left stays whole");
            foreach (var id in tabs) page.TestTab(id, open: false);
            foreach (var id in new[] { "ses_X1", "ses_X2", "ses_X3" }) page.TestTab(id);
            foreach (var id in new[] { "ses_X1", "ses_X2", "ses_X3", "ses_seed3" }) await Visit(id);
            Check(page.TestCachedBytes <= 48L * KeptMiB && page.TestKeptKind("ses_X3") == "full" && page.TestCachedBindings >= 4,
                "the total holds whatever mix of tab and other windows is kept");
        }
    }

    private static async Task KeptWindowReconcile()
    {
        var backend = new BindingBackend(); using var client = backend.Client(); var page = new OpenCodePage(); page.TestActivate("ses_seed", client);
        backend.Rows["ses_A"] = KeptRows(1, 3);
        await page.TestSwitchAsync("ses_A", "/A"); await page.TestSwitchAsync("ses_B", "/B");

        // Connected: the kept rows stay and the page is joined to them.
        backend.Rows["ses_A"] = KeptRows(2, 5);
        var state = backend.Hold("ses_A", false); var messages = backend.Hold("ses_A", true); var back = page.TestSwitchAsync("ses_A", "/A");
        var applied = page.TestAppliedCount;
        Check(KeptIds(page) == "m1,m2,m3" && page.TestPreview && page.TestEmptyText == "", "kept rows are on screen before the refresh");
        state.Result.SetResult(backend.State("ses_A")); messages.Result.SetResult(backend.Messages("ses_A")); await back;
        Check(KeptIds(page) == "m1,m2,m3,m4,m5" && page.TestHistoryComplete && !page.TestPreview && page.TestAppliedCount == applied + 1,
            "a page that continues the kept rows is merged into them with one apply");

        // Not connected: the kept rows are replaced as on a cold open, instead of staying above a hole.
        await page.TestSwitchAsync("ses_B", "/B");
        backend.Rows["ses_A"] = KeptRows(10, 12); backend.Cursors["ses_A"] = "fresh";
        state = backend.Hold("ses_A", false); messages = backend.Hold("ses_A", true); back = page.TestSwitchAsync("ses_A", "/A");
        Check(KeptIds(page) == "m1,m2,m3,m4,m5" && page.TestNextCursor is null, "the older rows are shown until the refresh answers");
        state.Result.SetResult(backend.State("ses_A")); messages.Result.SetResult(backend.Messages("ses_A")); await back;
        Check(KeptIds(page) == "m10,m11,m12" && page.TestNextCursor == "fresh" && string.Join(",", page.TestLastApplied().Select(m => m.Id)) == "m10,m11,m12",
            "a page that does not continue the kept rows replaces them and restarts the chain from the response");
        backend.Cursors["ses_A"] = null;
        backend.OlderRows["ses_A"] = new() { Live("old") with { Id = "m9" } };
        await page.TestLoadOlderAsync();
        Check(page.TestHistoryComplete && KeptIds(page) == "m9,m10,m11,m12", "the replaced window pages on from its own cursor to a complete history, without a gap mark");
        backend.Rows["ses_A"] = KeptRows(10, 12);
        await page.TestLatestAsync();
        Check(KeptIds(page) == "m9,m10,m11,m12", "later refreshes of the replaced window merge as usual");

        // Replaced by an empty session.
        await page.TestSwitchAsync("ses_B", "/B");
        backend.Rows["ses_A"] = new();
        await page.TestSwitchAsync("ses_A", "/A");
        Check(page.TestRetainedRows.Count == 0 && page.TestEmptyText == "该会话暂无消息。" && !page.TestPreview, "kept rows answered by an empty session are removed");

        // A revert staged meanwhile: the state read resets the history before any page is accepted.
        backend.Rows["ses_R"] = KeptRows(1, 3).Select(message => message with { Id = "msg_r" + message.Id![1..] }).ToList();
        await page.TestSwitchAsync("ses_R", "/R"); await page.TestSwitchAsync("ses_B", "/B");
        backend.Boundaries["ses_R"] = "msg_r2";
        state = backend.Hold("ses_R", false); back = page.TestSwitchAsync("ses_R", "/R");
        Check(KeptIds(page) == "msg_r1,msg_r2,msg_r3" && page.TestPreview, "kept rows before the state read");
        state.Result.SetResult(backend.State("ses_R")); await back;
        Check(!page.TestPreview && string.Join(",", page.TestLastApplied().Select(m => m.Id)) == "msg_r1" && KeptIds(page) == "msg_r1,msg_r2,msg_r3",
            "a staged revert found by the state read discards the kept rows and shows the new page up to the boundary");
        await page.TestSwitchAsync("ses_B", "/B");
        Check(page.TestKeptKind("ses_R") is null, "a window with a staged revert is not kept");
    }

    private static async Task KeptWindowFences()
    {
        var backend = new BindingBackend(); using var client = backend.Client(); var page = new OpenCodePage(); page.TestActivate("ses_seed", client);
        backend.Rows["ses_A"] = KeptRows(1, 3); backend.Cursors["ses_A"] = "older";
        backend.OlderRows["ses_A"] = KeptRows(0, 0); backend.OlderCursors["ses_A"] = "oldest"; // The older page after the first frame.
        await page.TestSwitchAsync("ses_A", "/A"); await page.TestSwitchAsync("ses_B", "/B");

        // Left again before the refresh answered: the same window goes back, and the late answer changes nothing.
        var firstState = backend.Hold("ses_A", false); var firstMessages = backend.Hold("ses_A", true); var first = page.TestSwitchAsync("ses_A", "/A");
        var latest = page.TestLatestBuffer;
        Check(page.TestPreview && page.TestKeptKind("ses_A") is null, "the window on screen is not also in the kept list");
        await page.TestSwitchAsync("ses_B", "/B");
        Check(page.TestKeptKind("ses_A") == "full" && LiveText(page) == "ses_B", "leaving before the refresh puts the window back");
        var state = backend.Hold("ses_A", false); var messages = backend.Hold("ses_A", true); var second = page.TestSwitchAsync("ses_A", "/A");
        Check(KeptIds(page) == "m0,m1,m2,m3" && ReferenceEquals(latest, page.TestLatestBuffer) && page.TestNextCursor == "oldest",
            "the next return shows the same buffers and cursor again");
        var applied = page.TestAppliedCount;
        firstState.Result.SetResult(backend.State("ses_A")); firstMessages.Result.SetResult(Json(new { data = KeptRows(20, 21), cursor = new { next = (string?)null } }));
        await first;
        Check(page.TestAppliedCount == applied && page.TestPreview && KeptIds(page) == "m0,m1,m2,m3", "the answer of the abandoned return cannot reconcile the new one");

        // While kept rows wait for their refresh nothing else may rewrite them.
        state.Result.SetResult(backend.State("ses_A"));
        await KeptUntil(() => !page.TestNeedsState);
        var requests = backend.MessageCount["ses_A"];
        await page.TestLoadOlderAsync();
        Check(backend.MessageCount["ses_A"] == requests && page.TestNextCursor == "oldest" && KeptIds(page) == "m0,m1,m2,m3", "no older page is requested before the refresh answered");
        var stream = page.TestBeginLiveEvents();
        page.TestReceive(stream, Wire("session.text.started", """{"sessionID":"ses_A","assistantMessageID":"m4","ordinal":0}"""));
        page.TestReceive(stream, Wire("session.text.delta", """{"sessionID":"ses_A","assistantMessageID":"m4","ordinal":0,"delta":"streamed"}"""));
        Check(!page.TestNeedsState && page.TestAppliedCount == applied && page.TestPreview && KeptIds(page) == "m0,m1,m2,m3",
            "a live event between the state read and the messages answer does not replace the kept newest page");
        messages.Result.SetResult(backend.Messages("ses_A")); await second;
        Check(KeptIds(page) == "m0,m1,m2,m3,m4" && !page.TestPreview && page.TestAppliedCount > applied, "the refresh merges what arrived meanwhile into the kept rows");
        page.TestReceive(stream, Wire("session.text.delta", """{"sessionID":"ses_A","assistantMessageID":"m4","ordinal":0,"delta":" on"}"""));
        Check(KeptIds(page) == "m0,m1,m2,m3,m4" && page.TestLastApplied().Count == 5, "live events publish again after the refresh");

        // A send during the preview ends it: the rows stay as loaded history and are not kept from there.
        var other = new OpenCodePage(); other.TestActivate("ses_seed", client);
        await other.TestSwitchAsync("ses_A", "/A"); await other.TestSwitchAsync("ses_B", "/B");
        var held = backend.Hold("ses_A", true); var returning = other.TestSwitchAsync("ses_A", "/A");
        other.TestBeginSend(7);
        Check(!other.TestPreview && KeptIds(other) == "m0,m1,m2,m3", "a send keeps the rows and ends the preview");
        held.Result.SetResult(backend.Messages("ses_A")); await returning;
        await other.TestSwitchAsync("ses_B", "/B");
        Check(other.TestKeptKind("ses_A") is null, "a window left during a send is not kept, as before");
    }

    private static async Task KeptWindowFailedRefresh()
    {
        var backend = new BindingBackend(); using var client = backend.Client(); var page = new OpenCodePage(); page.TestActivate("ses_seed", client);
        backend.Rows["ses_A"] = KeptRows(1, 3);
        await page.TestSwitchAsync("ses_A", "/A");
        var loaded = backend.Hold("ses_A", true); var refresh = page.TestLatestAsync();
        loaded.Result.SetException(new System.Net.Http.HttpRequestException("offline fixture")); await refresh;
        Check(page.Notices.Count == 1 && KeptIds(page) == "m1,m2,m3", "fixture: a failed refresh over loaded rows keeps them and shows one notice");
        var notice = page.Notices[0];
        await page.TestSwitchAsync("ses_B", "/B");

        var held = backend.Hold("ses_A", true); var back = page.TestSwitchOnlyAsync("ses_A", "/A");
        held.Result.SetException(new System.Net.Http.HttpRequestException("offline fixture")); await back;
        Check(KeptIds(page) == "m1,m2,m3" && page.TestPreview && page.TestEmptyText == "" && page.Notices.Count == 2 && page.Notices[1] == notice,
            "a failed refresh over kept rows keeps them on screen and shows the same notice as a failed refresh over loaded rows");
        var stream = page.TestBeginLiveEvents(); var requests = backend.MessageCount["ses_A"]; var applied = page.TestAppliedCount;
        page.TestReceive(stream, Wire("session.text.started", """{"sessionID":"ses_A","assistantMessageID":"m4","ordinal":0}"""));
        Check(backend.MessageCount["ses_A"] == requests && page.TestPreview && page.TestAppliedCount == applied,
            "an event right after the failure is held and does not ask again yet");
        page.TestAgeLoadFailure();
        var again = backend.Hold("ses_A", true);
        page.TestReceive(stream, Wire("session.text.delta", """{"sessionID":"ses_A","assistantMessageID":"m4","ordinal":0,"delta":"streamed"}"""));
        page.TestReceive(stream, Wire("session.text.delta", """{"sessionID":"ses_A","assistantMessageID":"m4","ordinal":0,"delta":" more"}"""));
        Check(backend.MessageCount["ses_A"] == requests + 1 && page.TestPreview, "two seconds after the failure the session's next event asks again, once while that request is on its way");
        again.Result.SetResult(backend.Messages("ses_A")); await KeptUntil(() => !page.TestPreview);
        Check(KeptIds(page) == "m1,m2,m3,m4" && !page.TestPreview && page.TestLastApplied().Count == 4,
            "its answer joins the kept rows and brings every event that was held");
        var blocked = backend.Hold("ses_A", true); var left = page.TestSwitchOnlyAsync("ses_B", "/B"); await left;
        back = page.TestSwitchOnlyAsync("ses_A", "/A");
        Check(page.TestPreview, "fixture: kept rows wait for their refresh again");
        page.TestReplaceSource(); page.TestHardReset();
        Check(!page.TestPreview, "a source change ends the wait together with everything kept");
        blocked.Result.SetResult(backend.Messages("ses_A")); await back;
    }

    private static async Task KeptWindowRecord()
    {
        var path = OpenLogPath("kept.log");
        OpenCodeSessionOpenLog.Shared.Configure(() => path, "1.0.0");
        try
        {
            var backend = new BindingBackend(); using var client = backend.Client(); var page = new OpenCodePage(); page.TestActivate("ses_seed", client);
            page.TestTab("ses_A");
            backend.Rows["ses_A"] = KeptRows(1, 3);
            await page.TestSwitchAsync("ses_A", "/A"); await page.TestSwitchAsync("ses_B", "/B");
            backend.Rows["ses_A"] = KeptRows(8, 9);
            await page.TestSwitchAsync("ses_A", "/A");
            await KeptVisit(page, backend, "ses_C", KeptRows(502, 601), KeptRows(1, 501));
            await page.TestSwitchAsync("ses_B", "/B"); await page.TestSwitchAsync("ses_C", "/C");
            await OpenCodeSessionOpenLog.Shared.FlushAsync(TimeSpan.FromSeconds(5));
            var lines = OpenLogLines(path).Select(line => line[(line.IndexOf(" v=1.0.0 ", StringComparison.Ordinal) + 9)..]).ToArray();
            Console.WriteLine("CONTROLLED kept-window record: " + string.Join(" | ", lines));
            var warm = Array.FindIndex(lines, line => line.StartsWith("open kind=warm ", StringComparison.Ordinal));
            var tag = warm > 0 ? Regex.Match(lines[warm], @" tag=(s[1-9]\d*) ").Groups[1].Value : "none";
            Check(warm > 0 && Regex.IsMatch(lines[warm], @"^open kind=warm tag=s\d+ tabs=1 kept=1 kept_mib=0\.0 msgs=3 apply_ms=\d+ frame_ms=\d+ view=miss$")
                && Regex.IsMatch(lines[warm + 1], @"^reconcile result=replaced tag=" + tag + @" msgs=2 bytes=[1-9]\d* headers_ms=\d+ body_ms=\d+ parse_ms=\d+ queue_ms=\d+ accept_ms=\d+ apply_ms=\d+$"),
                "a return whose page does not continue the kept rows is a warm open followed by reconcile result=replaced");
            Check(Regex.IsMatch(lines[^3], @"^open kind=tail tag=s\d+ tabs=1 kept=2 kept_mib=\d+\.\d msgs=100 apply_ms=\d+ frame_ms=\d+ view=miss$")
                && Regex.IsMatch(lines[^2], @"^reconcile result=connected tag=s\d+ msgs=100 bytes=[1-9]\d* ")
                && lines[^1].StartsWith("grow tag=s", StringComparison.Ordinal),
                "a return to a newest-page window is kind=tail followed by reconcile result=connected and the older page");
        }
        finally { OpenCodeSessionOpenLog.Shared.Configure(null, null); }
    }
}
