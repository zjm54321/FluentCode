// SPDX-License-Identifier: GPL-3.0-or-later
// How a native Table shares its width between its columns. WinUI-free, so the native-ui runner executes it
// (tests/native-ui/run.ps1 compiles this folder). The renderer hands the result to WinUI.TableView 1.5.1; the facts
// about that control quoted below are from its source at the packaged commit 6de5f1c (w-ahmad/WinUI.TableView).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Tokens = FluentCode.Pages.OpenCode.NativeUiTokens;

namespace FluentCode.Services.NativeUi;

/// <summary>
/// The rule, in the order it is applied:
/// <list type="number">
/// <item>Rows are as tall as their tallest cell, so text that does not fit on one line wraps instead of being cut.</item>
/// <item>A column of numbers, badges or other components is as wide as its content: the control measures the real
/// cells (<c>Auto</c>), so nothing in it is ever cut or wrapped. It is never wider than that either.</item>
/// <item>When every column fits at the width it would like, every column is as wide as its content and the table
/// is as wide as its columns: it does not fill the card, and no column is stretched. A text column would like its
/// text on one line, but no more than <see cref="Cap"/>; longer text wraps inside that.</item>
/// <item>When they do not fit, the table fills what it is offered: short text columns keep their one line and the long ones share what is left, again
/// in proportion to their text, each at least <see cref="Floor"/> wide. A text column counts as short while giving
/// it its full width still leaves the longer ones at least an equal share.</item>
/// <item>Only when even that is not enough the columns keep their minimum and the control scrolls sideways.</item>
/// <item>The width the rule plans for is the one the table's parent offers, never the table's own: a table whose
/// width comes from its columns would otherwise change the width that the plan was made for. A parent that offers
/// no limit (a Row, a Box laid out as a row) gets the plan of item 3.</item>
/// </list>
/// A column the user resized is not planned again: it keeps its width and the others share the rest.
/// The widths of text are estimated from the characters, not measured: the estimate decides who is short, who is
/// long and in which proportion the long ones share. It never sets the width of something that cannot wrap.
/// </summary>
internal static class NativeUiTableLayout
{
    /// <summary>The control leaves this much of its width unused: <c>availableWidth = TableView.ActualWidth - 32</c> (src/TableViewHeaderRow.cs:292).</summary>
    internal const double Slack = 32;
    /// <summary>
    /// What a cell adds around its content: the 2 DIP selection border on each side (src/Themes/Resources.xaml:25,
    /// added in src/TableViewCell.cs:160-161 and taken off again in :181-182). The cell style has no padding of its own.
    /// </summary>
    internal const double CellChrome = 4;
    /// <summary>The narrowest a wrapping text column gets: about five Chinese characters or ten Latin letters per line.</summary>
    internal const double Floor = 96;
    /// <summary>The widest a text column asks for: about 21 Chinese characters on a line. Longer text wraps.</summary>
    internal const double Cap = 320;
    /// <summary>One line of body text (20) plus the padding above and below it.</summary>
    internal const double RowMinHeight = 36;
    /// <summary>
    /// Above and below a cell's content. Text gets 8, so one line makes the 36 DIP row and every further line adds 20.
    /// A component (badge, button) gets 2: it is centred in the row and only makes it taller when it is taller than 32.
    /// </summary>
    internal static double PadY(bool component) => component ? 2 : 8;
    /// <summary>Up to this many rows a table shows all of them, whatever their height; more rows scroll inside <see cref="CappedHeight"/>.</summary>
    internal const int UncappedRows = 12;
    internal const double CappedHeight = 480;
    /// <summary>Room for the sort arrow a header shows once its column is sorted (10 DIP glyph, src/Themes/TableViewColumnHeader.xaml:112-114).</summary>
    private const double SortArrow = 14;

    /// <summary>
    /// A column as wide as its content gives each cell exactly the width its content asked for, and the control measures
    /// the content again inside that width. At a display scale that is not a whole number a control can then find the
    /// width it asked for too small: at 125% a badge asks for 91.2 DIP (its text 73.6 and 17.6 of padding and outline,
    /// both on the pixel grid) but takes 18 off what it is given before measuring its text, which leaves 73.2 for a text
    /// 73.44 wide, and the text is cut with an ellipsis. Content that cannot wrap is therefore measured with this much
    /// more room than its cell has and laid out at the width it asked for. Nothing moves and no column is wider.
    /// </summary>
    internal const double RoundingSlack = 2;
    /// <summary>Whether a cell's content breaks into lines when it is narrower than its text: plain values and text components.</summary>
    internal static bool Wraps(object? value) => Content(value).Wraps;

    internal static double MaxHeight(int rows) => rows <= UncappedRows ? double.PositiveInfinity : CappedHeight;
    internal static double PadLeft(int column) => column == 0 ? 16 : 12;
    internal static double PadRight(int column, int columns) => column == columns - 1 ? 16 : 12;

    internal enum Kind { Text, Number, Box }
    /// <param name="Natural">Estimated width of the column with every cell on one line, padding included.</param>
    /// <param name="Floor">The least a wrapping column may get.</param>
    /// <param name="Taken">Set for a column the user resized: the width it keeps. Such a column is not planned.</param>
    internal readonly record struct Spec(Kind Kind, double Natural, double Floor, double? Taken = null);
    /// <summary>
    /// What to set on the column: content width (<see cref="Auto"/>, at most <see cref="Max"/> when that is not 0) or
    /// a share of the rest (<see cref="Star"/>, at least <see cref="Min"/>).
    /// </summary>
    internal readonly record struct Width(bool Planned, bool Auto, double Star, double Min, double Max = 0);
    /// <summary>The most a column asks for: a text column stops at <see cref="Cap"/>, or at the widest thing in it that cannot wrap.</summary>
    internal static double Preferred(Spec column) => column.Kind == Kind.Text ? Math.Min(column.Natural, Math.Max(Cap, column.Floor)) : column.Natural;
    /// <summary>Whether a plan leaves the table as wide as its columns: no column shares, so there is no rest to hand out.</summary>
    internal static bool Hugs(IReadOnlyList<Width> plan) => plan.All(width => !width.Planned || width.Auto);

    /// <summary>The room for the columns of a table whose parent offers it <paramref name="offer"/>; no limit stays no limit.</summary>
    internal static double Available(double offer) => double.IsFinite(offer) ? Math.Max(0, offer - Slack) : double.PositiveInfinity;

    internal static Width[] Plan(IReadOnlyList<Spec> columns, double available)
    {
        var result = new Width[columns.Count];
        var free = Math.Max(0, available) - columns.Where(column => column.Taken is not null).Sum(column => column.Taken!.Value);
        var planned = Enumerable.Range(0, columns.Count).Where(index => columns[index].Taken is null).ToArray();
        var text = planned.Where(index => columns[index].Kind == Kind.Text).OrderBy(index => columns[index].Natural).ThenBy(index => index).ToArray();
        static Width Content() => new(true, true, 0, 0);
        Width Share(int index) => new(true, false, Math.Max(1, Math.Round(columns[index].Natural)), Math.Min(columns[index].Natural, columns[index].Floor));
        foreach (var index in planned) result[index] = Content();
        if (planned.Sum(index => Preferred(columns[index])) <= free)
        {
            // Everything fits: content widths, the text columns capped. Nothing is left to share and nobody gets it.
            foreach (var index in text) result[index] = Content() with { Max = Math.Max(Cap, columns[index].Floor) };
            return result;
        }
        var left = free - planned.Where(index => columns[index].Kind != Kind.Text).Sum(index => columns[index].Natural);
        for (var position = 0; position < text.Length; position++)
        {
            var natural = columns[text[position]].Natural;
            // Sorted by width: once one column is wider than an equal share of what is left, all the following are too.
            if (natural > left / (text.Length - position)) { for (var rest = position; rest < text.Length; rest++) result[text[rest]] = Share(text[rest]); break; }
            left -= natural;
        }
        return result;
    }

    /// <summary>The text a plain cell shows: numbers with thousands separators and at most two decimals.</summary>
    internal static string CellText(object? value)
        => value is double number ? number.ToString("N2", CultureInfo.GetCultureInfo("en-US")).TrimEnd('0').TrimEnd('.') : NativeUiValues.Text(value);
    internal static bool Numeric(object? value)
        => value is double || value is string text && double.TryParse(text.Trim('$', '¥', '€', '£', '%').Replace(",", "", StringComparison.Ordinal), NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    /// <summary>Describes one column from its header and the values of its cells.</summary>
    internal static Spec Measure(string header, IEnumerable<object?> cells, int column, int columns)
    {
        var pad = PadLeft(column) + PadRight(column, columns) + CellChrome;
        double natural = TextWidth(header, 12) * Semibold + SortArrow, box = 0; bool words = false, numbers = false, boxes = false;
        foreach (var cell in cells)
        {
            if (cell is null) continue;
            var (width, wraps) = Content(cell);
            natural = Math.Max(natural, width);
            if (!wraps) { boxes = true; box = Math.Max(box, width); }
            else if (Numeric(cell)) numbers = true;
            else if (width > 0) words = true;
        }
        var kind = words ? Kind.Text : boxes || !numbers ? Kind.Box : Kind.Number;
        // A wrapping column still has to hold its widest thing that cannot wrap (a badge among sentences).
        return new(kind, Math.Ceiling(natural * Margin + pad), Math.Ceiling(Math.Max(Floor, box * Margin + pad)));
    }

    private const double Semibold = 1.08;
    /// <summary>Estimates run a little wide, so a column judged to fit on one line does.</summary>
    private const double Margin = 1.05;

    // The estimated one-line width of a cell's content and whether it can wrap. The card's width class reads it too
    // (NativeUiCardWidth), so a text has one estimate.
    internal static (double Width, bool Wraps) Content(object? value)
    {
        if (value is not NativeUiElement element) return (TextWidth(CellText(value), 14), true);
        string Prop(string name) => NativeUiValues.Text(element.Props.GetValueOrDefault(name));
        switch (element.TypeName)
        {
            // The pill: 12 DIP semibold text, 8 DIP padding and a 1 DIP outline on each side (App.xaml, AppPillTextBadgeStyle).
            case "Badge": return (TextWidth(Prop("text"), 12) * Semibold + 18 + (Prop("icon").Length > 0 ? 18 : 0), false);
            case "Text":
                var size = Prop("size") switch { "xs" or "sm" => 12d, "lg" => 18d, _ => 14d };
                double Inline(object? part) => part switch
                {
                    IReadOnlyList<object?> list => list.Sum(Inline),
                    NativeUiElement child => Content(child).Width,
                    _ => TextWidth(NativeUiValues.Text(part), size) * (Prop("weight") is "medium" or "semibold" ? Semibold : 1),
                };
                return (Inline(element.Props.GetValueOrDefault("text")), true);
            case "Title": return (TextWidth(Prop("text"), Tokens.TitleStep(Prop("size")).Size) * Semibold, true);
            case "Caption": return (TextWidth(Prop("text"), 12), true);
            case "Label": case "Markdown": case "Quote": return (TextWidth(Prop("text"), 14), true);
            case "Math": return (TextWidth(Prop("tex"), 14), true);
            case "Icon": return (Prop("size") switch { "sm" => 14, "lg" => 24, "xl" => 32, _ => 16 }, false);
            case "IconButton": case "Button": return (Button(element), false);
            case "Link": return (TextWidth(Prop("text"), 14) + 24, false);
            case "Checkbox": return (TextWidth(Prop("label"), 14) + 28, false);
            // Anything else is sized by the control from the real cell; this number only stands in for it while planning.
            default: return (Math.Max(120, TextWidth(Prop("label") + Prop("text") + Prop("title"), 14) + 48), false);
        }
    }

    /// <summary>
    /// The width of a Button or an IconButton, from the sizes the theme draws it with (<c>NativeUiTokens.ButtonOf</c>,
    /// applied by <c>NativeUiTheme.Button</c>): an IconButton is a square of its height; a Button is its label at
    /// the size's text step with the size's padding, outline and icon around it. <paramref name="key"/>: the
    /// button is a key of a keypad, whose padding is a key's.
    /// </summary>
    internal static double Button(NativeUiElement element, bool key = false)
    {
        string Prop(string name) => NativeUiValues.Text(element.Props.GetValueOrDefault(name));
        var size = Tokens.ButtonOf(Prop("size"), key);
        return element.TypeName == "IconButton" ? size.Height : TextWidth(Prop("label"), size.Text.Size) + size.Around(Prop("icon").Length > 0);
    }

    /// <summary>
    /// The width of one line of text at a font size, from the kind of each character: an East Asian full-width
    /// character is one em in every font; the Latin classes are averages for the UI font with tabular digits.
    /// </summary>
    internal static double TextWidth(string text, double fontSize)
    {
        double widest = 0, line = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value == '\n') { widest = Math.Max(widest, line); line = 0; continue; }
            line += Em(rune);
        }
        return Math.Max(widest, line) * fontSize;
    }
    private static double Em(Rune rune)
    {
        var c = rune.Value;
        if (c < 0x80)
        {
            var ch = (char)c;
            if (ch is >= '0' and <= '9') return 0.56;
            if (ch == ' ') return 0.28;
            if (ch is 'i' or 'j' or 'l' or 'I' or '.' or ',' or ':' or ';' or '\'' or '|' or '!') return 0.27;
            if (ch is 'm' or 'w') return 0.82;
            if (ch is 'M' or 'W' or '@' or '%') return 0.9;
            if (ch is >= 'A' and <= 'Z') return 0.66;
            if (ch is >= 'a' and <= 'z') return 0.53;
            return c < 0x20 ? 0 : 0.46;
        }
        if (c >= 0x10000) return c is >= 0x20000 and <= 0x3FFFF ? 1 : 1.3; // Supplementary ideographs; otherwise emoji and symbols.
        if (c is >= 0x1100 and <= 0x115F or >= 0x2E80 and <= 0xA4CF or >= 0xAC00 and <= 0xD7A3 or >= 0xF900 and <= 0xFAFF or >= 0xFE30 and <= 0xFE4F or >= 0xFF00 and <= 0xFF60 or >= 0xFFE0 and <= 0xFFE6) return 1;
        if (c is >= 0x2600 and <= 0x27BF or >= 0x2B00 and <= 0x2BFF) return 1.3; // Symbols that are drawn by the emoji font.
        if (c is >= 0x0300 and <= 0x036F or >= 0x200B and <= 0x200F or 0xFE0E or 0xFE0F) return 0; // Combining marks, joiners, variation selectors.
        if (c is >= 0x2010 and <= 0x2027) return c is 0x2014 or 0x2026 ? 1 : 0.5; // Dashes and quotes; the em dash and the ellipsis are full width.
        return 0.6;
    }
}
