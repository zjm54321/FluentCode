// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Generic;
using FluentCode.Services.NativeUi;

namespace FluentCode.Pages.OpenCode;

// The seam between how a card is arranged and how it looks. The layout code asks these questions and never holds
// a spacing or control size of its own; the look answers them. No WinUI type appears here, so the layout rules
// and their tests compile without a XAML tree. Every number is in DIP (device-independent pixels): the layout
// code alone converts to device pixels.
//
// PROVISIONAL (2026-11-18). The shape of this interface is not settled. The stacks (Card, Col, Form), the Row and the
// Box read it; nothing outside the layout code should implement or call it yet. Two things hold whatever shape it
// takes: every value is in DIP, and every size names the outer box of the element (its border and padding
// included, its margin not).

/// <summary>Where a vertical stack sits, for the gap between two of its blocks.</summary>
internal enum NativeUiTier
{
    /// <summary>Directly in the card: the card root, or a Col that is not inside a nested Card, Box or grid cell.</summary>
    Card,
    /// <summary>Inside a nested Card, a Box or a grid cell.</summary>
    Nested,
    /// <summary>Inside a Form.</summary>
    Form,
}

/// <summary>
/// The sizes of one leaf (a text, a control, a picture). 0 means "the look fixes nothing here": for
/// <see cref="Min"/> and <see cref="Pref"/> the layout code measures the control once without a width limit, for
/// <see cref="Max"/> there is no cap, for <see cref="Height"/> the control is measured at its final width.
/// </summary>
/// <param name="Min">Smallest width at which the leaf is still usable.</param>
/// <param name="Pref">Width the leaf takes when there is room.</param>
/// <param name="Max">Widest the leaf becomes when it is told to fill.</param>
/// <param name="Height">Fixed height, for controls that have one.</param>
internal readonly record struct NativeUiLeafSize(int Min, int Pref, int Max, int Height)
{
    /// <summary>Nothing fixed: the control's own measured size is used.</summary>
    internal static NativeUiLeafSize Measured => default;
}

internal interface INativeUiMetrics
{
    /// <summary>
    /// Gap between two neighbouring blocks of a vertical stack (card root, Card, Col, Form) whose author gave no
    /// <c>gap</c>. <paramref name="nextIsLast"/> says that <paramref name="next"/> is the last block of the card's
    /// own stack: the Card that is the card's frame, or the root Col of a card whose root is framed (a closing
    /// caption gets its own distance).
    /// </summary>
    int Gap(NativeUiElement previous, NativeUiElement next, NativeUiTier tier, bool nextIsLast);
    /// <summary>Gap between the children of a Row, and between its lines when it wraps, without an author's gap.</summary>
    int RowGap { get; }
    /// <summary>Gap between the cells of a Grid, in both directions, without an author's gap.</summary>
    int GridGap { get; }
    /// <summary>
    /// The least width of a Grid's cell when the card gives no <c>minChildWidth</c>: below it the Grid shows fewer
    /// columns instead of narrower cells. A Grid whose widest cell would like less has that as its least width, and a
    /// Grid of buttons only (a keypad) has none.
    /// </summary>
    int GridCellMin { get; }
    /// <summary>Gap between the items of a Carousel without an author's gap.</summary>
    int CarouselGap { get; }
    /// <summary>
    /// The three widths a card can have, its frame included. The content chooses between them
    /// (<see cref="NativeUiCardWidth"/>); a card is never wider than the transcript column either. Compact: a form,
    /// short text, a few buttons.
    /// </summary>
    int CardCompact { get; }
    /// <summary>Medium: prose, a chart, a map, a picture, a table of a few columns.</summary>
    int CardMedium { get; }
    /// <summary>Wide: the whole transcript column. A wide table, a carousel, columns side by side.</summary>
    int CardWide { get; }
    /// <summary>Padding of the card's own frame, each side.</summary>
    int CardPadding { get; }
    /// <summary>Padding of a Card inside the card, each side, without an author's padding.</summary>
    int NestedPadding { get; }
    /// <summary>The narrowest a block of text becomes in a Row before the Row wraps instead.</summary>
    int RowTextMin { get; }
    /// <summary>The narrowest a field (text box, select, date) becomes in a Row before the Row wraps instead.</summary>
    int RowFieldMin { get; }
    /// <summary>A picture in a Row: the part of the Row's width it takes, and the least and the most.</summary>
    double RowPictureShare { get; }
    int RowPictureMin { get; }
    int RowPictureMax { get; }
    /// <summary>Gap of a Row that holds a picture (it replaces the Row's own).</summary>
    int RowPictureGap { get; }
    /// <summary>
    /// The sizes the look fixes for one leaf; <see cref="NativeUiLeafSize.Measured"/> where it fixes none.
    /// <paramref name="container"/> is the element that holds the leaf, when the caller has it: only the container
    /// says whether a Button is a key of a keypad (<see cref="NativeUiTokens.Keypad"/>).
    /// </summary>
    NativeUiLeafSize Leaf(NativeUiElement node, NativeUiElement? container = null);
}

/// <summary>
/// The one place the layout code reads its numbers from. Meant to be replaced by the look's own implementation
/// once the interface is settled (see the note at the top); it is stateless and holds no control.
/// </summary>
internal static class NativeUiMetrics
{
    internal static INativeUiMetrics Current { get; set; } = new NativeUiDefaultMetrics();
}

/// <summary>
/// What the layout reads today. The Row, the Grid, the Carousel, the paddings and the two floors of a Row (48 for
/// text, 120 for a field) are the numbers cards have had since 1.2611.26. The card's three widths are 480 and 808
/// as before, and 640 between them. A button's sizes are not among them: they are read from
/// <see cref="NativeUiTokens"/>, the values the theme draws a button with, so what the layout expects and what is
/// drawn is one table. The distance between two blocks of a stack is the pair table below, in the tokens' spacing.
/// </summary>
internal sealed class NativeUiDefaultMetrics : INativeUiMetrics
{
    // Flow spacing: the pair table. The first line that fits the two blocks decides; the order is the table's.
    // It reads the two models alone, so the distance is known before anything is measured, and it is a distance
    // between the two blocks' outer boxes. Nothing here changes a width.
    //
    // The words of the table, as they are read here:
    //   subtitle      what follows a Title and is a Caption, or a Text drawn as secondary text (size xs or sm, or
    //                 colour muted or faint). A Text in body size and colour under a Title is the first block.
    //   section label every Label: it is 8 above what it names and 24 below what came before, at every level.
    //   footnote      a Caption that is the last block of the card's own stack (the Card that is the card's frame,
    //                 or the root Col of a card whose root is framed). The caller says so with nextIsLast.
    //   field         Input, TextArea, Select, DatePicker, Slider, RadioGroup, Checkbox. Two Checkboxes are a
    //                 group and take the line above; a Checkbox beside another field is a field.
    //   row of buttons a Row that holds nothing but Buttons, and Spacers that push them; at least one Button.
    //   data block    Table, Chart, Image, ImageGallery, Video, Audio, YouTube, Map, Carousel, Code.
    //   nested        inside a Card in the card, a Box or a cell of a Grid (NativeUiTier.Nested). A Form counts
    //                 as the card's own level: 16 between its blocks, 24 before the buttons that send it.
    // One line is not in the table and stands before it: a Divider is 12 from both neighbours, whatever they are.
    public int Gap(NativeUiElement previous, NativeUiElement next, NativeUiTier tier, bool nextIsLast)
    {
        string before = previous.TypeName, after = next.TypeName;
        if (before == "Divider" || after == "Divider") return NativeUiTokens.SpaceGroup;
        if (before == "Title") return Subtitle(next) ? NativeUiTokens.SpaceTight : NativeUiTokens.SpaceGroup;
        if (before == "Label") return NativeUiTokens.SpaceInner;
        if (after == "Label") return NativeUiTokens.SpaceSection;
        if (nextIsLast && after == "Caption") return NativeUiTokens.SpaceField;
        if (before == "Checkbox" && after == "Checkbox") return NativeUiTokens.SpaceNone;
        if (before is "Text" or "Caption" && after is "Text" or "Caption") return NativeUiTokens.SpaceInner;
        if (Field(before) && Field(after)) return NativeUiTokens.SpaceField;
        if (Field(before) && (after == "Button" || ButtonRow(next))) return NativeUiTokens.SpaceSection;
        if (Data(before) || Data(after)) return NativeUiTokens.SpaceField;
        return tier == NativeUiTier.Nested ? NativeUiTokens.SpaceGroup : NativeUiTokens.SpaceField;
    }
    private static string Word(NativeUiElement node, string name) => NativeUiValues.Text(node.Props.GetValueOrDefault(name));
    private static bool Subtitle(NativeUiElement node)
        => node.TypeName == "Caption" || node.TypeName == "Text" && (Word(node, "size") is "xs" or "sm" || Word(node, "color") is "muted" or "faint");
    private static bool Field(string type) => type is "Input" or "TextArea" or "Select" or "DatePicker" or "Slider" or "RadioGroup" or "Checkbox";
    private static bool Data(string type) => type is "Table" or "Chart" or "Image" or "ImageGallery" or "Video" or "Audio" or "YouTube" or "Map" or "Carousel" or "Code";
    private static bool ButtonRow(NativeUiElement node)
    {
        var buttons = 0;
        return node.TypeName == "Row" && Buttons(node.Props.GetValueOrDefault("children"), ref buttons) && buttons > 0;
    }
    private static bool Buttons(object? value, ref int buttons)
    {
        if (value is IReadOnlyList<object?> list)
        {
            foreach (var item in list) if (!Buttons(item, ref buttons)) return false;
            return true;
        }
        if (value is NativeUiElement { TypeName: "Button" }) { buttons++; return true; }
        return value is null or NativeUiElement { TypeName: "Spacer" };
    }
    public int RowGap => 8;
    public int GridGap => 12;
    // The floor of a wrapping table column: a Card as a cell keeps about five Chinese characters a line.
    public int GridCellMin => 96;
    public int CarouselGap => 12;
    public int CardCompact => 480;
    public int CardMedium => 640;
    public int CardWide => 808;
    public int CardPadding => 16;
    public int NestedPadding => 12;
    public int RowTextMin => 48;
    public int RowFieldMin => 120;
    public double RowPictureShare => 0.33;
    public int RowPictureMin => 120;
    public int RowPictureMax => 200;
    public int RowPictureGap => 16;
    public NativeUiLeafSize Leaf(NativeUiElement node, NativeUiElement? container = null) => node.TypeName switch
    {
        // A button is as high as the theme draws it (sm, default, lg; a key in a keypad). Width from the label.
        "Button" => new(0, 0, 0, ButtonHeight(node, container is not null && NativeUiTokens.Keypad(container))),
        // An IconButton is a square of that height; it is never a key.
        "IconButton" => new(ButtonHeight(node, false), ButtonHeight(node, false), ButtonHeight(node, false), ButtonHeight(node, false)),
        _ => NativeUiLeafSize.Measured,
    };
    // The same reading of `size` as the theme's (NativeUiTheme.Button), and the same table.
    private static int ButtonHeight(NativeUiElement node, bool key)
        => (int)NativeUiTokens.ButtonOf(NativeUiValues.Text(node.Props.GetValueOrDefault("size")), key).Height;
}
