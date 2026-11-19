using System;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode.Pages;

public sealed partial class OpenCodePage
{
    // The staged-revert bar (R8). It is the second row of the scroll content, right under the transcript, which is
    // already cut at the staged boundary: so it stands at the cut and scrolls with the conversation. The
    // conversation view itself has no hook for it.
    private OpenCodeRevertBar? _revertBar;
    private SessionControlRevert? _revertStage; // The stage the server last reported; used only while it names the boundary shown.
    private bool _revertBarRunning;
    private (string Boundary, int Rows, string? Last, int Withdrawn)? _revertBarCount;

    private void InitializeRevertBar()
    {
        MessageHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        MessageHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _revertBar = new OpenCodeRevertBar();
        Grid.SetRow(_revertBar, 1);
        MessageHost.Children.Add(_revertBar);
        _revertBar.RestoreRequested += RevertBar_RestoreRequested;
    }

    private void RevertBar_RestoreRequested(object? sender, EventArgs e) => RequestTranscriptRollback(undo: false, messageId: null);

    partial void OnRollbackStageObserved(SessionControlRevert? stage) { _revertStage = stage; UpdateRevertBar(); }
    partial void OnRevertStageRead(SessionControlRevert? stage) { _revertStage = stage; UpdateRevertBar(); }
    partial void OnStagedRevertChanged() => UpdateRevertBar();
    partial void ObserveRevertBarRun(bool working)
    {
        if (_revertBarRunning == working) return;
        _revertBarRunning = working;
        UpdateRevertBar();
    }

    private void UpdateRevertBar()
    {
        if (_revertBar is null) return;
        OpenCodeRevertBarModel? model = null;
        // Shown only when the cut is on screen: the boundary is known and its row is loaded (while older pages are
        // still being read for it, the empty transcript says so instead). Child windows are read-only: no bar.
        if (_pageActive && _selectedSessionId is not null && !_sessionMissing && !IsChildComposerSession
            && _messageHistoryBoundaryKnown && !_messageHistoryNeedsState && _messageRevertBoundary is { } boundary)
        {
            var merged = MergeMessageHistory();
            var index = merged.FindIndex(message => message.Id == boundary);
            if (index >= 0)
            {
                var last = merged[^1].Id;
                if (_revertBarCount is not { } counted || counted.Boundary != boundary || counted.Rows != merged.Count || counted.Last != last)
                {
                    // Messages he sent himself, from the boundary on: the view's own test, as for 撤回's targets.
                    var withdrawn = 0;
                    for (var i = index; i < merged.Count; i++)
                        if (OpenCodeConversationView.IsUserBubble(merged[i])) withdrawn++;
                    _revertBarCount = counted = (boundary, merged.Count, last, withdrawn);
                }
                model = OpenCodeRevertBarPresentation.Describe(counted.Withdrawn,
                    _revertStage?.MessageId == boundary ? _revertStage : null, _revertBarRunning);
            }
        }
        _revertBar.Update(model);
    }
}
