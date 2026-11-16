using System;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace FluentCode.Pages.OpenCode;

/// <summary>
/// Stock <see cref="CommandBar"/> rows for the floating cards (browser toolbar, terminal header tools) at each card's own
/// metrics. Nothing is re-templated: the numbers are the instance resources the stock template reads (the same keys the
/// stock MediaTransportControls template sets on its CommandBar), plus one implicit AppBarButton style for the width.
/// </summary>
internal static class OpenCodeToolBar
{
    /// <summary>Width of the stock overflow ("…") button, AppBarExpandButtonThemeWidth.</summary>
    internal const double OverflowButtonWidth = 48;

    /// <summary>
    /// A CommandBar whose icon-only commands show a <paramref name="plateWidth"/> × <paramref name="height"/> hover plate with
    /// <paramref name="gap"/> DIP between plates and a <paramref name="glyph"/>-DIP icon; each command is plate + gap wide.
    /// </summary>
    internal static CommandBar Create(double height, double plateWidth, double gap, double glyph)
    {
        string Number(double value) => value.ToString(CultureInfo.InvariantCulture);
        var inset = (height - glyph) / 2;
        var bar = new CommandBar
        {
            DefaultLabelPosition = CommandBarDefaultLabelPosition.Collapsed,
            // The stock 4-DIP left padding belongs to CommandBar.Content, which these rows do not use.
            Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            // The card surface shows through in every theme (the stock high-contrast brush is a filled plate).
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        // The width is a style setter, not a local value: the stock overflow menu restyles a command that moves into it
        // (full menu width), which a local Width would defeat. Clicks keep moving focus to the command, as the Buttons did.
        bar.Resources = (ResourceDictionary)XamlReader.Load(
            "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">"
            + "<x:Double x:Key=\"AppBarThemeCompactHeight\">" + Number(height) + "</x:Double>"
            + "<x:Double x:Key=\"AppBarButtonContentHeight\">" + Number(glyph) + "</x:Double>"
            + "<Thickness x:Key=\"AppBarButtonContentViewboxCollapsedMargin\">0," + Number(inset) + ",0," + Number(inset) + "</Thickness>"
            + "<Thickness x:Key=\"AppBarButtonInnerBorderMargin\">" + Number(gap / 2) + ",0," + Number(gap / 2) + ",0</Thickness>"
            + "<x:Double x:Key=\"AppBarMoreButtonColumnMinWidth\">0</x:Double>"
            + "<Style TargetType=\"AppBarButton\" BasedOn=\"{StaticResource DefaultAppBarButtonStyle}\">"
            + "<Setter Property=\"Width\" Value=\"" + Number(plateWidth + gap) + "\"/><Setter Property=\"AllowFocusOnInteraction\" Value=\"True\"/></Style>"
            + "</ResourceDictionary>");
        return bar;
    }

    /// <summary>
    /// Icon-only command. <paramref name="name"/> stays the accessible name and the tooltip; <paramref name="label"/> and
    /// <paramref name="shortcut"/> are what the stock overflow menu shows once the row is too narrow for the command.
    /// <paramref name="overflowOrder"/> 1 leaves the row first; 0 leaves only after every numbered command has.
    /// </summary>
    internal static AppBarButton Command(string glyph, double glyphSize, string name, string label, string? shortcut = null, int overflowOrder = 0)
    {
        var button = new AppBarButton { Icon = new FontIcon { Glyph = glyph, FontSize = glyphSize }, Label = label, DynamicOverflowOrder = overflowOrder };
        if (shortcut is not null) button.KeyboardAcceleratorTextOverride = shortcut;
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        return button;
    }

    /// <summary>The glyph of a <see cref="Command"/>, for in-place result feedback (the stock template shows Icon, not Content).</summary>
    internal static FontIcon Glyph(AppBarButton button) => (FontIcon)button.Icon;

    /// <summary>Stock separator drawn as today's divider: 1 DIP wide, <paramref name="lineHeight"/> high, <paramref name="side"/> DIP free on each side.</summary>
    internal static AppBarSeparator Separator(double barHeight, double lineHeight, double side)
        => new() { Padding = new Thickness(side, (barHeight - lineHeight) / 2, side, (barHeight - lineHeight) / 2) };

    /// <summary>
    /// Width left for the row once <paramref name="reserved"/> DIP are kept for everything beside it. Below its natural
    /// width the stock control moves commands behind its own "…" button; the floor keeps one command and that button.
    /// </summary>
    internal static double MaxWidth(double hostWidth, double reserved, double commandWidth)
        => Math.Max(commandWidth + OverflowButtonWidth, hostWidth - reserved);
}
