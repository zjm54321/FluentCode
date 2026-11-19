using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode.Pages.OpenCode;

/// <summary>
/// The quiet bar at the cut of the conversation while a revert is staged: how many of the user's messages are
/// withdrawn, which files were changed back (the list opens in place, so nothing floats over the page), the one
/// sentence about when 恢复 stops being possible, and the 恢复 button. It only draws
/// <see cref="OpenCodeRevertBarModel"/> and raises <see cref="RestoreRequested"/>; the page runs the same native
/// flow as /redo. No timer, no static state: it lives and dies with its page.
/// </summary>
internal sealed class OpenCodeRevertBar : Grid
{
    private readonly TextBlock _summary = OpenCodeInteractionUi.StyledText(string.Empty, OpenCodeInteractionUi.BodyStyleKey);
    private readonly HyperlinkButton _filesToggle = new() { Padding = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _note = OpenCodeInteractionUi.StyledText(string.Empty, OpenCodeInteractionUi.CaptionSubtleStyleKey);
    private readonly StackPanel _files = new() { Spacing = 2, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
    private readonly Button _restore = new() { Content = OpenCodeRollbackCopy.BarRestore, VerticalAlignment = VerticalAlignment.Top };
    private readonly ColumnDefinition _summaryColumn = new() { Width = GridLength.Auto };
    private readonly ColumnDefinition _filesColumn = new() { Width = new GridLength(1, GridUnitType.Star) };
    private string _signature = string.Empty;

    internal event EventHandler? RestoreRequested;

    internal OpenCodeRevertBar()
    {
        Visibility = Visibility.Collapsed;
        Margin = new Thickness(0, 8, 0, 12);
        AutomationProperties.SetAutomationId(this, "OpenCodeRevertBar");
        AutomationProperties.SetAutomationId(_filesToggle, "OpenCodeRevertBarFiles");
        AutomationProperties.SetAutomationId(_files, "OpenCodeRevertBarFileList");
        AutomationProperties.SetAutomationId(_restore, "OpenCodeRevertBarRestore");
        _summary.TextWrapping = TextWrapping.Wrap;
        _summary.VerticalAlignment = VerticalAlignment.Center;
        _note.TextWrapping = TextWrapping.Wrap;
        _filesToggle.Click += FilesToggle_Click;
        _restore.Click += Restore_Click;

        // Line 1: the count and, when files were changed back, the link that opens their list right below.
        var first = new Grid { ColumnSpacing = 0 };
        first.ColumnDefinitions.Add(_summaryColumn);
        first.ColumnDefinitions.Add(_filesColumn);
        first.Children.Add(_summary);
        Grid.SetColumn(_filesToggle, 1);
        _filesToggle.HorizontalAlignment = HorizontalAlignment.Left;
        first.Children.Add(_filesToggle);

        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(first);
        text.Children.Add(_note);
        text.Children.Add(_files);

        var layout = new Grid { ColumnSpacing = 12 };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.Children.Add(text);
        Grid.SetColumn(_restore, 1);
        layout.Children.Add(_restore);
        // The same quiet card chrome as the app's other in-line notes (Border is sealed, so the bar holds one).
        Children.Add(new Border
        {
            Child = layout,
            Padding = new Thickness(12, 8, 8, 8),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Style = OpenCodeInteractionUi.TryStyle("OpenCodeSubtleCardChromeStyle"),
        });
    }

    /// <summary>Null hides the bar. An unchanged model changes nothing, so an open file list stays open across refreshes.</summary>
    internal void Update(OpenCodeRevertBarModel? model)
    {
        if (model is null)
        {
            _signature = string.Empty;
            Visibility = Visibility.Collapsed;
            _files.Visibility = Visibility.Collapsed;
            return;
        }
        Visibility = Visibility.Visible;
        _restore.IsEnabled = model.CanRestore;
        ToolTipService.SetToolTip(_restore, model.RestoreHint ?? OpenCodeRollbackCopy.BarRestoreTooltip);
        AutomationProperties.SetHelpText(_restore, model.RestoreHint ?? string.Empty);
        var signature = model.Summary + "\n" + model.FilesLabel + "\n" + model.Files.Count + "/" + model.FilesNotListed + "\n"
            + string.Join("\n", System.Linq.Enumerable.Select(model.Files, file => file.Change + file.Path + file.Counts));
        if (signature == _signature) return;
        _signature = signature;
        _summary.Text = model.FilesLabel is null ? model.Summary : model.Summary + " ·";
        _note.Text = model.Note;
        AutomationProperties.SetName(this, model.AccessibleName);
        _filesToggle.Content = model.FilesLabel;
        _filesToggle.Visibility = model.FilesLabel is null ? Visibility.Collapsed : Visibility.Visible;
        // With the link, the count keeps its own width and the link follows it. Without it the sentence may be long
        // (the no-snapshot text): it takes the whole line and wraps in a narrow column.
        _summaryColumn.Width = model.FilesLabel is null ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        _filesColumn.Width = model.FilesLabel is null ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        _files.Children.Clear();
        foreach (var file in model.Files) _files.Children.Add(FileRow(file));
        if (model.FilesNotListed > 0)
            _files.Children.Add(OpenCodeInteractionUi.StyledText(OpenCodeRevertBarPresentation.NotListed(model.FilesNotListed), OpenCodeInteractionUi.CaptionSubtleStyleKey));
        if (model.FilesLabel is null) _files.Visibility = Visibility.Collapsed;
        SetFilesExpanded(_files.Visibility == Visibility.Visible);
    }

    private static Grid FileRow(OpenCodeRevertBarFile file)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var change = OpenCodeInteractionUi.StyledText(file.Change, OpenCodeInteractionUi.CaptionSubtleStyleKey);
        var path = OpenCodeInteractionUi.StyledText(file.Path, OpenCodeInteractionUi.CaptionStyleKey, selectable: true);
        path.TextTrimming = TextTrimming.CharacterEllipsis;
        path.TextWrapping = TextWrapping.NoWrap;
        ToolTipService.SetToolTip(path, file.Path);
        var counts = OpenCodeInteractionUi.StyledText(file.Counts, OpenCodeInteractionUi.CaptionSubtleStyleKey);
        Grid.SetColumn(path, 1);
        Grid.SetColumn(counts, 2);
        row.Children.Add(change);
        row.Children.Add(path);
        row.Children.Add(counts);
        AutomationProperties.SetName(row, file.Change + "，" + file.Path + "，" + file.Counts);
        return row;
    }

    private void SetFilesExpanded(bool expanded)
    {
        _files.Visibility = expanded && _filesToggle.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetHelpText(_filesToggle, _files.Visibility == Visibility.Visible ? "文件列表已展开" : "展开文件列表");
    }

    private void FilesToggle_Click(object sender, RoutedEventArgs e) => SetFilesExpanded(_files.Visibility != Visibility.Visible);

    private void Restore_Click(object sender, RoutedEventArgs e) => RestoreRequested?.Invoke(this, EventArgs.Empty);
}
