using System;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;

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
    /// Room the bar keeps around its plates, so the stock keyboard focus rectangle (3 DIP outside a plate) lies inside
    /// the bar: the stock template clips the bar to its own bounds, and a focus rectangle is pulled inside such a clip.
    /// 4, not 3: the bar's height must be a whole number of pixels at 125 % and 175 % (48 and 40 are, 46 and 38 are not).
    /// The stock bar shows its "…" button as soon as its content, rounded to pixels, differs from its compact height.
    /// </summary>
    private const double FocusRoom = 4;

    /// <summary>
    /// A CommandBar whose icon-only commands show a <paramref name="plateWidth"/> × <paramref name="height"/> hover plate with
    /// <paramref name="gap"/> DIP between plates and a <paramref name="glyph"/>-DIP icon; each command is plate + gap wide.
    /// The bar itself is <see cref="FocusRoom"/> larger than its plates on every side; callers take that off with margins.
    /// </summary>
    internal static CommandBar Create(double height, double plateWidth, double gap, double glyph)
    {
        string Number(double value) => value.ToString(CultureInfo.InvariantCulture);
        // The glyph's box and its two margins are rounded to pixels separately and then added. Unless both are whole pixels
        // at 125 % (multiples of 4 DIP), that sum can round one pixel above the bar's height, and the stock bar then shows
        // its "…" button. 0.2 DIP less on each side keeps the sum at or below the bar's height at every scale.
        var trim = glyph % 4 == 0 && (height - glyph) % 4 == 0 ? 0 : 0.2;
        var inset = (height - glyph) / 2 + FocusRoom - trim;
        var side = FocusRoom - gap / 2; // The first and last plate already stand gap / 2 inside their command.
        var bar = new CommandBar
        {
            DefaultLabelPosition = CommandBarDefaultLabelPosition.Collapsed,
            // The stock 4-DIP left padding belongs to CommandBar.Content, which these rows do not use; what is left is focus room.
            Padding = new Thickness(side, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            // No fill: the card surface shows through in every theme (the stock high-contrast brush is a filled plate), and
            // the focus room around the plates takes no clicks, so a bar that reaches into its neighbour's edge covers nothing.
            Background = null,
        };
        // The width is a style setter, not a local value: the stock overflow menu restyles a command that moves into it
        // (full menu width), which a local Width would defeat. Clicks keep moving focus to the command, as the Buttons did.
        // A command with a Flyout shows no chevron over its icon: the Buttons these commands replace had none.
        bar.Resources = (ResourceDictionary)XamlReader.Load(
            "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">"
            + "<x:Double x:Key=\"AppBarThemeCompactHeight\">" + Number(height + 2 * FocusRoom) + "</x:Double>"
            + "<x:Double x:Key=\"AppBarButtonContentHeight\">" + Number(glyph) + "</x:Double>"
            + "<Thickness x:Key=\"AppBarButtonContentViewboxCollapsedMargin\">0," + Number(inset) + ",0," + Number(inset) + "</Thickness>"
            + "<Thickness x:Key=\"AppBarButtonInnerBorderMargin\">" + Number(gap / 2) + "," + Number(FocusRoom) + "," + Number(gap / 2) + "," + Number(FocusRoom) + "</Thickness>"
            + "<x:Double x:Key=\"AppBarMoreButtonColumnMinWidth\">" + Number(side) + "</x:Double>"
            + "<Visibility x:Key=\"AppBarButtonHasFlyoutChevronVisibility\">Collapsed</Visibility>"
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

    /// <summary>
    /// Stock separator drawn as today's divider: 1 DIP wide, <paramref name="lineHeight"/> high and centred on the plates
    /// of a bar made with that <paramref name="plateHeight"/>, with <paramref name="side"/> DIP free on each side.
    /// </summary>
    internal static AppBarSeparator Separator(double plateHeight, double lineHeight, double side)
    {
        var inset = (plateHeight - lineHeight) / 2 + FocusRoom;
        return new() { Padding = new Thickness(side, inset, side, inset) };
    }

    /// <summary>
    /// Width left for the row once <paramref name="reserved"/> DIP are kept for everything beside it. Below its natural
    /// width the stock control moves commands behind its own "…" button. The floor keeps <paramref name="keptWidth"/>
    /// (the last command, with the separator before it when there is one) beside that button and the bar's focus room.
    /// </summary>
    internal static double MaxWidth(double hostWidth, double reserved, double keptWidth)
        => Math.Max(2 * FocusRoom + keptWidth + OverflowButtonWidth, hostWidth - reserved);
}
