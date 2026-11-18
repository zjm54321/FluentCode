// SPDX-License-Identifier: GPL-3.0-or-later
// The values a native card is drawn with, by role. A colour here is the key of a stock WinUI theme resource, so it
// follows the theme, the accent and high contrast by itself; the chart palette is the one fixed set.
// No WinUI type on purpose: tests/native-ui compiles this file and checks the values by running them.
namespace FluentCode.Pages.OpenCode;

internal static class NativeUiTokens
{
    // ---------------------------------------------------------------- colour roles
    // On a card the accent means two things only: "selected" and "the one main action". The status colours
    // (success, caution, critical) are Windows' own and never follow the accent. "info" is neutral: Windows can
    // switch to a red accent in the evening, and an accent-coloured "info" then reads as "danger".

    /// <summary>Text, icon and drawn line of the colour token "info".</summary>
    internal const string InfoText = "TextFillColorSecondaryBrush";
    /// <summary>Background of the colour token "info".</summary>
    internal const string InfoFill = "SystemFillColorNeutralBackgroundBrush";
    /// <summary>The bar at the left of a Quote.</summary>
    internal const string QuoteBar = "TextFillColorTertiaryBrush";
    /// <summary>The border of a tile that is selected.</summary>
    internal const string SelectedStroke = "AccentFillColorDefaultBrush";

    // ---------------------------------------------------------------- chart palette
    // Fixed, as #AARRGGBB: a series keeps its colour whatever the accent is, so the first series is never red
    // because Windows is. Every colour is at least 3:1 against the card's own fill in its theme (light #FFFFFF,
    // dark #2C2C2C). The same six also paint the colour tokens chart1 to chart6, purple (slot 4) and pink (slot 5).

    internal const int ChartSlots = 6;
    private static readonly string[] ChartLight = { "#FF0F6CBD", "#FF038387", "#FFCA5010", "#FF8764B8", "#FFC239B3", "#FF8A8A8A" };
    private static readonly string[] ChartDark = { "#FF479EF5", "#FF00B7C3", "#FFF7894A", "#FFB4A0FF", "#FFEE8BDD", "#FF9D9D9D" };

    /// <summary>The colour of a series by its 0-based index; the seventh series starts again at the first colour.</summary>
    internal static string Chart(int index, bool light) => (light ? ChartLight : ChartDark)[((index % ChartSlots) + ChartSlots) % ChartSlots];
}
