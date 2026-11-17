using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using FluentCode.Pages;
using FluentCode.Services.OpenCode;

// What a session switch shows, as a sequence of states: rows, loading text and the one motion decision.
// The host records the two calls of OpenCodePage.Motion.cs and decides with the production rule; that the
// production file never hides the transcript is asserted on its source by tests/fluent-motion.
internal static partial class Program
{
    private static async Task SwitchVisualStates()
    {
        Check(OpenCodePage.TranscriptStepsIn(OpenCodeSessionOpenKind.Cold, 30, true)
            && !OpenCodePage.TranscriptStepsIn(OpenCodeSessionOpenKind.Warm, 30, true) && !OpenCodePage.TranscriptStepsIn(OpenCodeSessionOpenKind.Tail, 30, true)
            && !OpenCodePage.TranscriptStepsIn(OpenCodeSessionOpenKind.Cold, 0, true) && !OpenCodePage.TranscriptStepsIn(OpenCodeSessionOpenKind.Cold, 30, false)
            && !OpenCodePage.TranscriptStepsIn(null, 30, true),
            "only rows that arrived from the server step in; rows from memory, an empty transcript and reduce-motion never do");

        var backend = new BindingBackend(); using var client = backend.Client(); var page = new OpenCodePage(); page.TestActivate("ses_seed", client);
        page.TestHoldLoadingText = true;
        backend.Rows["ses_A"] = KeptRows(1, 3); backend.Rows["ses_B"] = KeptRows(1, 2);
        string Motion() { var joined = string.Join(",", page.TestMotion); page.TestMotion.Clear(); return joined; }
        bool Loading() { var shown = page.TestEmptyTexts.Contains("正在加载消息…"); page.TestEmptyTexts.Clear(); return shown; }

        // Cold, and the answer is there before the delay has passed.
        var state = backend.Hold("ses_A", false); var open = page.TestSwitchOnlyAsync("ses_A", "/A");
        Check(page.TestEmptyText == "" && page.TestRetainedRows.Count == 0, "cold: the transcript is empty at once and no loading text is shown yet");
        page.TestLoadingTextTick(due: false);
        Check(page.TestEmptyText == "", "nothing shows the loading text before its delay has passed");
        state.Result.SetResult(backend.State("ses_A")); await open;
        Check(KeptIds(page) == "m1,m2,m3" && Motion() == "begin,step" && !Loading(), "a load that answers sooner never shows the loading text; its rows step in once");

        // Cold, and the answer takes longer than the delay.
        state = backend.Hold("ses_B", false); open = page.TestSwitchOnlyAsync("ses_B", "/B");
        page.TestLoadingTextTick(due: true);
        Check(page.TestEmptyText == "正在加载消息…", "after the delay the loading text is shown");
        state.Result.SetResult(backend.State("ses_B")); await open;
        Check(page.TestEmptyText == "" && Motion() == "begin,step" && Loading(), "the text goes when the rows arrive");

        // Warm: the rows are there in the turn of the click and stay as they are.
        var scrolls = page.TestBottomScrolls;
        state = backend.Hold("ses_A", false); var messages = backend.Hold("ses_A", true); open = page.TestSwitchOnlyAsync("ses_A", "/A");
        Check(KeptIds(page) == "m1,m2,m3" && page.TestEmptyText == "" && Motion() == "begin,shown" && page.TestBottomScrolls == scrolls + 1,
            "warm: kept rows are on screen and at the bottom before any answer, without a hidden phase and without a step");
        page.TestLoadingTextTick(due: true);
        Check(page.TestEmptyText == "", "no loading text over kept rows, however long their refresh takes");
        page.TestFollowBottom(true);
        state.Result.SetResult(backend.State("ses_A")); messages.Result.SetResult(backend.Messages("ses_A")); await open;
        Check(Motion() == "" && !Loading() && page.TestBottomScrolls == scrolls + 2, "the refresh that joins them adds no motion; a view that follows the bottom keeps following");

        // A reader who moved while the refresh was on its way is left where they are; replaced rows open at the bottom.
        await page.TestSwitchOnlyAsync("ses_B", "/B");
        scrolls = page.TestBottomScrolls;
        state = backend.Hold("ses_A", false); open = page.TestSwitchOnlyAsync("ses_A", "/A");
        page.TestFollowBottom(false);
        state.Result.SetResult(backend.State("ses_A")); await open;
        Check(page.TestBottomScrolls == scrolls + 1, "a refresh that joins kept rows does not pull a reader who scrolled up back to the bottom");
        await page.TestSwitchOnlyAsync("ses_B", "/B");
        backend.Rows["ses_A"] = KeptRows(20, 22); scrolls = page.TestBottomScrolls;
        await page.TestSwitchOnlyAsync("ses_A", "/A");
        Check(KeptIds(page) == "m20,m21,m22" && page.TestBottomScrolls == scrolls + 2, "rows that replace the kept ones open at the bottom, as on a cold open");

        // Reduce-motion, a failed load and an empty session: nothing animates, nothing stays hidden.
        Motion(); Loading();
        page.TestMotionEnabled = false;
        await page.TestSwitchOnlyAsync("ses_C", "/C");
        Check(Motion() == "begin,shown", "under reduce-motion arriving rows are simply shown");
        page.TestMotionEnabled = true;
        var failing = backend.Hold("ses_D", true); open = page.TestSwitchOnlyAsync("ses_D", "/D");
        failing.Result.SetException(new HttpRequestException("offline fixture")); await open;
        Check(page.TestEmptyText.Contains("未完成", StringComparison.Ordinal) && Motion() == "begin,shown" && !Loading(),
            "a failed load shows its own text at once, not the loading text");
        backend.Rows["ses_E"] = new();
        await page.TestSwitchOnlyAsync("ses_E", "/E");
        Check(page.TestEmptyText == "该会话暂无消息。" && Motion() == "begin,shown", "an empty session shows its text and no step");
    }
}
