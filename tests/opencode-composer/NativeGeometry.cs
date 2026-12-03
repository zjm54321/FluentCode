using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using FluentCode.Pages.OpenCode;

internal static partial class Program
{
    private static void NativeGeometry()
    {
        var before = checks;
        void Reject(Action action, string note)
        {
            try { action(); Check(false, note); }
            catch (ArgumentException) { Check(true, note); }
        }

        Check(OpenCodeComposerNativeGeometry.ImageSize(100.2, 18.4, 14.7) == (101, 19, 15), "image dimensions round up before TOM integer conversion");
        Check(OpenCodeComposerNativeGeometry.ImageSize(.1, .1, 0) == (1, 1, 0), "positive sub-DIP images cannot truncate to zero");
        Check(OpenCodeComposerNativeGeometry.ImageSize(19, 19, 19) == (19, 19, 19), "ascent equal to height is valid");
        Check(OpenCodeComposerNativeGeometry.ImageSize(4096, 4096, 0) == (4096, 4096, 0), "image safety budget is inclusive");
        foreach (var bad in new[] { 0d, -1, double.NaN, double.NegativeInfinity, double.PositiveInfinity, double.MaxValue, 4096.001 })
        {
            Reject(() => OpenCodeComposerNativeGeometry.ImageSize(bad, 19, 15), "invalid image width rejected");
            Reject(() => OpenCodeComposerNativeGeometry.ImageSize(100, bad, 0), "invalid image height rejected");
        }
        foreach (var bad in new[] { -1d, double.NaN, double.NegativeInfinity, double.PositiveInfinity, double.MaxValue, 19.001 })
            Reject(() => OpenCodeComposerNativeGeometry.ImageSize(100, 19, bad), "invalid/over-height ascent rejected");
        Check(OpenCodeComposerNativeGeometry.RasterSize(100, 19, 1.5) == (150, 29), "DPI changes pixel resolution only");
        Check(OpenCodeComposerNativeGeometry.RasterSize(4096, 1, 1) == (4096, 1), "raster safety budget is inclusive");
        Reject(() => OpenCodeComposerNativeGeometry.RasterSize(4096, 1, 1.001), "oversized raster rejected");
        Reject(() => OpenCodeComposerNativeGeometry.RasterSize(100, 19, double.MaxValue), "raster product overflow rejected");
        foreach (var scale in new[] { 0d, -1, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            Reject(() => OpenCodeComposerNativeGeometry.RasterSize(100, 19, scale), "invalid DPI scale rejected");
            Reject(() => OpenCodeComposerNativeGeometry.ParagraphSpacing(19, scale), "invalid text scale rejected");
            Reject(() => OpenCodeComposerNativeGeometry.FontSize(14, scale), "invalid font scale rejected");
        }
        Check(OpenCodeComposerNativeGeometry.ParagraphSpacing(19, 1) == 14.25f, "DIP to TOM point conversion");
        Check(OpenCodeComposerNativeGeometry.ParagraphSpacing(29, 1.5) == 14.5f, "paragraph spacing removes accessibility scaling exactly once");
        Check(OpenCodeComposerNativeGeometry.ParagraphSpacing(60, 2.25) == 20f, "225 percent text scale stays bounded");
        foreach (var scale in new[] { 1d, 1.25, 1.5, 2, 2.25 })
        {
            var height = Math.Ceiling(19 * scale);
            var size = OpenCodeComposerNativeGeometry.ImageSize(100 * scale, height, 15 * scale);
            var points = OpenCodeComposerNativeGeometry.ParagraphSpacing(height, scale);
            Check(size.Width > 0 && size.Height > 0 && size.Ascent <= size.Height && float.IsFinite(points) && points > 0,
                "100-225 percent text metrics produce valid TOM image and spacing arguments");
        }
        foreach (var bad in new[] { 0d, -1, double.NaN, double.PositiveInfinity, double.MaxValue, 2185 })
            Reject(() => OpenCodeComposerNativeGeometry.ParagraphSpacing(bad, 1), "invalid/over-budget paragraph metric rejected");
        Reject(() => OpenCodeComposerNativeGeometry.ParagraphSpacing(19, double.Epsilon), "division overflow rejected");
        Reject(() => OpenCodeComposerNativeGeometry.ParagraphSpacing(double.Epsilon, 1), "zero-twip spacing rejected");
        Reject(() => OpenCodeComposerNativeGeometry.FontSize(14, double.MaxValue), "scaled font overflow rejected");
        Check(OpenCodeComposerNativeGeometry.IsRecoverable(new COMException("fixture", unchecked((int)0x80070057)))
            && OpenCodeComposerNativeGeometry.IsRecoverable(new ArgumentException())
            && OpenCodeComposerNativeGeometry.IsRecoverable(new UnauthorizedAccessException())
            && !OpenCodeComposerNativeGeometry.IsRecoverable(new InvalidOperationException()), "native boundary catches only COM/argument/access-denied failures");

        var link = new OpenCodeComposerInlineToken(Guid.NewGuid(), OpenCodeComposerInlineKind.Link, "https://example.test/paste", "paste");
        var other = new OpenCodeComposerInlineToken(Guid.NewGuid(), OpenCodeComposerInlineKind.Mention, "explorer", "Explorer");
        var document = OpenCodeComposerDocument.Text("AB").InsertToken(1, 0, link).InsertToken(2, 0, other);
        var plain = OpenCodeComposerNativeGeometry.PlainToken(document, link.Id, new(3, 1));
        Check(plain.Document.RawText == document.RawText && plain.Document.Objects.Count == 1
            && plain.Document.Objects[0].Token.Id == other.Id, "bad-chip fallback preserves raw text and unrelated token identity");
        Check(plain.Selection == new OpenCodeComposerSelection(3 + link.Value.Length - 1, 1), "bad-chip fallback rebases caret and reverse selection");
        Reject(() => OpenCodeComposerNativeGeometry.PlainToken(document, Guid.NewGuid(), new(1, 1)), "fallback cannot downgrade an unknown token");

        var source = File.ReadAllText(Path.Combine(SplashRepo(), "src/FluentCode/Pages/OpenCode/OpenCodeComposerEditor.cs"));
        var compact = source[source.IndexOf("internal double MeasureCompactContentHeight", StringComparison.Ordinal)..];
        Check(compact.Contains("new RichTextBlock") && compact.Contains("new Paragraph()")
            && compact.Contains("paragraph.Inlines.Add(new InlineUIContainer") && !compact.Contains("text.Inlines.Add"),
            "compact chip projection embeds UI only in RichTextBlock paragraphs, never TextBlock");
        Check(source.Contains("RequestPaste(DataPackageView? content = null)") && source.Contains("RequestPaste();"),
            "native fixture injection and keyboard/event paste share the same handler");
        Check(source.Contains("OpenCodeComposerNativeGeometry.IsRecoverable(error) && renderingToken is { } id")
            && source.Contains("OpenCodeComposerNativeGeometry.PlainToken(document, id, _selection)"),
            "native render COM/argument failures explicitly downgrade only the failing chip");
        ChipRaster();
        ChipOverlayGeometry();
        Console.WriteLine($"native composer geometry/paste boundaries: {checks - before} assertions");
    }

    // RenderTargetBitmap's pixel size for an element of elementDip DIPs: microsoft/microsoft-ui-xaml, tag winui3/release/2.6.5,
    // src/dxaml/xcp/core/core/elements/RenderTargetElement.cpp, CRenderTargetElementData::UpdateMetrics. The requested size
    // is in DIPs (0 = natural size) and the rasterization scale is multiplied in afterwards.
    private static int RenderTargetPixels(double elementDip, int requestedDip, double scale)
    {
        var requestScale = requestedDip == 0 ? 1 : requestedDip / elementDip;
        return (int)Math.Ceiling(elementDip * requestScale * scale - 1e-4);
    }

    // The picture RichEdit keeps and XAML shows for an inserted image, per axis: one pixel per DIP of the box given to
    // InsertImage, whatever the PNG holds. WinUIEdit.dll (Windows App SDK 2.6.5) CImage::CheckSize sizes the bitmap to the
    // drawing rectangle times the render target's transform, and CImage::CreateBitmapSource reduces the decoded picture
    // to that size with a WIC Fant scaler; the XAML host's render target reports an identity transform and 96 DPI
    // (microsoft/microsoft-ui-xaml, tag winui3/release/2.6.5, src/dxaml/xcp/core/native/text/Controls/HWRenderTarget.cpp,
    // HWRenderTarget::GetTransform and GetDpi) and XAML draws the picture at its natural size (same tag,
    // src/dxaml/xcp/core/native/text/Common/D2DTextDrawingContext.cpp, D2DTextDrawingContext::HwRenderImages).
    // Measured on 1.2611.22 at 125%: a 120x19 DIP chip is a 120x19 pixel picture magnified 1.25 times, linear filtering.
    private static int RichEditPicturePixels(int boxDip) => boxDip;

    private static void ChipRaster()
    {
        void Reject(Action action, string note)
        {
            try { action(); Check(false, note); }
            catch (ArgumentException) { Check(true, note); }
        }
        static bool Whole(double value) => Math.Abs(value - Math.Round(value)) < 1e-6;

        Check(OpenCodeComposerNativeGeometry.WholePixelStep(1) == 1 && OpenCodeComposerNativeGeometry.WholePixelStep(1.25) == 4
            && OpenCodeComposerNativeGeometry.WholePixelStep(1.5) == 2 && OpenCodeComposerNativeGeometry.WholePixelStep(1.75) == 4
            && OpenCodeComposerNativeGeometry.WholePixelStep(2) == 1 && OpenCodeComposerNativeGeometry.WholePixelStep(2.25) == 4
            && OpenCodeComposerNativeGeometry.WholePixelStep(1.1) == 10, "whole DIP counts that are whole device pixels");
        Check(OpenCodeComposerNativeGeometry.WholePixelStep(1.33) == 1, "a scale with no small whole-pixel step keeps whole DIPs");
        Check(OpenCodeComposerNativeGeometry.RasterSize(4, 20, 1.25) == (5, 25) && OpenCodeComposerNativeGeometry.RasterSize(150, 20, 1.1) == (165, 22),
            "floating-point noise never adds a pixel to a whole product");

        Console.WriteLine("chip picture per scale (content 121.3 DIP, line 19 DIP); only 100% is one to one on screen");
        Console.WriteLine("scale | box given to InsertImage, DIP | PNG, px | picture RichEdit keeps, px | PNG to picture | picture to screen, linear");
        foreach (var scale in new[] { 1d, 1.25, 1.5, 1.75, 2 })
        {
            foreach (var content in new[] { 23.2, 121.3, 150, 271.9 })
            foreach (var line in new[] { 19d, 20, 24 })
            {
                var plan = OpenCodeComposerNativeGeometry.ChipRaster(content, line, 14.7, scale);
                var step = OpenCodeComposerNativeGeometry.WholePixelStep(scale);
                Check(plan.Height == (int)line && plan.Ascent == 15, "the picture keeps the line height and the rounded baseline");
                Check(plan.Width >= content && plan.Width - Math.Ceiling(content) < step && plan.Width % step == 0,
                    "the width grows by less than one whole-pixel step and never clips the chip");
                Check(plan.Width * scale == plan.PixelWidth, "the box is a whole number of device pixels wide, so the next chip starts on a whole pixel");
                Check(plan.PixelWidth >= RichEditPicturePixels(plan.Width) && plan.PixelHeight >= RichEditPicturePixels(plan.Height),
                    "the PNG holds at least the one pixel per DIP that RichEdit keeps, so RichEdit never has to enlarge it");
                Check(RenderTargetPixels(plan.LayoutWidth(scale), 0, scale) == plan.PixelWidth
                    && RenderTargetPixels(plan.LayoutHeight(scale), 0, scale) == plan.PixelHeight,
                    "the staged visual renders at natural size to exactly the planned pixels");
                Check(plan.PixelHeight == (int)Math.Ceiling(line * scale - 1e-6) && plan.PixelHeight - line * scale < 1,
                    "the bitmap covers the line height with less than one spare pixel row");
                if (Whole(line * scale)) Check(plan.Height * scale == plan.PixelHeight, "a whole-pixel line height gives a box of whole device pixels in height");
                Check(Whole(plan.LayoutBaseline(scale) * scale) && Math.Abs(plan.BaselinePixel - plan.Ascent * scale) <= .5
                    && plan.BaselinePixel <= plan.PixelHeight, "the label baseline is the nearest whole pixel row to the line's baseline");
                if (scale is 1 or 2)
                    Check(plan.Width == (int)Math.Ceiling(content) && plan.LayoutHeight(scale) == line && plan.LayoutBaseline(scale) == 15,
                        "whole scales keep the chip's box and baseline unchanged");
            }
            var shown = OpenCodeComposerNativeGeometry.ChipRaster(121.3, 19, 14.7, scale);
            var oldWidth = 122;
            var oldPixels = (Width: RenderTargetPixels(oldWidth, (int)Math.Ceiling(oldWidth * scale), scale),
                Height: RenderTargetPixels(19, (int)Math.Ceiling(19 * scale), scale));
            if (scale > 1)
                Check(oldPixels.Width > oldWidth * scale * 1.2 && RenderTargetPixels(oldWidth, 0, scale) - oldWidth * scale < 1,
                    "a requested size in pixels is multiplied by the scale again; the natural size is not");
            var kept = (Width: RichEditPicturePixels(shown.Width), Height: RichEditPicturePixels(shown.Height));
            Console.WriteLine(FormattableString.Invariant($"{scale:0.00} | {shown.Width}x{shown.Height} | {shown.PixelWidth}x{shown.PixelHeight} | {kept.Width}x{kept.Height} | {kept.Width / (double)shown.PixelWidth:0.000}x{kept.Height / (double)shown.PixelHeight:0.000} | x{scale:0.00}"));
        }
        var odd = OpenCodeComposerNativeGeometry.ChipRaster(121.3, 19, 14.7, 1.33);
        Check(odd.Width == 122 && odd.PixelWidth == 163 && odd.PixelHeight == 26, "an unusual scale still covers the picture with whole pixels");
        Check(OpenCodeComposerNativeGeometry.ChipRaster(4095.5, 19, 15, 1).Width == 4096, "the image budget stays inclusive");
        Reject(() => OpenCodeComposerNativeGeometry.ChipRaster(100, 19, 15, 0), "invalid chip scale rejected");
        Reject(() => OpenCodeComposerNativeGeometry.ChipRaster(100, 19, 20, 1.25), "chip baseline below the line rejected");
        Reject(() => OpenCodeComposerNativeGeometry.ChipRaster(4096, 19, 15, 1.25), "oversized chip raster rejected");

        // 3x2 source, one distinct value per pixel.
        var pixels = new byte[3 * 2 * 4];
        for (var index = 0; index < 6; index++) pixels[index * 4 + 3] = (byte)(index + 1);
        Check(ReferenceEquals(OpenCodeComposerNativeGeometry.FitPixels(pixels, 3, 2, 3, 2), pixels), "a bitmap of the planned size is used as rendered");
        var cropped = OpenCodeComposerNativeGeometry.FitPixels(pixels, 3, 2, 2, 1);
        Check(cropped.Length == 8 && cropped[3] == 1 && cropped[7] == 2, "a spare pixel column and row are cut off, not scaled away");
        var padded = OpenCodeComposerNativeGeometry.FitPixels(pixels, 3, 2, 4, 3);
        Check(padded.Length == 48 && padded[3] == 1 && padded[11] == 3 && padded[15] == 0 && padded[16 + 3] == 4 && padded[16 + 11] == 6
            && padded[32 + 3] == 0, "missing pixels stay transparent and every rendered pixel keeps its place");
        Reject(() => OpenCodeComposerNativeGeometry.FitPixels(new byte[5], 3, 2, 3, 2), "bitmap data of the wrong length rejected");
        Reject(() => OpenCodeComposerNativeGeometry.FitPixels(pixels, 3, 2, 0, 2), "empty target bitmap rejected");

        var cache = File.ReadAllText(Path.Combine(SplashRepo(), "src/FluentCode/Pages/OpenCode/OpenCodeComposerBitmapCache.cs"));
        Check(cache.Contains("await target.RenderAsync(visual);") && !cache.Contains("RenderAsync(visual,")
            && cache.Contains("OpenCodeComposerNativeGeometry.FitPixels(rendered, target.PixelWidth, target.PixelHeight, plan.PixelWidth, plan.PixelHeight)")
            && cache.Contains("new Bitmap(png, width, height, ascent, alt)") && cache.Contains("double width = plan.Width, height = plan.Height;"),
            "the cache renders the chip at natural size and inserts the planned whole-pixel box");
    }

    // The rules of the live chip layer (OpenCodeComposerEditor.ChipOverlay.cs): which picture is which chip, where a chip is
    // drawn in device pixels, and what keeps a chip visible at rest.
    private static void ChipOverlayGeometry()
    {
        void Reject(Action action, string note)
        {
            try { action(); Check(false, note); }
            catch (ArgumentException) { Check(true, note); }
        }
        const char obj = OpenCodeComposerDocument.ObjectCharacter;

        // The placeholder is a real PNG: signature, IHDR 1x1 RGBA, one transparent pixel, valid checksums.
        var png = OpenCodeComposerNativeGeometry.TransparentPicture;
        Check(png.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }), "the placeholder starts with the PNG signature");
        var chunks = new System.Collections.Generic.List<(string Type, byte[] Data)>();
        var checksums = true;
        for (var at = 8; at < png.Length;)
        {
            var length = (png[at] << 24) | (png[at + 1] << 16) | (png[at + 2] << 8) | png[at + 3];
            var type = System.Text.Encoding.ASCII.GetString(png, at + 4, 4);
            var data = png.AsSpan(at + 8, length).ToArray();
            var crc = 0xFFFFFFFFu;
            foreach (var value in png.AsSpan(at + 4, 4 + length))
            {
                crc ^= value;
                for (var bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
            crc ^= 0xFFFFFFFFu;
            var stored = ((uint)png[at + 8 + length] << 24) | ((uint)png[at + 9 + length] << 16) | ((uint)png[at + 10 + length] << 8) | png[at + 11 + length];
            checksums &= crc == stored;
            chunks.Add((type, data));
            at += 12 + length;
        }
        Check(checksums && chunks.Select(x => x.Type).SequenceEqual(new[] { "IHDR", "IDAT", "IEND" }), "the placeholder has exactly header, data and end chunks with valid checksums");
        Check(chunks[0].Data.AsSpan().SequenceEqual(new byte[] { 0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0 }), "the placeholder is one 8-bit RGBA pixel");
        using (var inflated = new MemoryStream())
        {
            using (var zlib = new ZLibStream(new MemoryStream(chunks[1].Data), CompressionMode.Decompress)) zlib.CopyTo(inflated);
            Check(inflated.ToArray().AsSpan().SequenceEqual(new byte[] { 0, 0, 0, 0, 0 }), "the placeholder's only pixel is fully transparent");
        }

        // XAML's pixel rounding, not banker's rounding.
        Check(OpenCodeComposerNativeGeometry.RoundPixel(0.5) == 1 && OpenCodeComposerNativeGeometry.RoundPixel(1.5) == 2
            && OpenCodeComposerNativeGeometry.RoundPixel(2.5) == 3 && OpenCodeComposerNativeGeometry.RoundPixel(-0.5) == 0
            && OpenCodeComposerNativeGeometry.RoundPixel(-1.5) == -1 && OpenCodeComposerNativeGeometry.RoundPixel(18.375) == 18
            && OpenCodeComposerNativeGeometry.RoundPixel(18.75) == 19 && OpenCodeComposerNativeGeometry.RoundPixel(-0.51) == -1,
            "a half pixel rounds up, as XAML rounds text baselines and layout");
        foreach (var bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, 1e12 })
            Reject(() => OpenCodeComposerNativeGeometry.RoundPixel(bad), "a pixel position outside any document is rejected");
        Check(OpenCodeComposerNativeGeometry.IsTrustedPoint(0, 0) && OpenCodeComposerNativeGeometry.IsTrustedPoint(-3, 9999.5)
            && !OpenCodeComposerNativeGeometry.IsTrustedPoint(double.NaN, 0) && !OpenCodeComposerNativeGeometry.IsTrustedPoint(0, double.PositiveInfinity)
            && !OpenCodeComposerNativeGeometry.IsTrustedPoint(1e9, 0), "only finite points inside a plausible document are trusted");

        // Pictures are found in the native story itself.
        Check(OpenCodeComposerNativeGeometry.PicturePositions("").Length == 0
            && OpenCodeComposerNativeGeometry.PicturePositions($"a{obj}b{obj}{obj}").SequenceEqual(new[] { 1, 3, 4 }),
            "every object character of the native story is one picture, in order");
        bool Match(string baseline, string story, (int, int)? replaced, params int[] expected)
        {
            var known = OpenCodeComposerNativeGeometry.PicturePositions(baseline);
            return OpenCodeComposerNativeGeometry.TryMatchPictures(baseline, known, story, replaced, out var positions) && positions.SequenceEqual(expected);
        }
        bool NoMatch(string baseline, string story, (int, int)? replaced)
        {
            var known = OpenCodeComposerNativeGeometry.PicturePositions(baseline);
            return !OpenCodeComposerNativeGeometry.TryMatchPictures(baseline, known, story, replaced, out var positions) && positions.All(x => x == -1);
        }
        var two = $"x{obj}y{obj}z";
        Check(Match(two, two, null, 1, 3), "an unchanged story keeps every picture where it was");
        Check(Match(two, $"xab{obj}y{obj}z", null, 3, 5) && Match(two, $"{obj}y{obj}z", null, 0, 2) && Match(two, $"x{obj}y你好{obj}z", null, 1, 5),
            "typing or deleting text moves the pictures; they are found where the native story has them");
        Check(Match(two, $"xni{obj}y{obj}z", (1, 1), 3, 5), "a composition at the caret shifts the pictures behind it while the model still has the old positions");
        Check(Match(two, $"xniy{obj}z", (1, 2), -1, 4) && Match(two, $"xni", (1, 4), -1, -1),
            "a composition that replaced a selection removes exactly the pictures inside that selection");
        var adjacent = $"A{obj}{obj}B";
        Check(Match(adjacent, $"A{obj}B", (1, 2), -1, 1) && Match(adjacent, $"A{obj}B", (2, 3), 1, -1),
            "of two neighbouring chips the composition's own selection says which one is gone");
        Check(Match(adjacent, $"Ax{obj}B", null, -1, 2) && Match(adjacent, $"A{obj}xB", null, 1, -1) && Match(two, $"x{obj}yz", null, 1, -1)
            && Match(two, $"xy{obj}z", null, -1, 2) && Match(two, "xz", null, -1, -1),
            "without a selection the text both stories share at the start and the end tells which pictures are gone");
        Check(Match(two, $"x{obj}yz", (0, 1), 1, -1), "a selection that does not explain the missing picture is ignored in favour of the shared text");
        Check(NoMatch(two, $"x{obj}y{obj}z{obj}", null) && NoMatch("abc", $"a{obj}c", null), "a picture the adapter never inserted is never matched to a chip");
        Check(NoMatch($"{obj}a{obj}b{obj}", $"q{obj}q", null), "survivors that the shared text cannot place are not guessed");
        Check(!OpenCodeComposerNativeGeometry.TryMatchPictures(two, new[] { 0, 3 }, two, null, out _)
            && !OpenCodeComposerNativeGeometry.TryMatchPictures(two, new[] { 3, 1 }, two, null, out _)
            && !OpenCodeComposerNativeGeometry.TryMatchPictures(two, new[] { 1, 9 }, two, null, out _),
            "known pictures must be the baseline's own object characters, in order");

        // One conversion for both ways TOM can report a scrolled box.
        foreach (var offset in new[] { 0d, 19, 37.6, 95.2 })
        {
            const double contentY = 133;
            var content = OpenCodeComposerNativeGeometry.Viewport(0, offset);
            var viewport = OpenCodeComposerNativeGeometry.Viewport(-offset, offset);
            Check(content.ToViewport(contentY) == contentY - offset && Math.Abs(viewport.ToViewport(contentY - offset) - (contentY - offset)) < 1e-9,
                "a scrolled point lands at the same viewport height whether TOM reports content or viewport coordinates");
            Check(Math.Abs(content.ToNative(content.ToViewport(contentY)) - contentY) < 1e-9
                && Math.Abs(viewport.ToNative(viewport.ToViewport(contentY - offset)) - (contentY - offset)) < 1e-9,
                "viewport and TOM coordinates convert back and forth without loss");
        }
        Reject(() => OpenCodeComposerNativeGeometry.Viewport(double.NaN, 0), "a viewport without a story top is rejected");
        Reject(() => OpenCodeComposerNativeGeometry.Viewport(0, -1), "a negative scroll offset is rejected");
        Reject(() => OpenCodeComposerNativeGeometry.Viewport(0, double.PositiveInfinity), "an infinite scroll offset is rejected");
        foreach (var storyTop in new[] { 0d, -38 })
            Check(OpenCodeComposerNativeGeometry.Viewport(storyTop, 38).ToContent(storyTop + 53) == 53, "the distance below the first line does not depend on how TOM reports a scrolled box");
        // Measured at 125% (tests/richedit-prototype, chip probe): the scrolled text moves by a whole number of pixels.
        foreach (var (offset, pixels) in new[] { (0d, 0), (1, -1), (2, -2), (3, -4), (4, -5), (19, -24), (38, -47), (47.6, -59) })
            Check(OpenCodeComposerNativeGeometry.Viewport(0, offset).ScrollPixels(1.25) == pixels, "scrolling moves the text by whole device pixels, a half rounding up");
        // The third and fourth line, scrolled by 38 DIP: 67 and 91, where rounding the difference would give 66 and 90.
        foreach (var (baseline, row) in new[] { (91d, 67), (110, 91) })
            Check(OpenCodeComposerNativeGeometry.RoundPixel(baseline * 1.25) + OpenCodeComposerNativeGeometry.Viewport(0, 38).ScrollPixels(1.25) == row
                && OpenCodeComposerNativeGeometry.RoundPixel((baseline - 38) * 1.25) == row - 1, "a line's pixel row is its own rounding plus the scroll's rounding");
        Reject(() => OpenCodeComposerNativeGeometry.Viewport(0, 5).ScrollPixels(0), "scrolling without a scale is rejected");

        // Device-pixel placement of the live chip at every scale.
        Console.WriteLine("live chip per scale (content 121.3 DIP, line 19 DIP, picture at x 40 DIP on the third line, baseline 53 DIP)");
        Console.WriteLine("scale | picture box, DIP | live chip, device px (left, top, width x height) | label baseline row = text baseline row | bitmap px per device px");
        foreach (var scale in new[] { 1d, 1.25, 1.5, 1.75, 2 })
        {
            foreach (var content in new[] { 23.2, 121.3, 271.9 })
            foreach (var x in new[] { 0d, 40, 77, 123 })
            foreach (var baseline in new[] { 15d, 34, 53, 300 })
            {
                var plan = OpenCodeComposerNativeGeometry.ChipRaster(content, 19, 14.7, scale);
                var box = OpenCodeComposerNativeGeometry.PlaceChip(x, baseline, plan, scale);
                var textRow = OpenCodeComposerNativeGeometry.RoundPixel(baseline * scale);
                Check(box.Top + plan.BaselinePixel == textRow, "the chip's label sits on the pixel row the line's text is snapped to");
                Check(box.Width == plan.PixelWidth && box.Height == plan.PixelHeight
                    && Math.Abs(box.Width - plan.LayoutWidth(scale) * scale) < 1e-6 && Math.Abs(box.Height - plan.LayoutHeight(scale) * scale) < 1e-6,
                    "the chip is laid out at exactly the planned pixels: one layout pixel per device pixel");
                Check(Math.Abs(box.Left - x * scale) <= .5 && Math.Abs(box.Top - (baseline - plan.Ascent) * scale) <= 1,
                    "the chip stays within half a pixel across and one pixel down of its picture's corner");
                var cover = OpenCodeComposerNativeGeometry.SelectionCover(x, baseline - plan.Ascent, plan, scale, 1);
                foreach (var drift in new[] { -1d, -.5, 0, .37, 1 })
                {
                    var left = (x + drift) * scale;
                    var top = (baseline - plan.Ascent) * scale;
                    Check(cover.Left <= left + 1e-6 && cover.Right >= left + plan.Width * scale - 1e-6 && cover.Top <= top + 1e-6
                        && cover.Bottom >= top + plan.Height * scale - 1e-6, "the selection cover holds every pixel the picture can touch");
                }
                Check(cover.Left >= Math.Floor((x - 1) * scale) - 1 && cover.Right <= Math.Ceiling((x + plan.Width + 1) * scale) + 1,
                    "the selection cover is no wider than the picture's box and its slack");
            }
            var shown = OpenCodeComposerNativeGeometry.ChipRaster(121.3, 19, 14.7, scale);
            var placed = OpenCodeComposerNativeGeometry.PlaceChip(40, 53, shown, scale);
            var contentBox = new OpenCodeComposerNativeGeometry.ViewportBox(placed.Left / scale, placed.Top / scale,
                placed.Width / scale, placed.Height / scale);
            var clip = new OpenCodeComposerNativeGeometry.ViewportBox(0, 0, 180, 90);
            var unscrolledCenter = contentBox.Y + contentBox.Height / 2;
            foreach (var offset in new[] { 0d, 2.3, 38, 47.6, 80 })
            {
                var scroll = OpenCodeComposerNativeGeometry.Viewport(0, offset);
                var shift = scroll.ScrollPixels(scale) / scale;
                var hit = OpenCodeComposerNativeGeometry.DisplayedBox(contentBox, 0, shift);
                var x = hit.X + .5 / scale;
                var y = hit.Y + .5 / scale;
                Check(hit.Contains(x, y) && !hit.Contains(x, hit.Y - .5 / scale)
                    && !hit.Contains(hit.X + hit.Width, y), "live hit box includes the first painted pixel and excludes the prior row and next column");
                if (offset is 47.6 or 80)
                    Check(!clip.Contains(x, y) && clip.Contains(x, 0) && hit.Contains(x, 0) == (offset == 47.6),
                        "only the visible part of a partially clipped chip is a pointer target");
                if (offset >= 38)
                    Check(!hit.Contains(x, unscrolledCenter), "a scrolled chip does not hit at its old unscrolled position");
                var paintedBaseline = (OpenCodeComposerNativeGeometry.RoundPixel(53 * scale) + scroll.ScrollPixels(scale)) / scale;
                foreach (var storyTop in new[] { 0d, -offset })
                    Check(Math.Abs(OpenCodeComposerNativeGeometry.Viewport(storyTop, offset).ToNative(paintedBaseline, scale)
                        - (storyTop + OpenCodeComposerNativeGeometry.RoundPixel(53 * scale) / scale)) < 1e-9,
                        "chip drag maps painted viewport rows back to TOM content at the same snapped scroll offset");
            }
            Console.WriteLine(FormattableString.Invariant($"{scale:0.00} | {shown.Width}x{shown.Height} at (40, {53 - shown.Ascent}) | ({placed.Left}, {placed.Top}, {placed.Width}x{placed.Height}) | {placed.Top + shown.BaselinePixel} = {OpenCodeComposerNativeGeometry.RoundPixel(53 * scale)} | 1.000 (the picture: {1 / scale:0.000})"));
        }
        Reject(() => OpenCodeComposerNativeGeometry.PlaceChip(double.NaN, 15, OpenCodeComposerNativeGeometry.ChipRaster(100, 19, 15, 1), 1), "a chip without a position is rejected");
        Reject(() => OpenCodeComposerNativeGeometry.PlaceChip(0, 15, OpenCodeComposerNativeGeometry.ChipRaster(100, 19, 15, 1), 0), "a chip without a scale is rejected");
        Reject(() => OpenCodeComposerNativeGeometry.SelectionCover(0, 0, OpenCodeComposerNativeGeometry.ChipRaster(100, 19, 15, 1), 1, -1), "a negative slack is rejected");
        Check(new OpenCodeComposerNativeGeometry.PixelBox(0, 0, 10, 10).Contains(new(2, 2, 8, 8))
            && !new OpenCodeComposerNativeGeometry.PixelBox(0, 0, 10, 10).Contains(new(2, 2, 9, 8)), "pixel boxes compare by their edges");

        // Selection: one character per picture.
        Check(OpenCodeComposerNativeGeometry.SelectionCovers(3, 4, 3) && OpenCodeComposerNativeGeometry.SelectionCovers(0, 9, 3)
            && !OpenCodeComposerNativeGeometry.SelectionCovers(3, 3, 3) && !OpenCodeComposerNativeGeometry.SelectionCovers(4, 6, 3)
            && !OpenCodeComposerNativeGeometry.SelectionCovers(0, 3, 3), "a chip is selected only when the selection holds its one character");
        foreach (var gray in new byte[] { 0, 64, 117, 118, 192, 255 })
            Check(OpenCodeComposerNativeGeometry.SelectionInk(gray, gray, gray) == (gray <= 117 ? 255 : 0),
                "selection ink chooses the higher-contrast side of the sRGB crossover");
        Check(OpenCodeComposerNativeGeometry.SelectionInk(0xD0, 0, 0x0C) == 255
            && OpenCodeComposerNativeGeometry.SelectionInk(0, 0x78, 0xD4) == 0
            && OpenCodeComposerNativeGeometry.SelectionInk(0x99, 0xD3, 0xFF) == 0,
            "deep red uses white ink; the day blue and pale blue use black ink");

        // What keeps a chip visible at rest.
        Check(OpenCodeComposerNativeGeometry.OverlayStep(true, false, false) == OpenCodeComposerNativeGeometry.ChipOverlayStep.Place
            && OpenCodeComposerNativeGeometry.OverlayStep(true, true, true) == OpenCodeComposerNativeGeometry.ChipOverlayStep.Place,
            "a good reading always places the chips");
        Check(OpenCodeComposerNativeGeometry.OverlayStep(false, true, false) == OpenCodeComposerNativeGeometry.ChipOverlayStep.Wait
            && OpenCodeComposerNativeGeometry.OverlayStep(false, true, true) == OpenCodeComposerNativeGeometry.ChipOverlayStep.Wait,
            "a failed reading while the editor is busy is never a failure of the layer");
        Check(OpenCodeComposerNativeGeometry.OverlayStep(false, false, false) == OpenCodeComposerNativeGeometry.ChipOverlayStep.Recheck
            && OpenCodeComposerNativeGeometry.OverlayStep(false, false, true) == OpenCodeComposerNativeGeometry.ChipOverlayStep.Fail,
            "a failed reading at rest is repeated once and then ends the live layer: no retry loop");
        // An input box without chips: the layer does nothing, whatever a reading would have said.
        Check(!OpenCodeComposerNativeGeometry.OverlayReads(0) && !OpenCodeComposerNativeGeometry.OverlayReads(-1)
            && OpenCodeComposerNativeGeometry.OverlayReads(1) && OpenCodeComposerNativeGeometry.OverlayReads(40), "the layer reads the document only while it holds a chip");
        foreach (var trusted in new[] { false, true })
        foreach (var busy in new[] { false, true })
        foreach (var rechecked in new[] { false, true })
        {
            Check(OpenCodeComposerNativeGeometry.OverlayStep(0, trusted, busy, rechecked) == OpenCodeComposerNativeGeometry.ChipOverlayStep.Idle,
                "without chips the layer is idle: it cannot fail and never asks for a second reading");
            Check(OpenCodeComposerNativeGeometry.OverlayStep(3, trusted, busy, rechecked) == OpenCodeComposerNativeGeometry.OverlayStep(trusted, busy, rechecked)
                && OpenCodeComposerNativeGeometry.OverlayStep(3, trusted, busy, rechecked) != OpenCodeComposerNativeGeometry.ChipOverlayStep.Idle,
                "with chips the reading decides, as before");
        }
    }
}
