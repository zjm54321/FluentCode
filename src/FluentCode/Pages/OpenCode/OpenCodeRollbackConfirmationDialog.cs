using System;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.Appearance;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode.Pages.OpenCode;

/// <summary>Stock confirmation UI, owned by one XamlRoot and invoked on its UI thread. It never stops/stages or edits
/// a draft. The primary is default only with a real file list; unknown evidence has no default, never default Cancel.</summary>
internal static class OpenCodeRollbackConfirmationDialog
{
    internal static async Task<SessionRevertFileChoice> ShowAsync(XamlRoot? owner, SessionRevertFileDecision decision,
        CancellationToken cancellation = default)
    {
        var state = new OpenCodeRollbackConfirmationState(decision);
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        if (owner is null || dispatcher is null || cancellation.IsCancellationRequested) return state.Finish();
        var body = new StackPanel { Spacing = 12, MinWidth = 320, MaxWidth = 480 };
        var summary = OpenCodeInteractionUi.StyledText(state.Summary, OpenCodeInteractionUi.BodyStyleKey);
        AutomationProperties.SetAutomationId(summary, "OpenCodeRollbackConfirmationSummary");
        body.Children.Add(summary);
        if (!state.Files.IsEmpty)
        {
            var files = new StackPanel { Spacing = 2 };
            AutomationProperties.SetAutomationId(files, "OpenCodeRollbackConfirmationFiles");
            files.Children.Add(OpenCodeInteractionUi.StyledText(OpenCodeRollbackCopy.ConfirmationFilesHeading, OpenCodeInteractionUi.CaptionSubtleStyleKey));
            foreach (var file in state.Files)
            {
                var path = OpenCodeInteractionUi.StyledText(file, OpenCodeInteractionUi.CaptionStyleKey, selectable: true);
                path.TextWrapping = TextWrapping.NoWrap;
                path.TextTrimming = TextTrimming.CharacterEllipsis;
                ToolTipService.SetToolTip(path, file);
                files.Children.Add(path);
            }
            if (state.FilesNotListed > 0)
                files.Children.Add(OpenCodeInteractionUi.StyledText(OpenCodeRevertBarPresentation.NotListed(state.FilesNotListed), OpenCodeInteractionUi.CaptionSubtleStyleKey));
            body.Children.Add(files);
        }
        if (state.KeepFilesNote is { } note)
            body.Children.Add(OpenCodeDialogCaution.Line(note, "OpenCodeRollbackKeepFilesNote"));
        var dialog = ThemeResources.CreateDialog(owner);
        dialog.Title = state.Title;
        dialog.Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        dialog.PrimaryButtonText = OpenCodeRollbackCopy.ConfirmationRestoreFiles;
        dialog.SecondaryButtonText = state.CanKeepFiles ? OpenCodeRollbackCopy.ConfirmationKeepFiles : string.Empty;
        dialog.CloseButtonText = OpenCodeRollbackCopy.ConfirmationCancel;
        dialog.DefaultButton = state.ConfirmIsDefault ? ContentDialogButton.Primary : ContentDialogButton.None;
        dialog.Style = OpenCodeInteractionUi.TryStyle("DefaultContentDialogStyle");
        AutomationProperties.SetAutomationId(dialog, "OpenCodeRollbackConfirmationDialog");
        bool closingOrFinished = false;
        void FinishClosing() { closingOrFinished = true; state.Finish(); }
        dialog.CloseButtonClick += (_, _) => FinishClosing();
        dialog.Closing += (_, _) => FinishClosing();
        dialog.PrimaryButtonClick += (_, args) => { if (!state.TryChoose(SessionRevertFileChoice.RestoreFiles)) args.Cancel = true; };
        dialog.SecondaryButtonClick += (_, args) => { if (!state.TryChoose(SessionRevertFileChoice.KeepFiles)) args.Cancel = true; };
        using var registration = cancellation.Register(() =>
        {
            if (!state.MarkStale()) return;
            dispatcher.TryEnqueue(() =>
            {
                if (closingOrFinished) return;
                try { dialog.Hide(); } catch (Exception) { /* Already closed. */ }
            });
        });
        try
        {
            using var airspace = NativeUiAirspace.Begin(owner.Content, snapshot: true);
            await dialog.ShowAsync();
            return state.Finish();
        }
        catch (Exception) { return state.Finish(); }
        finally { closingOrFinished = true; }
    }
}
