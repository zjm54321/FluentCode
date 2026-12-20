using System;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.Appearance;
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

    partial void ShowPromptRecoveryNotice(string title, string message, Func<Task> reread, Func<Task<bool>> canResend, Func<Task> resend, Func<Task>? release)
    {
        ShowMessage(InfoBarSeverity.Warning, title, message);
        if (!MessageBar.IsOpen || MessageBar.Title != title || MessageBar.Message != message) return;
        var button = new Button { Content = OpenCodeOperationRecoveryCopy.PromptOptionsButton };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(button, OperationRereadAutomationId);
        button.Click += async (_, _) =>
        {
            if (_nativeDialogPending || !_pageActive || _source is not { IsRevoked: false } source) return;
            button.IsEnabled = false;
            try
            {
                var available = await canResend();
                using var lifetime = CreateOperationToken(source);
                var dialog = ThemeResources.CreateDialog(XamlRoot);
                dialog.Title = title;
                dialog.Content = OpenCodeInteractionUi.StyledText(message + (available ? "" : "\n" + OpenCodeOperationRecoveryCopy.ChangedDraft), OpenCodeInteractionUi.BodyStyleKey);
                dialog.PrimaryButtonText = available ? OpenCodeOperationRecoveryCopy.ResendButton : "";
                dialog.SecondaryButtonText = OpenCodeOperationRecoveryCopy.RereadButton;
                dialog.CloseButtonText = OpenCodeOperationRecoveryCopy.CancelButton;
                dialog.DefaultButton = ContentDialogButton.Close;
                dialog.Style = OpenCodeInteractionUi.TryStyle("DefaultContentDialogStyle");
                var releaseChosen = false;
                if (release is not null)
                {
                    var content = new StackPanel { Spacing = 8 };
                    content.Children.Add((Microsoft.UI.Xaml.UIElement)dialog.Content);
                    var releaseButton = new Button { Content = OpenCodeOperationRecoveryCopy.ReleaseButton };
                    releaseButton.Click += (_, _) => { releaseChosen = true; dialog.Hide(); };
                    content.Children.Add(releaseButton);
                    dialog.Content = content;
                }
                _nativeDialogPending = true;
                using var airspace = NativeUiAirspace.Begin(XamlRoot?.Content);
                var dispatcher = DispatcherQueue;
                var closed = false;
                using var cancellation = lifetime.Token.Register(() => dispatcher.TryEnqueue(() =>
                {
                    if (closed) return;
                    try { dialog.Hide(); } catch (Exception) { }
                }));
                ContentDialogResult choice;
                try
                {
                    if (lifetime.IsCancellationRequested) return;
                    choice = await dialog.ShowAsync();
                }
                finally { closed = true; _nativeDialogPending = false; }
                if (lifetime.IsCancellationRequested) return;
                if (releaseChosen && release is not null) await release();
                else if (choice == ContentDialogResult.Primary && available) await resend();
                else if (choice == ContentDialogResult.Secondary) await reread();
            }
            catch (Exception) { /* State/owner failure preserves protection and never chooses another action. */ }
            finally { button.IsEnabled = true; }
        };
        MessageBar.ActionButton = button;
    }

    partial void ShowUnknownOperationRecoveryNotice(string title, string message, Func<Task> reread, Func<Task>? release)
    {
        if (release is null) { ShowOperationRecoveryNotice(title, message, reread); return; }
        ShowMessage(InfoBarSeverity.Warning, title, message);
        if (!MessageBar.IsOpen || MessageBar.Title != title || MessageBar.Message != message) return;
        var button = new Button { Content = OpenCodeOperationRecoveryCopy.OperationOptionsButton };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(button, OperationRereadAutomationId);
        button.Click += async (_, _) =>
        {
            if (_nativeDialogPending || !_pageActive || _source is not { IsRevoked: false } source) return;
            button.IsEnabled = false;
            try
            {
                using var lifetime = CreateOperationToken(source);
                var dialog = ThemeResources.CreateDialog(XamlRoot);
                dialog.Title = title;
                dialog.Content = OpenCodeInteractionUi.StyledText(message, OpenCodeInteractionUi.BodyStyleKey);
                dialog.PrimaryButtonText = OpenCodeOperationRecoveryCopy.ReleaseButton;
                dialog.SecondaryButtonText = OpenCodeOperationRecoveryCopy.RereadButton;
                dialog.CloseButtonText = OpenCodeOperationRecoveryCopy.CancelButton;
                dialog.DefaultButton = ContentDialogButton.Close;
                dialog.Style = OpenCodeInteractionUi.TryStyle("DefaultContentDialogStyle");
                _nativeDialogPending = true;
                using var airspace = NativeUiAirspace.Begin(XamlRoot?.Content);
                var dispatcher = DispatcherQueue;
                var closed = false;
                using var cancellation = lifetime.Token.Register(() => dispatcher.TryEnqueue(() =>
                {
                    if (closed) return;
                    try { dialog.Hide(); } catch (Exception) { }
                }));
                ContentDialogResult choice;
                try
                {
                    if (lifetime.IsCancellationRequested) return;
                    choice = await dialog.ShowAsync();
                }
                finally { closed = true; _nativeDialogPending = false; }
                if (lifetime.IsCancellationRequested) return;
                if (choice == ContentDialogResult.Primary) await release();
                else if (choice == ContentDialogResult.Secondary) await reread();
            }
            catch (Exception) { /* No confirmation means no release. */ }
            finally { button.IsEnabled = true; }
        };
        MessageBar.ActionButton = button;
    }

    private async partial Task<bool> ConfirmOperationReleaseAsync(string risk, CancellationToken ct)
    {
        if (_nativeDialogPending || ct.IsCancellationRequested) return false;
        var dialog = ThemeResources.CreateDialog(XamlRoot);
        dialog.Title = OpenCodeOperationRecoveryCopy.ReleaseButton;
        dialog.Content = OpenCodeInteractionUi.StyledText(risk, OpenCodeInteractionUi.BodyStyleKey);
        dialog.PrimaryButtonText = OpenCodeOperationRecoveryCopy.ReleaseButton;
        dialog.CloseButtonText = OpenCodeOperationRecoveryCopy.CancelButton;
        dialog.DefaultButton = ContentDialogButton.Close;
        dialog.Style = OpenCodeInteractionUi.TryStyle("DefaultContentDialogStyle");
        _nativeDialogPending = true;
        using var airspace = NativeUiAirspace.Begin(XamlRoot?.Content);
        var dispatcher = DispatcherQueue;
        var closed = false;
        using var cancellation = ct.Register(() => dispatcher.TryEnqueue(() =>
        {
            if (closed) return;
            try { dialog.Hide(); } catch (Exception) { }
        }));
        try { return !ct.IsCancellationRequested && await dialog.ShowAsync() == ContentDialogResult.Primary && !ct.IsCancellationRequested; }
        finally { closed = true; _nativeDialogPending = false; }
    }

    partial void DismissOperationRecoveryNotice()
    {
        if (MessageBar.ActionButton is not Button button
            || Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(button) != OperationRereadAutomationId) return;
        MessageBar.ActionButton = null;
        MessageBar.IsOpen = false;
    }
}
