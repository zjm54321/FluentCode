// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FluentCode.Services.NativeUi;

namespace FluentCode.Pages.OpenCode;

// The card's own width. A card has one of three widths (INativeUiMetrics.CardCompact, CardMedium, CardWide) and is
// never wider than the transcript column. Which of the three is decided here, from the card's model alone and
// before anything is measured: the width the content would like, the frame included, and the narrowest class that
// holds it. No WinUI type appears here; NativeUiCardHost hands the result to the layout.
//
// The class chooses the width the layout is given. It places nothing and sets the width of nothing inside the card.
//
// This is ours: upstream's card is as wide as its column. A form 808 wide and four short columns spread over 774
// are the reason (docs/native-ui.md, "The card's width").
//
// "Would like" is the width of a part when there is room: a text on one line, a field at its usual width, a table
// with every column as wide as its content. The numbers are estimates from the model (a text from its characters,
// by the estimate the table plan uses) and they only choose between three widths.
internal static class NativeUiCardWidth
{
    /// <summary>The frame's outline, each side.</summary>
    private const double Hairline = 1;
    // Fields at their usual width, and the parts with a width of their own.
    private const double Field = 320, NumberField = 160, DateField = 200, SelectLeast = 160, SelectMost = 400, Tile = 320;
    private const int Deepest = 64;

    /// <summary>The width of the card (one of the three classes, DIP) for its model.</summary>
    internal static int Class(NativeUiElement root, INativeUiMetrics metrics) => Class(Preferred(root, metrics), metrics);
    /// <summary>The narrowest class that holds a preferred width; the widest when none does.</summary>
    internal static int Class(double preferred, INativeUiMetrics metrics)
        => preferred <= metrics.CardCompact ? metrics.CardCompact : preferred <= metrics.CardMedium ? metrics.CardMedium : metrics.CardWide;
    /// <summary>
    /// The class of a card that is drawn again (the reader clicked something and its content changed): the wider of
    /// what it had so far and what the new model asks for. Within one card's life the class grows and never
    /// shrinks, so a card does not get narrower under the reader's eyes. A card that starts takes 0 as "so far".
    /// </summary>
    internal static int Grow(int soFar, NativeUiElement root, INativeUiMetrics metrics) => Math.Max(soFar, Class(root, metrics));
    /// <summary>What a card of a class has inside its frame.</summary>
    internal static double Inside(int width, INativeUiMetrics metrics) => width - 2 * (metrics.CardPadding + Hairline);
    /// <summary>
    /// Horizontal offset (in DIP) that centres a card of <paramref name="cardWidth"/> inside a transcript column of
    /// <paramref name="availableWidth"/>. Clamps to 0 when the column is no wider than the card so narrow viewports
    /// never clip or overflow.
    /// </summary>
    internal static double CenterOffset(double availableWidth, double cardWidth)
        => double.IsFinite(availableWidth) && double.IsFinite(cardWidth) && availableWidth > cardWidth
            ? Math.Floor((availableWidth - cardWidth) / 2d)
            : 0d;

    /// <summary>
    /// The Cards that are the card's own frame: when everything reached through Col and Row alone is a Card, those
    /// Cards are drawn as the frame and the root has none. Empty when the root itself is framed.
    /// </summary>
    internal static IReadOnlyList<NativeUiElement> Frames(NativeUiElement root)
    {
        var leaves = new List<NativeUiElement>(); var cards = true;
        void Layout(object? value, int depth)
        {
            if (depth > 24 || value is null) return;
            if (value is IReadOnlyList<object?> list) { foreach (var item in list) Layout(item, depth + 1); return; }
            if (value is not NativeUiElement element) { cards = false; return; }
            if (element.TypeName is "Col" or "Row") Layout(element.Props.GetValueOrDefault("children"), depth + 1);
            else if (element.TypeName == "Card") leaves.Add(element);
            else cards = false;
        }
        Layout(root, 0);
        return cards ? leaves : [];
    }

    /// <summary>The width the card would like, its frame included.</summary>
    internal static double Preferred(NativeUiElement root, INativeUiMetrics metrics)
    {
        var frames = Frames(root);
        var content = new Walk(metrics, frames).Of(root, 0).Width;
        return frames.Count > 0 ? content : content + 2 * (metrics.CardPadding + Hairline);
    }
    /// <summary>The width one part of a card would like, without the card's frame. For tests and tools.</summary>
    internal static double Part(object? part, INativeUiMetrics metrics) => new Walk(metrics, []).Of(part, 0).Width;

    /// <param name="Width">What the part would like.</param>
    /// <param name="Firm">What of it cannot give way: a text can wrap down to a floor, a button cannot.</param>
    private readonly record struct Want(double Width, double Firm);

    private sealed class Walk
    {
        private readonly INativeUiMetrics metrics; private readonly IReadOnlyList<NativeUiElement> frames;
        // A text asks for one line, but for no more than a medium card holds: about 43 Chinese characters of body text.
        private readonly double _prose;
        private readonly double _widest;
        // A player takes a compact card, as a picture takes a medium one.
        private readonly double _player;
        internal Walk(INativeUiMetrics metrics, IReadOnlyList<NativeUiElement> frames)
        {
            this.metrics = metrics; this.frames = frames;
            _prose = Inside(metrics.CardMedium, metrics); _widest = Inside(metrics.CardWide, metrics); _player = Inside(metrics.CardCompact, metrics);
        }

        private static object? Prop(NativeUiElement node, string name) => node.Props.GetValueOrDefault(name);
        private static string String(NativeUiElement node, string name) => NativeUiValues.Text(Prop(node, name));
        private static bool Number(object? value, out double number)
        {
            number = value is int integer ? integer : value is double real ? real : double.NaN;
            return double.IsFinite(number);
        }
        // A width in DIP as the renderer reads it (NativeUiComponentTheme.Length): a number or "200px". A share of
        // the place ("50%") is no width of its own.
        private static bool Pixels(object? value, out double pixels)
        {
            if (!Number(value, out pixels))
            {
                var text = NativeUiValues.Text(value);
                if (!text.EndsWith("px", StringComparison.Ordinal) || !double.TryParse(text[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out pixels) || !double.IsFinite(pixels)) return false;
            }
            pixels = Math.Clamp(pixels, 0, 4096); return true;
        }
        // A gap or padding the card gives is in units of 4, as the theme reads it (NativeUiTheme.Gap).
        private static double Units(object? value, double fallback) => 4 * Math.Clamp(Number(value, out var number) ? number : fallback, 0, 16);
        private static Want Firm(double width) => new(width, width);
        // `beside`: what shares the text's line and cannot wrap (a check box, a marker).
        private Want Text(double line, double beside = 0) => new(Math.Min(line + beside, _prose), Math.Min(line, metrics.RowTextMin) + beside);
        private static double Line(object? value) => NativeUiTableLayout.Content(value).Width;

        // The children of a container in the order the renderer shows them: lists inside lists are one list.
        private static List<object> Items(object? value)
        {
            var items = new List<object>();
            void Add(object? item, int depth)
            {
                if (item is null || depth > Deepest) return;
                if (item is IReadOnlyList<object?> list) foreach (var inner in list) Add(inner, depth + 1);
                else items.Add(item);
            }
            Add(value, 0); return items;
        }
        // One under the other: as wide as the widest.
        private Want Stack(object? children, int depth)
        {
            double width = 0, firm = 0;
            foreach (var item in Items(children)) { var want = Of(item, depth + 1); width = Math.Max(width, want.Width); firm = Math.Max(firm, want.Firm); }
            return new(width, firm);
        }
        // The renderer's test (NativeUiRenderer.Containers.cs): an Image in a Row, or a Box holding nothing but one.
        private static bool Picture(object item) => item is NativeUiElement { TypeName: "Image" }
            || item is NativeUiElement { TypeName: "Box" } box && Prop(box, "children") is IReadOnlyList<object?> { Count: 1 } only && only[0] is NativeUiElement { TypeName: "Image" };
        // Side by side: the sum and the gaps. Two or more panels (columns the card set side by side) ask for all of
        // it. In any other Row the text gives way: the Row asks for no more than a line of prose, or for what its
        // buttons, fields and pictures need when that is more. An icon beside a paragraph is not a reason for a wide card.
        private Want Row(object? children, double gap, bool picturesAllowed, int depth)
        {
            var items = Items(children); if (items.Count == 0) return default;
            var pictures = picturesAllowed && items.Any(Picture);
            if (pictures) gap = metrics.RowPictureGap;
            double width = (items.Count - 1) * gap, firm = width; var panels = 0;
            foreach (var item in items)
            {
                var picture = pictures && Picture(item);
                var want = picture ? Firm(metrics.RowPictureMax) : Of(item, depth + 1);
                width += want.Width; firm += want.Firm;
                if (!picture && item is NativeUiElement { TypeName: "Col" or "Card" or "Box" or "Grid" or "Form" }) panels++;
            }
            return new(panels >= 2 ? width : Math.Min(width, Math.Max(_prose, firm)), firm);
        }

        internal Want Of(object? value, int depth)
        {
            if (value is null || depth > Deepest) return default;
            if (value is IReadOnlyList<object?>) return Stack(value, depth);
            if (value is not NativeUiElement node) return Text(Line(value));
            switch (node.TypeName)
            {
                // ---- containers
                case "Col": case "Form": return Stack(Prop(node, "children"), depth);
                case "Card":
                {
                    var inner = Stack(Prop(node, "children"), depth);
                    var chrome = frames.Any(frame => ReferenceEquals(frame, node))
                        ? 2 * (Units(Prop(node, "padding"), 4) + Hairline)
                        : 2 * (Units(Prop(node, "padding"), 3) + Hairline);
                    return new(inner.Width + chrome, inner.Firm + chrome);
                }
                case "Row": return Row(Prop(node, "children"), Number(Prop(node, "gap"), out _) ? Units(Prop(node, "gap"), 3) : metrics.RowGap, true, depth);
                case "Box":
                {
                    if (Pixels(Prop(node, "width"), out var set)) return Firm(set);
                    var inner = String(node, "direction") == "row" ? Row(Prop(node, "children"), Units(Prop(node, "gap"), 3), false, depth) : Stack(Prop(node, "children"), depth);
                    var chrome = 2 * Units(Prop(node, "padding"), 0) + (Prop(node, "border") is true ? 2 * Hairline : 0);
                    return new(inner.Width + chrome, inner.Firm + chrome);
                }
                case "Grid":
                {
                    var items = Items(Prop(node, "children")); if (items.Count == 0) return default;
                    var columns = Math.Min((int)Math.Clamp(Number(Prop(node, "columns"), out var asked) ? asked : 2, 1, 12), items.Count);
                    var gaps = (columns - 1) * (Number(Prop(node, "gap"), out _) ? Units(Prop(node, "gap"), 3) : metrics.GridGap);
                    var least = Number(Prop(node, "minChildWidth"), out var floor) ? Math.Max(0, floor) : 0;
                    double width = least, firm = least;
                    // In a keypad every cell is a key, and a key has a key's padding (NativeUiTokens.ButtonKey).
                    var keypad = NativeUiTokens.Keypad(node);
                    foreach (var item in items) { var want = keypad && item is NativeUiElement key ? Firm(NativeUiTableLayout.Button(key, true)) : Of(item, depth + 1); width = Math.Max(width, want.Width); firm = Math.Max(firm, want.Firm); }
                    return new(columns * width + gaps, columns * firm + gaps);
                }
                case "Carousel":
                {
                    // All its items side by side when a card can hold them; a Carousel that has to scroll takes a wide card.
                    var count = Items(Prop(node, "children")).Count; if (count == 0) return default;
                    var item = Math.Clamp(Number(Prop(node, "itemWidth"), out var asked) ? asked : 240, 80, 640);
                    return Firm(Math.Min(count * item + (count - 1) * Units(Prop(node, "gap"), 3), _widest));
                }
                case "Pressable":
                {
                    var inner = Stack(Prop(node, "children"), depth); var chrome = 2 * Units(Prop(node, "padding"), 3);
                    return new(inner.Width + chrome, inner.Firm + chrome);
                }
                case "Popover":
                {
                    // Its trigger is drawn inside a stock button (NativeUiTheme.TextButton): that button's padding and outline.
                    var inner = Of(Prop(node, "trigger"), depth + 1); var chrome = NativeUiTokens.TextButtonPadding.Left + NativeUiTokens.TextButtonPadding.Right + 2 * NativeUiTokens.ButtonStroke;
                    return new(inner.Width + chrome, inner.Firm + chrome);
                }

                // ---- text
                case "Text": case "Title": case "Caption": case "Label": case "Markdown": case "Quote": case "Math":
                    return Text(Line(node));
                case "Code":
                    // A fixed-pitch line; a longer one scrolls inside the block.
                    return Text(String(node, "code").Split('\n').Max(line => NativeUiTableLayout.TextWidth(line, 13)) + 24);
                case "List":
                {
                    double width = 0, firm = 0;
                    foreach (var item in Items(Prop(node, "items"))) { var want = item is NativeUiElement ? Of(item, depth + 1) : Text(Line(item), 24); width = Math.Max(width, want.Width); firm = Math.Max(firm, want.Firm); }
                    return new(width, firm);
                }
                case "ListItem":
                {
                    var words = Text(Math.Max(NativeUiTableLayout.TextWidth(String(node, "title"), 14), NativeUiTableLayout.TextWidth(String(node, "description"), 12)), 24);
                    var inner = Stack(Prop(node, "children"), depth);
                    return new(Math.Max(words.Width, inner.Width + 24), Math.Max(words.Firm, inner.Firm + 24));
                }

                // ---- what cannot wrap
                case "Badge": case "Button": case "IconButton": case "Icon": case "Link": return Firm(Line(node));
                case "Checkbox": return Text(NativeUiTableLayout.TextWidth(String(node, "label"), 14), 28);
                case "SegmentedControl":
                {
                    var options = Options(node); if (options.Length == 0) return Firm(48);
                    return Firm(options.Length * Math.Max(48, options.Max(option => NativeUiTableLayout.TextWidth(option.Label, 14)) + 24) + 4);
                }
                case "RadioGroup":
                {
                    // A circle and its text; a tile adds its padding.
                    var beside = String(node, "variant") == "cards" ? 52 : 28;
                    var options = Options(node); if (options.Length == 0) return Firm(beside);
                    return Text(options.Max(option => Math.Max(NativeUiTableLayout.TextWidth(option.Label, 14), NativeUiTableLayout.TextWidth(option.Description, 12))), beside);
                }

                // ---- fields (design spec 3.3: the width a field has when there is room)
                case "Input": return Firm(String(node, "type") == "number" ? NumberField : Field);
                case "TextArea": case "Slider": return Firm(Field);
                case "DatePicker": return Firm(DateField);
                case "Select":
                {
                    var options = Options(node);
                    return Firm(Math.Clamp((options.Length == 0 ? 0 : options.Max(option => NativeUiTableLayout.TextWidth(option.Label, 14))) + 48, SelectLeast, SelectMost));
                }

                // ---- data and media
                case "Table":
                {
                    // The width at which the plan gives every column its content (NativeUiTableLayout.Plan, item 3).
                    var columns = (Prop(node, "columns") as IReadOnlyList<object?> ?? []).Select(NativeUiValues.Text).ToArray();
                    var rows = (Prop(node, "rows") as IReadOnlyList<object?> ?? []).OfType<IReadOnlyList<object?>>().ToArray();
                    var sum = 0d;
                    for (var c = 0; c < columns.Length; c++)
                    {
                        var index = c;
                        sum += NativeUiTableLayout.Preferred(NativeUiTableLayout.Measure(columns[c], rows.Select(row => index < row.Count ? row[index] : null), c, columns.Length));
                    }
                    return Firm(sum + NativeUiTableLayout.Slack);
                }
                // A chart, a map, a picture or a film takes a medium card.
                case "Chart": case "Map": case "Image": case "SearchImage": case "ImageGallery": case "Video": case "YouTube": return Firm(_prose);
                case "Audio": return Firm(_player);
                case "Timer": case "Flashcard": return Firm(Tile);
                case "Svg":
                {
                    if (Pixels(Prop(node, "width"), out var set)) return Firm(set);
                    var box = String(node, "viewBox").Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
                    var drawn = box.Length == 4 && double.TryParse(box[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && parsed > 0 ? parsed : 100;
                    // A share of its place ("100%"): the drawing's own width. No width at all: the size the renderer
                    // gives it (NativeUiRenderer.Drawing.cs).
                    return Firm(String(node, "width").Length > 0 ? drawn : Math.Min(640, Math.Max(280, drawn * 1.5)));
                }
                // Divider, Spacer, Celebration, and whatever the catalog adds later: no wish of their own.
                default: return default;
            }
        }

        private static (string Label, string Description)[] Options(NativeUiElement node)
            => (Prop(node, "options") as IReadOnlyList<object?> ?? []).Select(option => option is IReadOnlyDictionary<string, object?> named
                ? (NativeUiValues.Text(named.GetValueOrDefault("label")), NativeUiValues.Text(named.GetValueOrDefault("description")))
                : (NativeUiValues.Text(option), "")).ToArray();
    }
}
