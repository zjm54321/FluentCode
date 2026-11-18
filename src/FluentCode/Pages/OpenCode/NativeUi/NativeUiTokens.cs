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

    // ---------------------------------------------------------------- type ramp
    // Windows' own ramp and no size outside it. A line of text is exactly as high as its step says (16, 20, 24, 28,
    // 36, 52) whatever face a glyph falls back to, so a block of text keeps the 4 grid.

    /// <summary>One step of the ramp: the stock text style it starts from, its size, its line height, and whether it is a heading.</summary>
    internal readonly record struct TypeStep(string Style, double Size, double Line, bool Heading);

    internal static readonly TypeStep Caption = new("CaptionTextBlockStyle", 12, 16, false);
    internal static readonly TypeStep Body = new("BodyTextBlockStyle", 14, 20, false);
    internal static readonly TypeStep BodyStrong = new("BodyStrongTextBlockStyle", 14, 20, true);
    internal static readonly TypeStep BodyLarge = new("BodyLargeTextBlockStyle", 18, 24, false);
    internal static readonly TypeStep Subtitle = new("SubtitleTextBlockStyle", 20, 28, true);
    internal static readonly TypeStep Title = new("TitleTextBlockStyle", 28, 36, true);
    internal static readonly TypeStep TitleLarge = new("TitleLargeTextBlockStyle", 40, 52, true);

    /// <summary>The step of a Title by its <c>size</c>. A card title has one size (md and lg are the same step) and nothing is larger than 40: 68 does not fit a card.</summary>
    internal static TypeStep TitleStep(string size) => size switch { "3xl" or "2xl" => TitleLarge, "xl" => Title, "sm" => BodyStrong, _ => Subtitle };
    /// <summary>The step of a Text by its <c>size</c>.</summary>
    internal static TypeStep TextStep(string size) => size switch { "xs" or "sm" => Caption, "lg" => BodyLarge, _ => Body };

    // ---------------------------------------------------------------- strong text
    // One weight for a heading in both scripts. Measured (docs/native-ui.md, "Type"): asked for SemiBold, WinUI draws
    // a Chinese glyph with Microsoft YaHei UI Regular and a simulated bold that fades as the size grows, beside a
    // real semibold Latin face, so a large title is thin Chinese next to heavy digits. From weight 650 up it draws
    // the real Microsoft YaHei UI Bold.

    /// <summary>How strong text is drawn: the weight asked for and, while the app's body font is its default, the family named.</summary>
    internal readonly record struct Strong(string Name, int Weight, string? Family);
    /// <summary>Windows 11's display face, its predecessor where that is missing (Windows 10), and the Chinese face by name.</summary>
    internal const string StrongFamily = "Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI";
    /// <summary>What ships until the owner has picked from the candidates (decision D5).</summary>
    internal const string StrongDefault = "a";
    /// <summary>
    /// The candidates by name; an unknown name is the default. a: bold, both faces real, Latin a little heavier than
    /// Chinese. b: semibold with the family named; Chinese stays simulated. c: 650, both faces real and equal in
    /// weight where Segoe UI Variable exists. regular: no weight, a heading is carried by its size. stock: what
    /// 1.2611.26 drew.
    /// </summary>
    internal static Strong StrongOf(string? name) => (name ?? "").Trim().ToLowerInvariant() switch
    {
        "a" => new("a", 700, StrongFamily),
        "b" => new("b", 600, StrongFamily),
        "c" => new("c", 650, StrongFamily),
        "regular" => new("regular", 400, null),
        "stock" => new("stock", 600, null),
        _ => StrongOf(StrongDefault),
    };

    // ---------------------------------------------------------------- control metrics
    // A control is 32 high. (The sizes of the Button component follow with the buttons.)

    /// <summary>Left, top, right and bottom of a padding, in DIP.</summary>
    internal readonly record struct Inset(double Left, double Top, double Right, double Bottom);
    /// <summary>The height of a control.</summary>
    internal const double ControlHeight = 32;
    /// <summary>
    /// The padding of a stock button around a line of body text of the ramp. The stock padding, 11,5,11,6, is made
    /// for the 19 a natural 14px line is high and gives a control of 32; around a line of 20 it would give 33. One
    /// less above keeps the control at 32 and the baseline where the stock button has it, 21 below its top.
    /// </summary>
    internal static readonly Inset TextButtonPadding = new(11, 4, 11, 6);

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
