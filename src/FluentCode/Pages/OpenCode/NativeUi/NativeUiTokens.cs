// SPDX-License-Identifier: GPL-3.0-or-later
// The values a native card is drawn with, by role. A colour here is the key of a stock WinUI theme resource, so it
// follows the theme, the accent and high contrast by itself; the chart palette is the one fixed set.
// No WinUI type on purpose: tests/native-ui compiles this file and checks the values by running them, and the
// layout's estimates read the same values without a XAML tree.
// Beside the values there is one rule that reads a card's model: which Grid is a keypad. (The rule that chooses a
// distance for two neighbouring blocks is the layout's: NativeUiDefaultMetrics.Gap.)
using System.Collections.Generic;
using System.Globalization;
using FluentCode.Services.NativeUi;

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

    // ---------------------------------------------------------------- surface roles
    // Two-tier WinUI 3 Fluent card hierarchy using stock ThemeResources only (never hard-coded colours), so Light,
    // Dark and High Contrast follow Windows 11 card surfaces automatically and match Home/Settings/Overlay cards.

    /// <summary>Outer card surface fill.</summary>
    internal const string CardSurfaceBackground = "CardBackgroundFillColorDefaultBrush";
    /// <summary>Outer card 1px hairline border.</summary>
    internal const string CardSurfaceBorder = "CardStrokeColorDefaultBrush";
    /// <summary>Nested soft card fill: a quieter secondary surface separated from the outer card.</summary>
    internal const string NestedSoftBackground = "CardBackgroundFillColorSecondaryBrush";
    /// <summary>Nested soft card 1px hairline border (also preserves delineation in High Contrast).</summary>
    internal const string NestedSoftBorder = "CardStrokeColorDefaultBrush";
    /// <summary>Nested outline/solid card 1px hairline border.</summary>
    internal const string NestedOutlineBorder = "ControlStrokeColorDefaultBrush";
    /// <summary>Table column header strip fill.</summary>
    internal const string TableHeaderBackground = "SubtleFillColorSecondaryBrush";
    /// <summary>Nested card corner radius in DIP (concentric inside the 8 DIP outer OverlayCornerRadius).</summary>
    internal const double NestedCardRadius = 6;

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

    // ---------------------------------------------------------------- spacing
    // Six distances on a grid of 4, each for one kind of closeness. Every one is a whole number of device pixels
    // at 125, 150 and 175 %. The distance between two blocks of a stack whose card gives no `gap` is chosen from
    // these by what the two blocks are: the pair table, NativeUiDefaultMetrics.Gap (Layout/NativeUiMetrics.cs).
    // A `gap` the card gives is in units of 4 as before (NativeUiTheme.Gap) and is not read from here.

    /// <summary>s0: nothing. Two check boxes, whose rows are 32 high already.</summary>
    internal const int SpaceNone = 0;
    /// <summary>s1, tight: a title and its subtitle.</summary>
    internal const int SpaceTight = 4;
    /// <summary>s2, inner: a label and what it names; two paragraphs.</summary>
    internal const int SpaceInner = 8;
    /// <summary>s3, group: a title and the first block under it; blocks inside a Card in the card; a Divider and its neighbours.</summary>
    internal const int SpaceGroup = 12;
    /// <summary>s4, field: two fields; two blocks at the card's own level; a table, chart or picture and its neighbours; the closing note.</summary>
    internal const int SpaceField = 16;
    /// <summary>s6, section: before a section's label; the fields and the buttons that send them.</summary>
    internal const int SpaceSection = 24;

    // ---------------------------------------------------------------- control metrics
    // A control is 32 high. A button's height is its minimum height, and its padding leaves room under it for a
    // whole line of its text step and for its border at any display scale (at 150 % a border of 1 is drawn two
    // pixels wide). The sum never decides, so a button is exactly 24, 32 or 40 whatever it holds. The stock
    // paddings of the default and the large button (11,5,11,6 and 16,9,16,10) fit a natural 14px line with less
    // than half a DIP to spare; one less above and below leaves the label exactly where the stock button has it,
    // because a button centres what it holds.
    //
    // These are the only sizes a button has. What the layout estimates before anything is measured (the height a
    // leaf is given, the width of a button in a table's plan and in the card's width class) is read from here too:
    // Layout/NativeUiMetrics.cs, Services/NativeUi/NativeUiTableLayout.cs, Layout/NativeUiCardWidth.cs.

    /// <summary>Left, top, right and bottom of a padding, in DIP.</summary>
    internal readonly record struct Inset(double Left, double Top, double Right, double Bottom);
    /// <summary>The height of a control.</summary>
    internal const double ControlHeight = 32;
    /// <summary>The outline of a button, each side: the stock button's own border, which the theme leaves as it is.</summary>
    internal const double ButtonStroke = 1;
    /// <summary>One size of the Button component: its height, its padding, the step of its label, its icon, and the gap between icon and label.</summary>
    internal readonly record struct ButtonSize(double Height, Inset Padding, TypeStep Text, double Icon, double IconGap)
    {
        /// <summary>How much wider the button is than its label: its padding and outline, and its icon with the gap after it.</summary>
        internal double Around(bool icon) => Padding.Left + Padding.Right + 2 * ButtonStroke + (icon ? Icon + IconGap : 0);
    }
    internal static readonly ButtonSize ButtonSmall = new(24, new(8, 2, 8, 3), Caption, 12, 6);
    internal static readonly ButtonSize ButtonDefault = new(ControlHeight, new(11, 4, 11, 5), Body, 16, 8);
    internal static readonly ButtonSize ButtonLarge = new(40, new(16, 8, 16, 9), Body, 16, 8);
    /// <summary>
    /// A key of a keypad: as high as a large button, whatever its width. Its cell gives it its width, so its own
    /// padding only keeps a label off the border in a narrow cell.
    /// </summary>
    internal static readonly ButtonSize ButtonKey = new(40, new(4, 8, 4, 9), Body, 16, 8);
    /// <summary>The size of a Button or an IconButton: the size the card names, else a key's in a keypad, else the control height.</summary>
    internal static ButtonSize ButtonOf(string size, bool key = false) => size switch
    {
        "sm" => ButtonSmall,
        "lg" => ButtonLarge,
        "" when key => ButtonKey,
        _ => ButtonDefault,
    };
    /// <summary>
    /// The padding of a stock button around a line of body text of the ramp (the Popover's trigger, a place of the
    /// Map), with the control height as its minimum height. Two more below than above put the baseline where a
    /// stock button has its label's, 21 below its top.
    /// </summary>
    internal static readonly Inset TextButtonPadding = new(11, 3, 11, 5);

    /// <summary>
    /// Whether a container is a keypad: a Grid that holds nothing but keys. A key is a Button without a size and
    /// without an icon whose label is one or two characters. It is read from the model, so nothing has to be
    /// measured to know it; a short label anywhere else (确定, OK) is an ordinary button.
    /// </summary>
    internal static bool Keypad(NativeUiElement container)
    {
        var keys = 0;
        return container.TypeName == "Grid" && Keys(container.Props.GetValueOrDefault("children"), ref keys) && keys > 0;
    }
    private static bool Keys(object? value, ref int keys)
    {
        if (value is IReadOnlyList<object?> list)
        {
            foreach (var item in list) if (!Keys(item, ref keys)) return false;
            return true;
        }
        if (value is not NativeUiElement { TypeName: "Button" } button) return value is null;
        if (NativeUiValues.Text(button.Props.GetValueOrDefault("size")).Length > 0 || NativeUiValues.Text(button.Props.GetValueOrDefault("icon")).Length > 0) return false;
        if (new StringInfo(NativeUiValues.Text(button.Props.GetValueOrDefault("label"))).LengthInTextElements is not (1 or 2)) return false;
        keys++; return true;
    }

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
