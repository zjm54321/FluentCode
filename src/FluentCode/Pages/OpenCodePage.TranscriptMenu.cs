using System;
using FluentCode.Pages.OpenCode;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode.Pages;

public sealed partial class OpenCodePage
{
    // Transcript message menu 撤回 / 恢复 reuse the composer's /undo and /redo capability end to end: the
    // request, putting the text back into the input box and the 恢复 path all stay in RunNativeRollbackAsync.
    // The menu only supplies the gesture.
    private void InitializeTranscriptMenu()
    {
        _conversationView.RollbackContext = TranscriptRollbackContext;
        _conversationView.RollbackRequested += (_, undo) => RequestTranscriptRollback(undo);
    }

    private OpenCodeRollbackContext? TranscriptRollbackContext()
    {
        if (_selectedSessionId is not { } id || _composerController is null || _composerView is null
            || IsChildComposerSession) return null;
        var snapshot = _composerController.Snapshot;
        var empty = snapshot.Text.Length == 0 && snapshot.SelectedCommand is null && snapshot.Attachments.Count == 0;
        return new(IsComposerSessionWorking(id) || _isSending, empty, HasPendingNativeAction(),
            _messageRevertBoundary is not null);
    }

    private void RequestTranscriptRollback(bool undo)
    {
        if (TranscriptRollbackContext() is null || _composerView?.PrepareSubmission() != true || _composerController is null) return;
        var ticket = _composerController.TryTakeRollbackAction(GetComposerSnapshot().Token, undo);
        if (ticket is not null) _ = RunClientActionAsync(ticket);
        else ShowMessage(InfoBarSeverity.Warning, undo ? "暂时无法撤回" : "暂时无法恢复", "请等待当前操作结束后再试。");
    }

    private const string RollbackRereadAutomationId = "OpenCodeRollbackReread";

    // "结果未知": the reply was lost and the state could not be read. The one button reads the state again; it sends
    // nothing that changes the session. It is disabled after one click, and the notice goes once the read answered.
    partial void ShowRollbackUnknownNotice(string title, string message, Action reread)
    {
        ShowMessage(InfoBarSeverity.Warning, title, message);
        if (!MessageBar.IsOpen || MessageBar.Title != title || MessageBar.Message != message) return; // Dismissed for good by the user.
        var button = new Button { Content = OpenCodeRollbackCopy.RereadButton };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(button, RollbackRereadAutomationId);
        button.Click += (_, _) => { button.IsEnabled = false; reread(); };
        MessageBar.ActionButton = button;
    }

    partial void DismissRollbackUnknownNotice()
    {
        if (MessageBar.ActionButton is not Button button
            || Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(button) != RollbackRereadAutomationId) return;
        MessageBar.ActionButton = null;
        MessageBar.IsOpen = false;
    }
}
