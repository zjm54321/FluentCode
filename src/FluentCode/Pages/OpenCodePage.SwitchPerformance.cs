using System;
using System.Diagnostics;
using System.Threading.Tasks;
using FluentCode.Services.OpenCode;

namespace FluentCode.Pages;

public sealed partial class OpenCodePage
{
    private sealed class SessionSwitchPerformance
    {
        internal readonly long Started = Stopwatch.GetTimestamp();
        internal readonly TaskCompletionSource<bool> Frame = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal required int Generation;
        internal required int PageGeneration;
        internal required long SourceRevision;
        internal required long FullApplies;
        internal required long Layouts;
        internal required long FastApplies;
        internal required long UnchangedApplies;
        internal double PreludeMs = -1, RetainedMs = -1, RestMs = -1, FirstFrameMs = -1;
        internal bool FrameQueued;
        // The release timing record (session-open.log): what this switch showed first, and what that cost.
        internal OpenCodeSessionOpenKind? OpenKind;
        internal string? OpenSessionId;
        internal OpenCodeSessionOpenKept OpenKept;
        internal OpenCodeSessionOpenRequest? OpenRequest;
        internal int OpenMessages;
        internal double OpenApplyMs;
        internal bool ViewHit;
    }

    private SessionSwitchPerformance? _sessionSwitchPerformance;

    /// <summary>
    /// Whether the rows of a switch get the short opacity step when they come on screen: only rows that arrived
    /// from the server (a cold open), never rows drawn from memory, an empty transcript or reduce-motion.
    /// </summary>
    internal static bool TranscriptStepsIn(OpenCodeSessionOpenKind? kind, int rows, bool motion)
        => motion && kind == OpenCodeSessionOpenKind.Cold && rows > 0;
    private Task TranscriptFirstFrame => _sessionSwitchPerformance?.Frame.Task ?? Task.CompletedTask;

    private async Task WaitForTranscriptFirstFrameAsync()
    {
        Task frame;
        do { frame = TranscriptFirstFrame; await frame.ConfigureAwait(true); }
        while (!ReferenceEquals(frame, TranscriptFirstFrame));
    }

    private void RunAfterTranscriptFirstFrame(Action action)
    {
        var queued = false;
        QueueAfterTranscriptFirstFrame(action, ref queued);
        if (!queued) action();
    }

    partial void QueueAfterTranscriptFirstFrame(Action action, ref bool queued);

    private SessionSwitchPerformance BeginSessionSwitchPerformance()
    {
        _sessionSwitchPerformance?.Frame.TrySetResult(false);
        var sample = new SessionSwitchPerformance
        {
            Generation = _sessionGeneration + 1, PageGeneration = _pageGeneration, SourceRevision = _sourceRevision,
            FullApplies = _conversationView.FullApplyCount, Layouts = _conversationView.UpdateLayoutCount,
            FastApplies = _conversationView.FastApplyCount, UnchangedApplies = _conversationView.UnchangedApplyCount,
        };
        _sessionSwitchPerformance = sample;
        _conversationView.BeginSessionSwitchLayout();
        return sample;
    }

    private bool IsCurrentSwitchPerformance(SessionSwitchPerformance sample)
        => ReferenceEquals(sample, _sessionSwitchPerformance) && sample.Generation == _sessionGeneration
        && sample.PageGeneration == _pageGeneration && sample.SourceRevision == _sourceRevision && _pageActive;

    private void RecordSessionSwitchPrelude(SessionSwitchPerformance sample)
    {
        if (!IsCurrentSwitchPerformance(sample)) return;
        sample.PreludeMs = Stopwatch.GetElapsedTime(sample.Started).TotalMilliseconds;
        WriteSessionSwitchPerformance(sample, "prelude");
    }

    private void RecordRetainedSwitchApply(long started, int messages, OpenCodeSessionOpenKept kept, bool tail, bool viewHit = false)
    {
        if (_sessionSwitchPerformance is not { } sample || !IsCurrentSwitchPerformance(sample)) return;
        sample.RetainedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (sample.OpenKind is not null || sample.FrameQueued) return;
        sample.OpenKind = tail ? OpenCodeSessionOpenKind.Tail : OpenCodeSessionOpenKind.Warm;
        sample.OpenSessionId = _selectedSessionId;
        sample.OpenKept = kept;
        sample.OpenMessages = messages;
        sample.OpenApplyMs = sample.RetainedMs;
        sample.ViewHit = viewHit;
    }

    /// <summary>
    /// An accepted refresh of the selected session, for the timing record: the one that fills a cold open becomes
    /// that open's line (written at its first frame); the one that meets a kept window is a reconcile line; a
    /// later ordinary one only feeds the per-minute summary.
    /// </summary>
    private void RecordMessageRefreshTiming(string sessionId, bool initial, OpenCodeRequestTiming? timing, int messages,
        long takenTimestamp, double applyMs, OpenCodeSessionOpenKept kept, bool? reconciled = null)
    {
        var now = Stopwatch.GetTimestamp();
        var acceptMs = Math.Max(0, Stopwatch.GetElapsedTime(takenTimestamp, now).TotalMilliseconds - applyMs);
        if (reconciled is { } connected)
        {
            OpenCodeSessionOpenLog.Shared.WriteReconcile(connected, sessionId,
                OpenCodeSessionOpenRequest.From(timing, messages, takenTimestamp, acceptMs), applyMs);
            return;
        }
        if (_sessionSwitchPerformance is { OpenKind: null, FrameQueued: false } sample && IsCurrentSwitchPerformance(sample))
        {
            sample.OpenKind = OpenCodeSessionOpenKind.Cold;
            sample.OpenSessionId = sessionId;
            sample.OpenKept = kept;
            sample.OpenMessages = messages;
            sample.OpenRequest = OpenCodeSessionOpenRequest.From(timing, messages, takenTimestamp, acceptMs);
            sample.OpenApplyMs = applyMs;
            return;
        }
        if (!initial && timing is { StartedTimestamp: not 0 })
            OpenCodeSessionOpenLog.Shared.NoteRefresh(timing.Bytes,
                Stopwatch.GetElapsedTime(timing.StartedTimestamp, now).TotalMilliseconds);
    }

    private void RecordRestSwitchApply(long started)
    {
        if (_sessionSwitchPerformance is not { RestMs: < 0 } sample || !IsCurrentSwitchPerformance(sample)) return;
        sample.RestMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        WriteSessionSwitchPerformance(sample, "rest");
    }

    private void QueueSessionSwitchFirstFrame()
    {
        if (_sessionSwitchPerformance is not { FrameQueued: false } sample || !IsCurrentSwitchPerformance(sample)) return;
        sample.FrameQueued = true;
        void AcceptedFrame()
        {
            if (IsCurrentSwitchPerformance(sample))
            {
                _conversationView.EndSessionSwitchLayout();
                sample.FirstFrameMs = Stopwatch.GetElapsedTime(sample.Started).TotalMilliseconds;
                WriteSessionSwitchPerformance(sample, "first-frame");
                if (sample.OpenKind is { } kind)
                    OpenCodeSessionOpenLog.Shared.WriteOpen(kind, sample.OpenSessionId, sample.OpenKept, sample.OpenRequest,
                        sample.OpenMessages, sample.OpenApplyMs, sample.FirstFrameMs, sample.ViewHit);
            }
            sample.Frame.TrySetResult(true);
        }
        var queued = false;
        QueueTranscriptFirstFrame(AcceptedFrame, ref queued);
        if (!queued) AcceptedFrame(); // Inert/native-unavailable hosts have no rendering event.
    }

    partial void QueueTranscriptFirstFrame(Action acceptedFrame, ref bool queued);

    private void WriteSessionSwitchPerformance(SessionSwitchPerformance sample, string stage)
        => Debug.WriteLine($"OpenCode.Switch generation={sample.Generation} stage={stage} prelude_ms={sample.PreludeMs:F2} retained_apply_ms={sample.RetainedMs:F2} rest_apply_ms={sample.RestMs:F2} first_frame_ms={sample.FirstFrameMs:F2} full_applies={_conversationView.FullApplyCount - sample.FullApplies} fast_applies={_conversationView.FastApplyCount - sample.FastApplies} unchanged_applies={_conversationView.UnchangedApplyCount - sample.UnchangedApplies} forced_layouts={_conversationView.UpdateLayoutCount - sample.Layouts}");
}
