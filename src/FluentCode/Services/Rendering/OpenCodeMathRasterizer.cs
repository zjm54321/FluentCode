using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using FluentCode.Pages.OpenCode;
using SkiaSharp;
using Svg.Skia;

namespace FluentCode.Services.Rendering;

internal sealed record MathSvgDocument(string Svg, double WidthEx, double HeightEx, double VerticalAlignEx);
internal sealed record MathRaster(byte[] Png, double WidthDip, double HeightDip, double DescentDip);

internal static class OpenCodeMathRasterizer
{
    internal const int MaximumWidth = 2400;
    internal const int MaximumHeight = 1600;
    internal const int MaximumPngLength = 8 * 1024 * 1024;
    internal const double ExPerEm = 0.442; // The bundled MathJax TeX SVG font's x-height.
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";
    private static readonly XNamespace XLink = "http://www.w3.org/1999/xlink";

    internal static MathRaster? Rasterize(MathSvgDocument document, uint argb, double fontSizeDip, double scale)
    {
        if (document.Svg.Length > OpenCodeMathPolicy.MaximumSvgLength
            || !(fontSizeDip > 0) || !(scale > 0)) return null;
        var exPixels = ExPerEm * fontSizeDip * scale;
        var exactWidth = document.WidthEx * exPixels;
        var exactHeight = document.HeightEx * exPixels;
        var descent = Math.Max(0, -document.VerticalAlignEx * exPixels);
        if (!(exactWidth > 0 && exactWidth <= MaximumWidth && exactHeight > 0 && exactHeight <= MaximumHeight)
            || !(descent <= exactHeight)) return null;
        var width = (int)Math.Ceiling(exactWidth);
        var height = (int)Math.Ceiling(exactHeight);
        var descender = Math.Round(descent, MidpointRounding.AwayFromZero);

        using var source = new StringReader(document.Svg);
        using var xml = XmlReader.Create(source, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            MaxCharactersInDocument = OpenCodeMathPolicy.MaximumSvgLength,
        });
        XElement root;
        try { root = XElement.Load(xml); }
        catch (XmlException) { return null; }
        if (root.Name != Svg + "svg" || root.Attribute("viewBox") is null) return null;
        var color = $"#{argb & 0xFFFFFF:X6}";
        if (!PrepareSvg(root, color)) return null;
        root.SetAttributeValue("width", width);
        root.SetAttributeValue("height", height);
        root.SetAttributeValue("preserveAspectRatio", "none");

        using var data = new MemoryStream(Encoding.UTF8.GetBytes(root.ToString(SaveOptions.DisableFormatting)));
        using var loader = new SKSvg();
        var picture = loader.Load(data);
        if (picture is null) return null;
        using var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        using var opacity = new SKPaint { Color = SKColors.White.WithAlpha((byte)(argb >> 24)) };
        canvas.Clear(SKColors.Transparent);
        canvas.DrawPicture(picture, opacity);
        canvas.Flush();
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        if (encoded is null || encoded.Size > MaximumPngLength) return null;
        return new(encoded.ToArray(), width / scale, height / scale, descender / scale);
    }

    // Only the document shape emitted by the configured MathJax SVG engine can reach Svg.Skia. In particular,
    // no CSS, event attributes, XML entities, external references, images or arbitrary nested <use> graphs.
    private static bool PrepareSvg(XElement root, string color)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var references = new List<string>();
        foreach (var element in root.DescendantsAndSelf())
        {
            if (element.Name.Namespace != Svg || element.Ancestors().Take(65).Count() > 64) return false;
            var kind = element.Name.LocalName;
            if (kind is not ("svg" or "g" or "path" or "rect" or "line" or "text" or "defs" or "use")
                || kind == "svg" && element != root) return false;

            string? href = null;
            foreach (var attribute in element.Attributes().ToArray())
            {
                var name = attribute.Name.LocalName;
                if (name == "href" && (attribute.Name.Namespace == XNamespace.None || attribute.Name.Namespace == XLink))
                {
                    if (kind != "use" || href is not null || attribute.Value.Length < 2 || attribute.Value[0] != '#') return false;
                    href = attribute.Value;
                }
                else if (attribute.Name.Namespace == XNamespace.None && name is "fill" or "stroke" or "color")
                {
                    if (attribute.Value.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) attribute.Value = color;
                    else if (attribute.Value != "none") return false;
                    continue;
                }
                else if (attribute.Name.Namespace == XNamespace.None && name is
                    "viewBox" or "width" or "height" or "d" or "x" or "y" or "x1" or "x2" or "y1" or "y2"
                    or "transform" or "stroke-width" or "stroke-dasharray" or "stroke-linecap" or "stroke-linejoin"
                    or "fill-rule" or "font-size" or "id")
                {
                    if (name == "id" && (kind != "path" || !paths.Add(attribute.Value))) return false;
                    continue;
                }
                attribute.Remove();
            }
            if (kind == "use")
            {
                if (href is null) return false;
                references.Add(href[1..]);
                element.SetAttributeValue(XLink + "href", href);
            }
            if (kind == "text" && !OutlineText(element)) return false;
        }
        return references.All(paths.Contains);
    }

    // MathJax emits direct SVG text for glyphs absent from its math font (notably CJK). Resolve the actual
    // system glyph, not a missing-glyph box from an SVG renderer's default Latin font.
    private static bool OutlineText(XElement text)
    {
        if (text.HasElements || text.Value.Length > 64) return false;
        var sizeValue = text.Attribute("font-size")?.Value ?? "884";
        if (sizeValue.EndsWith("px", StringComparison.Ordinal)) sizeValue = sizeValue[..^2];
        if (!float.TryParse(sizeValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var size)
            || !(size > 0 && size <= 4000)) return false;
        using var outline = new SKPath();
        var x = 0f;
        foreach (var rune in text.Value.EnumerateRunes())
        {
            using var typeface = SKFontManager.Default.MatchCharacter(rune.Value);
            if (typeface is null) return false;
            using var font = new SKFont(typeface, size);
            var glyph = font.GetGlyph(rune.Value);
            if (glyph == 0) return false;
            using var path = font.GetGlyphPath(glyph);
            if (path is not null) outline.AddPath(path, x, 0);
            x += font.MeasureText(rune.ToString());
        }
        text.Name = Svg + "path";
        text.Attribute("font-size")?.Remove();
        text.SetAttributeValue("d", outline.ToSvgPathData());
        text.RemoveNodes();
        return true;
    }
}
