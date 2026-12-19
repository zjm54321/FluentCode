using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentCode.Services.Appearance;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace FluentCode.Pages.OpenCode;

/// <summary>Returns only after the native dialog has closed. The caller owns command execution.</summary>
internal static class OpenCodeCommandPaletteDialog
{
    internal static async Task<OpenCodeCommandPaletteItem?> ShowAsync(XamlRoot owner,
        IReadOnlyList<OpenCodeCommandPaletteItem> items, string title = "命令面板")
    {
        var search = new TextBox { PlaceholderText = "输入命令或关键词…" };
        AutomationProperties.SetAutomationId(search, "OpenCodeCommandPaletteSearch");
        AutomationProperties.SetName(search, "搜索命令");
        var list = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = true,
            MaxHeight = Math.Max(80, Math.Min(400, owner.Size.Height - 200)),
        };
        AutomationProperties.SetAutomationId(list, "OpenCodeCommandPaletteResults");
        AutomationProperties.SetName(list, "可用命令");
        var empty = new TextBlock
        {
            Text = "没有匹配的命令", HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 24, 0, 24),
        };
        OpenCodeToolTheme.Apply(empty, OpenCodeToolTheme.Text("TextFillColorSecondaryBrush"));
        var results = new Grid { Children = { list, empty } };
        var body = new Grid
        {
            Width = Math.Max(1, Math.Min(520, owner.Size.Width - 96)), RowSpacing = 8,
            RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = new GridLength(1, GridUnitType.Star) } },
            Children = { search, results },
        };
        Grid.SetRow(results, 1);
        var dialog = ThemeResources.CreateDialog(owner);
        dialog.Title = title;
        dialog.Content = body;
        dialog.CloseButtonText = "取消";
        dialog.DefaultButton = ContentDialogButton.None;
        dialog.Style = OpenCodeInteractionUi.TryStyle("DefaultContentDialogStyle");
        OpenCodeCommandPaletteItem? chosen = null;
        var closing = false;
        void Choose(OpenCodeCommandPaletteItem? item)
        {
            if (closing || item is null) return;
            closing = true;
            chosen = item;
            dialog.Hide(); // Never invoke from a key/click callback: ShowAsync must finish first.
        }
        void Filter()
        {
            list.Items.Clear();
            foreach (var item in OpenCodeCommandPalette.FilterAndRank(items, search.Text))
                list.Items.Add(Row(item));
            empty.Visibility = list.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            list.Visibility = list.Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            list.SelectedIndex = list.Items.Count == 0 ? -1 : 0;
            if (list.SelectedItem is { } selected) list.ScrollIntoView(selected);
        }
        search.TextChanged += (_, _) => Filter();
        search.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is VirtualKey.Down or VirtualKey.Up)
            {
                e.Handled = true;
                list.SelectedIndex = OpenCodeCommandPalette.CycleIndex(list.Items.Count, list.SelectedIndex,
                    e.Key == VirtualKey.Down ? 1 : -1);
                if (list.SelectedItem is { } selected) list.ScrollIntoView(selected);
            }
        };
        void KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                Choose((list.SelectedItem as ListViewItem)?.Tag as OpenCodeCommandPaletteItem);
            }
            else if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                closing = true;
                dialog.Hide();
            }
        }
        search.PreviewKeyDown += KeyDown;
        list.PreviewKeyDown += KeyDown;
        list.ItemClick += (_, e) => Choose((e.ClickedItem as ListViewItem)?.Tag as OpenCodeCommandPaletteItem);
        dialog.Opened += (_, _) => search.Focus(FocusState.Programmatic);
        Filter();
        using (NativeUiAirspace.Begin(owner.Content))
            await dialog.ShowAsync();
        return chosen;
    }

    private static ListViewItem Row(OpenCodeCommandPaletteItem item)
    {
        var grid = new Grid
        {
            ColumnSpacing = 10,
            ColumnDefinitions = { new() { Width = new GridLength(16) }, new() { Width = new GridLength(1, GridUnitType.Star) },
                new() { Width = GridLength.Auto } },
        };
        var icon = new FontIcon { Glyph = item.Glyph, FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        OpenCodeToolTheme.Apply(icon, OpenCodeToolTheme.Icon("TextFillColorSecondaryBrush"));
        grid.Children.Add(icon);
        var labels = new StackPanel { Spacing = 2 };
        labels.Children.Add(new TextBlock { Text = item.Title, TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis });
        if (!string.IsNullOrEmpty(item.Detail))
        {
            var detail = new TextBlock { Text = item.Detail, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
            OpenCodeToolTheme.Apply(detail, OpenCodeToolTheme.Text("TextFillColorSecondaryBrush"));
            labels.Children.Add(detail);
        }
        Grid.SetColumn(labels, 1);
        grid.Children.Add(labels);
        var trailing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var category = new TextBlock { Text = item.Category, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        OpenCodeToolTheme.Apply(category, OpenCodeToolTheme.Text("TextFillColorSecondaryBrush"));
        trailing.Children.Add(category);
        if (item.Shortcut is { Length: > 0 } shortcut)
        {
            var text = new TextBlock { Text = shortcut, FontSize = 11 };
            OpenCodeToolTheme.Apply(text, OpenCodeToolTheme.Text("TextFillColorSecondaryBrush"));
            var pill = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 2, 6, 2), Child = text };
            OpenCodeToolTheme.Apply(pill, OpenCodeToolTheme.Border("ControlFillColorSecondaryBrush"));
            trailing.Children.Add(pill);
        }
        Grid.SetColumn(trailing, 2);
        grid.Children.Add(trailing);
        var row = new ListViewItem { Tag = item, Content = grid, MinHeight = 38, Padding = new Thickness(10, 6, 10, 6),
            HorizontalContentAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(row, "OpenCodeCommandPaletteItem." + item.Id);
        AutomationProperties.SetName(row, item.Title + "，" + item.Category + (item.Detail is { Length: > 0 } ? "，" + item.Detail : ""));
        return row;
    }
}
