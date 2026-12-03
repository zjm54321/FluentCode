using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace FluentCode.Pages.OpenCode;

/// <summary>Validated composer dimensions before conversion to TOM integers/points or bitmap pixels.</summary>
internal static class OpenCodeComposerNativeGeometry
{
    // Composer safety budgets, not advertised TOM maxima. They keep DIP/HIMETRIC conversions
    // inside Int32, paragraph spacing below 32,767 twips, and raster allocations bounded.
    internal const int MaxImageDip = 4096;
    internal const int MaxRasterPixels = 4096;
    internal const double MaxParagraphPoints = 1638;

    internal static bool IsRecoverable(Exception error) => error is COMException or ArgumentException or UnauthorizedAccessException;

    internal static (int Width, int Height, int Ascent) ImageSize(double width, double height, double ascent)
    {
        Positive(width, MaxImageDip, nameof(width));
        Positive(height, MaxImageDip, nameof(height));
        if (!double.IsFinite(ascent) || ascent < 0 || ascent > height)
            throw new ArgumentOutOfRangeException(nameof(ascent), "Image ascent must be finite and between zero and its height.");
        return ((int)Math.Ceiling(width), (int)Math.Ceiling(height), (int)Math.Round(ascent));
    }

    internal static (int Width, int Height) RasterSize(double width, double height, double scale)
    {
        Positive(scale, double.MaxValue, nameof(scale));
        Positive(width, MaxImageDip, nameof(width));
        Positive(height, MaxImageDip, nameof(height));
        // A product that is a whole number apart from floating-point noise is that whole number.
        var pixelsWide = Math.Ceiling(width * scale - 1e-6);
        var pixelsHigh = Math.Ceiling(height * scale - 1e-6);
        Positive(pixelsWide, MaxRasterPixels, nameof(width));
        Positive(pixelsHigh, MaxRasterPixels, nameof(height));
        return ((int)pixelsWide, (int)pixelsHigh);
    }

    /// <summary>The picture RichEdit gets for a chip, in the editor's units (whole DIPs) and in bitmap pixels.</summary>
    internal readonly record struct ChipRasterPlan(int Width, int Height, int Ascent, int PixelWidth, int PixelHeight, int BaselinePixel)
    {
        // The staged visual is laid out at exactly the bitmap's size, so its edges are whole device pixels.
        internal double LayoutWidth(double scale) => PixelWidth / scale;
        internal double LayoutHeight(double scale) => PixelHeight / scale;
        internal double LayoutBaseline(double scale) => BaselinePixel / scale;
    }

    // The smallest whole number of DIPs that is also a whole number of device pixels (4 at 125% and 175%, 2 at 150%).
    internal static int WholePixelStep(double scale)
    {
        Positive(scale, double.MaxValue, nameof(scale));
        for (var dips = 1; dips <= 20; dips++)
            if (Math.Abs(dips * scale - Math.Round(dips * scale)) < 1e-6) return dips;
        return 1;
    }

    /// <summary>
    /// The box and the PNG size of a chip picture. RenderTargetBitmap.RenderAsync(element, scaledWidth, scaledHeight) takes
    /// DIPs and multiplies by the rasterization scale itself (microsoft/microsoft-ui-xaml, tag winui3/release/2.6.5,
    /// src/dxaml/xcp/core/core/elements/RenderTargetElement.cpp, CRenderTargetElementData::UpdateMetrics), so the chip is
    /// rendered at its natural size and the scale is applied exactly once. InsertImage takes whole DIPs; the width is
    /// rounded up to a DIP count that is a whole number of device pixels, so the box ends, and the next chip starts, on a
    /// whole pixel. The height stays the line height: the line box must not change.
    /// This does not make the chip sharp above 100%. RichEdit keeps one pixel per DIP of the box whatever the PNG holds:
    /// WinUIEdit.dll (Windows App SDK 2.6.5) CImage::CheckSize sizes its bitmap to the drawing rectangle times the render
    /// target's transform and CImage::CreateBitmapSource reduces the picture to it with a WIC Fant scaler, while the XAML
    /// host reports an identity transform and 96 DPI (same tag, src/dxaml/xcp/core/native/text/Controls/HWRenderTarget.cpp,
    /// HWRenderTarget::GetTransform and GetDpi). XAML then draws that picture at its natural size, magnified by the display
    /// scale with linear filtering (same tag, src/dxaml/xcp/core/native/text/Common/D2DTextDrawingContext.cpp,
    /// D2DTextDrawingContext::HwRenderImages). Measured on 1.2611.22 at 125%: a 120x19 DIP chip is a 120x19 pixel picture
    /// magnified 1.25 times. Only live XAML can be as sharp as the conversation's chip.
    /// </summary>
    internal static ChipRasterPlan ChipRaster(double contentWidth, double lineHeight, double baseline, double scale)
    {
        var size = ImageSize(contentWidth, lineHeight, baseline);
        Positive(scale, double.MaxValue, nameof(scale));
        var step = WholePixelStep(scale);
        var width = (size.Width + step - 1) / step * step;
        if (width > MaxImageDip) width = size.Width;
        var pixels = RasterSize(width, size.Height, scale);
        var baselinePixel = Math.Min(pixels.Height, (int)Math.Round(size.Ascent * scale, MidpointRounding.AwayFromZero));
        return new(width, size.Height, size.Ascent, pixels.Width, pixels.Height, baselinePixel);
    }

    /// <summary>Top-left copy of a BGRA bitmap into the planned pixel size: never a resample, extra pixels are transparent.</summary>
    internal static byte[] FitPixels(byte[] source, int sourceWidth, int sourceHeight, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(source);
        Positive(sourceWidth, MaxRasterPixels, nameof(sourceWidth));
        Positive(sourceHeight, MaxRasterPixels, nameof(sourceHeight));
        Positive(width, MaxRasterPixels, nameof(width));
        Positive(height, MaxRasterPixels, nameof(height));
        if (source.Length != sourceWidth * sourceHeight * 4)
            throw new ArgumentException("Bitmap data must be four bytes per pixel.", nameof(source));
        if (sourceWidth == width && sourceHeight == height) return source;
        var result = new byte[width * height * 4];
        var bytes = Math.Min(sourceWidth, width) * 4;
        for (var row = 0; row < Math.Min(sourceHeight, height); row++)
            Buffer.BlockCopy(source, row * sourceWidth * 4, result, row * width * 4, bytes);
        return result;
    }

    // ---- Live chips drawn over their pictures (OpenCodeComposerEditor.ChipOverlay.cs) ----
    // The picture keeps the chip's place in the document; XAML draws the chip itself, at the display's resolution.

    /// <summary>
    /// A 1x1 fully transparent PNG: the picture a chip leaves in the document while it is drawn live. InsertImage gives it
    /// the chip's box, ascent and alternate text, and RichEdit stretches it to that box.
    /// </summary>
    internal static readonly byte[] TransparentPicture =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52, 0x00, 0x00, 0x00, 0x01,
        0x00, 0x00, 0x00, 0x01, 0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4, 0x89, 0x00, 0x00, 0x00, 0x0B, 0x49, 0x44, 0x41,
        0x54, 0x78, 0xDA, 0x63, 0x60, 0x00, 0x02, 0x00, 0x00, 0x05, 0x00, 0x01, 0xE9, 0xFA, 0xDC, 0xD8, 0x00, 0x00, 0x00, 0x00,
        0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82,
    ];

    // Larger than any composer document; a coordinate beyond it is not a position.
    internal const double MaxNativeCoordinate = 1e7;

    /// <summary>A point TOM returned can be used: finite and inside a plausible document.</summary>
    internal static bool IsTrustedPoint(double x, double y)
        => double.IsFinite(x) && double.IsFinite(y) && Math.Abs(x) <= MaxNativeCoordinate && Math.Abs(y) <= MaxNativeCoordinate;

    /// <summary>
    /// XAML's rounding to a device pixel: a half rounds up (same tag, src/dxaml/xcp/components/math/inlined.cpp, XcpRound).
    /// Layout rounding and the baseline of text use it (same tag, src/dxaml/xcp/core/native/text/Common/
    /// D2DTextDrawingContext.cpp, GetGlyphRunTransformAndBounds), so a chip placed with it lands on the row the text is on.
    /// </summary>
    internal static int RoundPixel(double value)
    {
        if (!double.IsFinite(value) || Math.Abs(value) > MaxNativeCoordinate * 16)
            throw new ArgumentOutOfRangeException(nameof(value), "A device pixel position must be finite and inside a plausible document.");
        return (int)Math.Floor(value + 0.5);
    }

    /// <summary>Where the pictures are in a native story, in order: one object character each.</summary>
    internal static int[] PicturePositions(string story)
    {
        ArgumentNullException.ThrowIfNull(story);
        var count = 0;
        foreach (var character in story)
            if (character == OpenCodeComposerDocument.ObjectCharacter) count++;
        var positions = new int[count];
        for (int index = 0, next = 0; index < story.Length; index++)
            if (story[index] == OpenCodeComposerDocument.ObjectCharacter) positions[next++] = index;
        return positions;
    }

    /// <summary>
    /// The native position of every known picture, or -1 for one that is gone. The pictures are found in the native story
    /// itself, so this holds while the model and the native story differ (a composition, an edit not yet accepted).
    /// known: the pictures of the last story the adapter wrote or accepted (baseline), in order. Natively a picture can only
    /// be deleted, never added or moved (paste and drop are intercepted), so the survivors keep their order and only the
    /// question of which ones are gone is open. During a composition, replaced is the selection it started from: the
    /// pictures inside it are gone. Otherwise the text the two stories share at their start and at their end decides.
    /// False when the pictures cannot be told apart with certainty.
    /// </summary>
    internal static bool TryMatchPictures(string baseline, IReadOnlyList<int> known, string story, (int Start, int End)? replaced,
        out int[] positions)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(known);
        ArgumentNullException.ThrowIfNull(story);
        positions = new int[known.Count];
        Array.Fill(positions, -1);
        for (var index = 0; index < known.Count; index++)
            if (known[index] < 0 || known[index] >= baseline.Length || baseline[known[index]] != OpenCodeComposerDocument.ObjectCharacter
                || (index > 0 && known[index] <= known[index - 1])) return false;
        var found = PicturePositions(story);
        if (found.Length > known.Count) return false;
        if (found.Length == known.Count)
        {
            found.CopyTo(positions, 0);
            return true;
        }
        if (replaced is { } range)
        {
            var inside = 0;
            foreach (var position in known)
                if (position >= range.Start && position < range.End) inside++;
            if (known.Count - inside == found.Length)
            {
                for (int index = 0, next = 0; index < known.Count; index++)
                    if (known[index] < range.Start || known[index] >= range.End) positions[index] = found[next++];
                return true;
            }
        }
        var limit = Math.Min(baseline.Length, story.Length);
        var head = 0;
        while (head < limit && baseline[head] == story[head]) head++;
        var tail = 0;
        while (tail < limit - head && baseline[baseline.Length - 1 - tail] == story[story.Length - 1 - tail]) tail++;
        var shift = story.Length - baseline.Length;
        var matched = 0;
        for (var index = 0; index < known.Count; index++)
        {
            int expected;
            if (known[index] < head) expected = known[index];
            else if (known[index] >= baseline.Length - tail) expected = known[index] + shift;
            else continue;
            if (matched >= found.Length || found[matched] != expected)
            {
                Array.Fill(positions, -1);
                return false;
            }
            positions[index] = found[matched++];
        }
        if (matched == found.Length) return true;
        Array.Fill(positions, -1);
        return false;
    }

    /// <summary>
    /// Converts between TOM "client" coordinates and the text viewport: the area inside border and padding, which pointer
    /// positions and the chip layer use. XAML tells RichEdit that its client rectangle is the whole content, not the visible
    /// part (same tag, src/dxaml/xcp/core/native/text/Controls/TextBoxView.cpp, CTextBoxView::TxGetClientRect), so a TOM
    /// point of a scrolled box is not a viewport point. StoryTop is the TOM y of the top of the first line, read together
    /// with the points to convert: the first line is at the top of the content (same tag, src/dxaml/xcp/core/native/text/
    /// Controls/TextServicesHost.cpp, TextServicesHost::TxGetViewInset), so the result is the same whether TOM reports
    /// content coordinates (StoryTop 0) or viewport coordinates (StoryTop = -VerticalOffset).
    /// </summary>
    internal readonly record struct TextViewport(double StoryTop, double VerticalOffset)
    {
        internal double ToViewport(double nativeY) => nativeY - StoryTop - VerticalOffset;
        internal double ToNative(double viewportY) => viewportY + StoryTop + VerticalOffset;

        /// <summary>The distance below the top of the first line, which scrolling does not change.</summary>
        internal double ToContent(double nativeY) => nativeY - StoryTop;

        /// <summary>
        /// How far the scrolled text is moved, in device pixels: always a whole number, rounded on its own. The row a line
        /// is drawn on is RoundPixel(content baseline x scale) + ScrollPixels, not RoundPixel((baseline - offset) x scale):
        /// measured on Windows App SDK 2.6.5 at 125% for offsets 0 to 52.8 DIP and font sizes 13 to 18, 82 lines.
        /// </summary>
        internal int ScrollPixels(double scale)
        {
            Positive(scale, double.MaxValue, nameof(scale));
            return RoundPixel(-VerticalOffset * scale);
        }

        // Inverse of the drawn scroll translation, for TOM's range-from-point during a text drag.
        internal double ToNative(double viewportY, double scale) => StoryTop + viewportY - ScrollPixels(scale) / scale;
    }

    internal static TextViewport Viewport(double storyTop, double verticalOffset)
    {
        if (!IsTrustedPoint(storyTop, verticalOffset) || verticalOffset < 0)
            throw new ArgumentOutOfRangeException(nameof(verticalOffset), "The text viewport needs a finite story top and scroll offset.");
        return new(storyTop, verticalOffset);
    }

    /// <summary>A rectangle of whole device pixels inside the chip layer.</summary>
    internal readonly record struct PixelBox(int Left, int Top, int Width, int Height)
    {
        internal int Right => Left + Width;
        internal int Bottom => Top + Height;
        internal bool Contains(PixelBox other) => Left <= other.Left && Top <= other.Top && Right >= other.Right && Bottom >= other.Bottom;
    }

    internal readonly record struct ViewportBox(double X, double Y, double Width, double Height)
    {
        // Use half-open edges: adjacent chips never both own the same pixel.
        internal bool Contains(double x, double y) => x >= X && x < X + Width && y >= Y && y < Y + Height;
        internal ViewportBox Inflate(double inset) => new(X - inset, Y - inset, Width + 2 * inset, Height + 2 * inset);
    }

    internal static ViewportBox DisplayedBox(ViewportBox content, double shiftX, double shiftY)
        => content with { X = content.X + shiftX, Y = content.Y + shiftY };

    /// <summary>
    /// Where a live chip is drawn. x is the left edge of its picture and baseline the baseline of its line, both in the
    /// layer's DIPs. The chip is laid out at the plan's pixel size with its label BaselinePixel rows below its top, so the
    /// top is counted back from the pixel row the line's text is snapped to: chip and text share a baseline row at every
    /// scale, and every edge of the chip is a whole device pixel.
    /// </summary>
    internal static PixelBox PlaceChip(double x, double baseline, ChipRasterPlan plan, double scale)
    {
        Positive(scale, double.MaxValue, nameof(scale));
        if (!IsTrustedPoint(x, baseline)) throw new ArgumentOutOfRangeException(nameof(x), "A chip position must be a trusted point.");
        return new(RoundPixel(x * scale), RoundPixel(baseline * scale) - plan.BaselinePixel, plan.PixelWidth, plan.PixelHeight);
    }

    /// <summary>
    /// The pixels a selected chip repaints: every device pixel its picture can touch. RichEdit draws a selected picture
    /// with its colours inverted (WinUIEdit.dll, Windows App SDK 2.6.5, CImage::CheckD2dBitmap), which turns the transparent
    /// picture into a light block, so the chip covers the whole box with the selection colour. x and top are the picture's
    /// corner in the layer's DIPs; TOM reports whole DIPs, so the box is taken slack DIPs larger on every side it can be
    /// off and rounded outwards.
    /// </summary>
    internal static PixelBox SelectionCover(double x, double top, ChipRasterPlan plan, double scale, double slack)
    {
        Positive(scale, double.MaxValue, nameof(scale));
        if (!IsTrustedPoint(x, top) || !double.IsFinite(slack) || slack < 0 || slack > MaxImageDip)
            throw new ArgumentOutOfRangeException(nameof(x), "A selection cover needs a trusted corner and a small slack.");
        var left = (int)Math.Floor((x - slack) * scale + 1e-6);
        var right = (int)Math.Ceiling((x + plan.Width + slack) * scale - 1e-6);
        var upper = (int)Math.Floor(top * scale + 1e-6);
        var lower = (int)Math.Ceiling((top + plan.Height) * scale - 1e-6);
        return new(left, upper, right - left, lower - upper);
    }

    /// <summary>A selection from start to end covers the picture at position (one character).</summary>
    internal static bool SelectionCovers(int start, int end, int position) => start <= position && end > position;

    // Choose the higher-contrast opaque ink on the opaque highlight. At the crossover both have
    // sqrt(21):1 contrast, so any sRGB highlight can meet 4.5:1. High contrast supplies its own pair.
    internal static byte SelectionInk(byte red, byte green, byte blue)
    {
        static double Linear(byte component)
        {
            var srgb = component / 255d;
            return srgb <= 0.04045 ? srgb / 12.92 : Math.Pow((srgb + 0.055) / 1.055, 2.4);
        }
        var luminance = 0.2126 * Linear(red) + 0.7152 * Linear(green) + 0.0722 * Linear(blue);
        return luminance + 0.05 >= Math.Sqrt(1.05 * 0.05) ? (byte)0 : (byte)255;
    }

    /// <summary>What the chip layer does with the result of reading the pictures.</summary>
    internal enum ChipOverlayStep
    {
        /// <summary>The layer holds no chip: nothing is read, nothing can fail, nothing is queued.</summary>
        Idle,
        /// <summary>Every picture was found and measured: draw the chips there.</summary>
        Place,
        /// <summary>The editor is busy (composition, guarded write, render in flight, native text ahead of the model):
        /// leave the chips where they are; the event that ends the busy state reads again.</summary>
        Wait,
        /// <summary>The editor is idle and the reading failed for the first time: read once more after this turn.</summary>
        Recheck,
        /// <summary>The editor is idle and the second reading failed too: the layer cannot be trusted. The editor goes back
        /// to opaque pictures and stays there.</summary>
        Fail,
    }

    /// <summary>
    /// The rule that keeps a chip visible at rest. A reading that fails while the editor is busy is not a failure. One that
    /// fails at rest is repeated once, because RichEdit can refuse a call made from inside its own notification; a second
    /// failure ends the live layer for that editor. There is no further retry.
    /// </summary>
    internal static ChipOverlayStep OverlayStep(bool trusted, bool busy, bool rechecked)
        => trusted ? ChipOverlayStep.Place : busy ? ChipOverlayStep.Wait : rechecked ? ChipOverlayStep.Fail : ChipOverlayStep.Recheck;

    /// <summary>
    /// The layer reads the document only while it holds a chip. An input box without chips behaves as it did before the
    /// layer existed: no native call and no way to fall back. chips counts the chips of the last write, including one the
    /// user has since deleted natively: it is hidden by a reading and leaves the count when the deletion is accepted.
    /// </summary>
    internal static bool OverlayReads(int chips) => chips > 0;

    /// <summary>The step for a layer with this many chips; the reading's result counts only when there was a reading.</summary>
    internal static ChipOverlayStep OverlayStep(int chips, bool trusted, bool busy, bool rechecked)
        => OverlayReads(chips) ? OverlayStep(trusted, busy, rechecked) : ChipOverlayStep.Idle;

    internal static float ParagraphSpacing(double lineHeight, double textScale)
    {
        Positive(lineHeight, MaxImageDip, nameof(lineHeight));
        Positive(textScale, double.MaxValue, nameof(textScale));
        // XAML metrics are already text-scaled; RichEdit applies that scale itself.
        var points = lineHeight * (72d / 96) / textScale;
        Positive(points, MaxParagraphPoints, nameof(lineHeight));
        if (points < 1d / 20) throw new ArgumentOutOfRangeException(nameof(lineHeight), "Line spacing must be at least one twip.");
        return (float)points;
    }

    internal static double FontSize(double size, double scale)
    {
        Positive(size, MaxImageDip, nameof(size));
        Positive(scale, double.MaxValue, nameof(scale));
        var scaled = size * scale;
        Positive(scaled, MaxParagraphPoints * 96 / 72, nameof(size));
        return scaled;
    }

    private static void Positive(double value, double maximum, string name)
    {
        if (!double.IsFinite(value) || value <= 0 || value > maximum)
            throw new ArgumentOutOfRangeException(name, "Composer dimension must be finite, positive and within its native safety budget.");
    }

    internal static (OpenCodeComposerDocument Document, OpenCodeComposerSelection Selection) PlainToken(
        OpenCodeComposerDocument document, Guid id, OpenCodeComposerSelection selection)
    {
        foreach (var item in document.Objects)
        {
            if (item.Token.Id != id) continue;
            var text = document.Serialize(item.Position, 1).Text;
            var plain = document.Replace(item.Position, 1, text);
            int Offset(int position) => position <= item.Position ? position : position + text.Length - 1;
            return (plain, new OpenCodeComposerSelection(Offset(selection.Anchor), Offset(selection.Head)).Clamp(plain.Length));
        }
        throw new ArgumentException("The failing inline token must belong to the current document.", nameof(id));
    }
}
