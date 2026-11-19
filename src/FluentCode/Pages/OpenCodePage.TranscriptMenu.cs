using System;
using System.Threading.Tasks;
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
        _conversationView.RollbackRequested += (_, request) => RequestTranscriptRollback(request.Undo, request.MessageId);
        InitializeRevertBar();
    }

    private OpenCodeRollbackContext? TranscriptRollbackContext()
    {
        if (_selectedSessionId is not { } id || _composerController is null || _composerView is null
            || IsChildComposerSession) return null;
        // The input box is not asked: 撤回 adds the withdrawn text after whatever is typed there.
        return new(IsComposerSessionWorking(id) || _isSending, HasPendingNativeAction(), _messageRevertBoundary is not null);
    }

    private void RequestTranscriptRollback(bool undo, string? messageId)
    {
        if (TranscriptRollbackContext() is null || _composerView?.PrepareSubmission() != true || _composerController is null) return;
        if (undo && messageId is null) return; // 撤回 from a menu always names its bubble.
        var ticket = _composerController.TryTakeRollbackAction(GetComposerSnapshot().Token, undo);
        if (ticket is not null) _ = RunClientActionAsync(ticket, rollbackMessageId: messageId);
        else ShowMessage(InfoBarSeverity.Warning, undo ? "暂时无法撤回" : "暂时无法恢复", "请等待当前操作结束后再试。");
    }

    private const string RollbackRereadAutomationId = "OpenCodeRollbackReread";

    // "结果未知": the reply was lost and the state could not be read. The one button reads the state again; it sends
    // nothing that changes the session. It is disabled while that read runs, and the notice goes once it answered.
    partial void ShowRollbackUnknownNotice(string title, string message, Func<Task> reread)
    {
        ShowMessage(InfoBarSeverity.Warning, title, message);
        if (!MessageBar.IsOpen || MessageBar.Title != title || MessageBar.Message != message) return; // Dismissed for good by the user.
        var button = new Button { Content = OpenCodeRollbackCopy.RereadButton };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(button, RollbackRereadAutomationId);
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await reread(); } catch (Exception) { /* The read reports through its own notice. */ }
            button.IsEnabled = true; // Still unknown, or the read could not start: it can be asked again.
        };
        MessageBar.ActionButton = button;
    }

    partial void DismissRollbackUnknownNotice()
    {
        if (MessageBar.ActionButton is not Button button
            || Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(button) != RollbackRereadAutomationId) return;
        MessageBar.ActionButton = null;
        MessageBar.IsOpen = false;
    }

    private const string OperationRereadAutomationId = "OpenCodeOperationReread";

    partial void ShowOperationRecoveryNotice(string title, string message, Func<Task> reread)
    {
        ShowMessage(InfoBarSeverity.Warning, title, message);
        if (!MessageBar.IsOpen || MessageBar.Title != title || MessageBar.Message != message) return;
        var button = new Button { Content = OpenCodeOperationRecoveryCopy.RereadButton };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(button, OperationRereadAutomationId);
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await reread(); } catch (Exception) { /* The read reports through its own notice. */ }
            button.IsEnabled = true;
        };
        MessageBar.ActionButton = button;
    }

    partial void DismissOperationRecoveryNotice()
    {
        if (MessageBar.ActionButton is not Button button
            || Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(button) != OperationRereadAutomationId) return;
        MessageBar.ActionButton = null;
        MessageBar.IsOpen = false;
    }
}
