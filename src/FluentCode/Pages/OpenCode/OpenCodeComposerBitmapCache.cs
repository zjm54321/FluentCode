using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using FluentCode.Services.Appearance;
using FluentCode.Services.OpenCode;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI.ViewManagement;

namespace FluentCode.Pages.OpenCode;

/// <summary>UI-thread bitmap cache. No editor mutations; the adapter applies prepared images in one guarded patch.</summary>
internal static class OpenCodeComposerBitmapCache
{
    internal sealed record Bitmap(byte[] Png, double Width, double Height, int Ascent, string Alt);
    internal readonly record struct Key(OpenCodeComposerInlineKind Kind, string Value, string Label, bool Skill, int Number, Guid? Attachment,
        string? Color, ElementTheme Theme, bool HighContrast, bool Online, string Options, string Font, double Size, double TextScale, double RasterScale, long Colors)
    {
        internal double EffectiveFontSize => OpenCodeComposerNativeGeometry.FontSize(Size, TextScale);
    }

    /// <summary>
    /// One chip as XAML. The picture in the document is rendered from it and the chip the input box shows live is it, so the
    /// two cannot drift apart: BuildAsync is the only place a composer chip is put together.
    /// </summary>
    internal sealed class ChipVisual
    {
        private readonly Grid _clipped;
        private readonly double _lineHeight;
        private readonly double _baseline;
        private OpenCodeComposerNativeGeometry.ChipRasterPlan? _plan;

        internal ChipVisual(Key key, Grid root, Grid clipped, Border border, TextBlock label, FrameworkElement icon, string alt,
            double lineHeight, double baseline)
        {
            Key = key;
            Root = root;
            _clipped = clipped;
            Border = border;
            Label = label;
            Icon = icon;
            Alt = alt;
            _lineHeight = lineHeight;
            _baseline = baseline;
        }

        internal Key Key { get; }
        /// <summary>The element that is rendered to the picture or shown live.</summary>
        internal Grid Root { get; }
        internal Border Border { get; }
        internal TextBlock Label { get; }
        internal FrameworkElement Icon { get; }
        internal string Alt { get; }

        /// <summary>
        /// Gives the chip the box of its picture. Root must be in a live tree, where it is measured with the display's
        /// layout rounding; the box is decided once.
        /// </summary>
        internal OpenCodeComposerNativeGeometry.ChipRasterPlan Size()
        {
            if (_plan is { } sized) return sized;
            Root.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            var plan = OpenCodeComposerNativeGeometry.ChipRaster(Root.DesiredSize.Width, _lineHeight, _baseline, Key.RasterScale);
            var layoutWidth = plan.LayoutWidth(Key.RasterScale);
            var layoutHeight = plan.LayoutHeight(Key.RasterScale);
            Root.Width = layoutWidth;
            Root.Height = layoutHeight;
            _clipped.Clip = new RectangleGeometry { Rect = new(0, 0, layoutWidth, layoutHeight) };
            _plan = plan;
            return plan;
        }
    }

    private static readonly Dictionary<Key, Bitmap> Cache = new();
    private static long _colors;
    internal const string SessionGlyph = "\uE8F2"; // OpenCodeSessionLinkHost.Glyph; this file also builds without the host.
    internal static Func<OpenCodeLinkChip, bool, FrameworkElement>? SiteIcon { get; set; }
    internal static Func<bool> OnlineEnabled { get; set; } = () => false;
    internal static Func<string> IconOptions { get; set; } = () => "";
    internal static void InvalidateColors() { _colors++; Cache.Clear(); }

    /// <summary>Everything a chip's look depends on. Equal keys give the same picture and the same live chip.</summary>
    internal static Key KeyFor(OpenCodeComposerEditor editor, OpenCodeComposerInlineToken token)
    {
        var scale = editor.XamlRoot?.RasterizationScale ?? 1;
        var textScale = editor.EffectiveTextScale;
        return new Key(token.Kind, token.Value, token.Label, token.IsSkill, token.Number, token.AttachmentId, token.Color, editor.ActualTheme,
            new AccessibilitySettings().HighContrast, OnlineEnabled(), IconOptions(), editor.FontFamily.Source, editor.FontSize, textScale, scale, _colors);
    }

    internal static async Task<Bitmap> GetAsync(OpenCodeComposerEditor editor, OpenCodeComposerInlineToken token, byte[]? thumbnail)
    {
        var key = KeyFor(editor, token);
        var scale = key.RasterScale;
        var iconSize = Math.Min(14 * key.TextScale, editor.LineMetrics.Height - 2);
        OpenCodeComposerNativeGeometry.ImageSize(iconSize, iconSize, 0);
        if (Cache.TryGetValue(key, out var cached))
        {
            OpenCodeComposerNativeGeometry.ImageSize(cached.Width, cached.Height, cached.Ascent);
            OpenCodeComposerNativeGeometry.RasterSize(cached.Width, cached.Height, scale);
            return cached;
        }
        if (editor.Parent is not Panel parent) throw new InvalidOperationException("Composer bitmap rendering requires its editor panel.");
        var chip = await BuildAsync(editor, token, thumbnail, key);
        var visual = chip.Root;
        var alt = chip.Alt;
        // A connected offscreen staging visual, never a per-character overlay or hit-test surface.
        var staging = new Grid { Width = 0, Height = 0, IsHitTestVisible = false,
            RenderTransform = new TranslateTransform { X = -10000, Y = -10000 } };
        staging.Children.Add(visual);
        parent.Children.Add(staging);
        try
        {
            var plan = chip.Size();
            double width = plan.Width, height = plan.Height;
            var ascent = plan.Ascent;
            staging.UpdateLayout();
            visual.Arrange(new(0, 0, plan.LayoutWidth(scale), plan.LayoutHeight(scale)));
            var target = new RenderTargetBitmap();
            // No requested size: RenderAsync's size arguments are DIPs that it multiplies by the display scale again,
            // so passing pixels made the bitmap scale-squared. RichEdit reduces the picture to one pixel per DIP either
            // way (OpenCodeComposerNativeGeometry.ChipRaster): this saves pixels, it does not sharpen the chip.
            await target.RenderAsync(visual);
            var pixels = await target.GetPixelsAsync();
            var rendered = new byte[pixels.Length];
            using (var reader = DataReader.FromBuffer(pixels)) reader.ReadBytes(rendered);
            var bytes = OpenCodeComposerNativeGeometry.FitPixels(rendered, target.PixelWidth, target.PixelHeight, plan.PixelWidth, plan.PixelHeight);
            var visible = false;
            for (var index = 3; index < bytes.Length; index += 4)
                if (bytes[index] != 0) { visible = true; break; }
            if (!visible) throw new InvalidOperationException("Composer chip bitmap has no visible pixels.");
            using var stream = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)plan.PixelWidth,
                (uint)plan.PixelHeight, 96 * scale, 96 * scale, bytes);
            await encoder.FlushAsync();
            stream.Seek(0);
            using var pngReader = new DataReader(stream);
            await pngReader.LoadAsync((uint)stream.Size);
            var png = new byte[(int)stream.Size];
            pngReader.ReadBytes(png);
            var result = new Bitmap(png, width, height, ascent, alt);
            if (Cache.Count >= 256) { using var keys = Cache.Keys.GetEnumerator(); if (keys.MoveNext()) Cache.Remove(keys.Current); }
            Cache[key] = result;
            return result;
        }
        finally { parent.Children.Remove(staging); }
    }

    /// <summary>Builds a chip for the editor's current look. It is not in any tree yet and has no box: see ChipVisual.Size.</summary>
    internal static Task<ChipVisual> BuildAsync(OpenCodeComposerEditor editor, OpenCodeComposerInlineToken token, byte[]? thumbnail)
        => BuildAsync(editor, token, thumbnail, KeyFor(editor, token));

    private static async Task<ChipVisual> BuildAsync(OpenCodeComposerEditor editor, OpenCodeComposerInlineToken token, byte[]? thumbnail, Key key)
    {
        var scale = key.RasterScale;
        var metrics = editor.LineMetrics;
        var iconSize = Math.Min(14 * key.TextScale, metrics.Height - 2);
        // Centred: the picture's width is rounded up to whole device pixels, and the spare width goes to both sides.
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
        var dark = key.Theme == ElementTheme.Dark;
        var foreground = editor.Foreground is SolidColorBrush solid ? new SolidColorBrush(solid.Color) : editor.Foreground;
        FrameworkElement icon;
        string alt;
        if (token.Kind == OpenCodeComposerInlineKind.Link && OpenCodeLinkChipParser.Parse(token.Value) is { } link)
        {
            alt = link.AccessibleName;
            var fallback = SiteIcon?.Invoke(link, dark) ?? new FontIcon { Glyph = "\uE774", FontSize = 14 };
            var favicon = await OpenCodeFaviconCache.Shared.GetAsync(link, key.Online, default);
            icon = favicon is { Length: > 0 } ? await ImageAsync(favicon, 16) : fallback;
        }
        else if (token.Kind == OpenCodeComposerInlineKind.Link && OpenCodeSessionLink.SessionId(token.Value) is { } session)
        {
            // The session chip of the conversation: the same glyph, in the colour of the text beside it.
            alt = (token.Label == OpenCodeSessionLink.ShortId(session) ? "会话 " : "会话：") + token.Label;
            icon = new FontIcon { Glyph = SessionGlyph, FontSize = 14, Foreground = foreground,
                FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"] };
        }
        else if (token.Kind is OpenCodeComposerInlineKind.Image or OpenCodeComposerInlineKind.Pdf)
        {
            alt = token.Label;
            icon = thumbnail is { Length: > 0 } ? await ImageAsync(thumbnail, (int)Math.Ceiling(iconSize))
                : new FontIcon { Glyph = token.Kind == OpenCodeComposerInlineKind.Pdf ? "\uEA90" : "\uEB9F", FontSize = 16 };
        }
        else
        {
            alt = (token.IsSkill ? "技能，" : "智能体，") + token.Label;
            if (!key.HighContrast && OpenCodeAgentIcons.ThemeBrushKey(token.Value) is { } themeKey)
                foreground = ThemeResources.Brush(key.Theme, themeKey);
            else if (!key.HighContrast)
            {
                var color = OpenCodeAgentIcons.Color(token.Value, token.Color, dark);
                var rgb = uint.Parse(color.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            }
            icon = new FontIcon { Glyph = token.IsSkill ? "\uE8A5" : OpenCodeAgentIcons.Glyph(token.Value), FontSize = 14,
                FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"], Foreground = foreground };
        }
        content.Children.Add(new Viewbox { Child = icon, Width = iconSize, Height = iconSize, VerticalAlignment = VerticalAlignment.Center });
        var label = new TextBlock { Text = token.Label, FontFamily = new FontFamily(key.Font), FontSize = key.EffectiveFontSize,
            IsTextScaleFactorEnabled = false,
            LineHeight = metrics.Height, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            Foreground = foreground, VerticalAlignment = VerticalAlignment.Top, MaxWidth = 260,
            TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        label.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        // The text's baseline sits on a whole pixel row of the bitmap. (The screen does not show the bitmap one to one:
        // see OpenCodeComposerNativeGeometry.ChipRaster.)
        var line = OpenCodeComposerNativeGeometry.ChipRaster(1, metrics.Height, label.BaselineOffset, scale);
        label.RenderTransform = new TranslateTransform { Y = line.LayoutBaseline(scale) - label.BaselineOffset };
        content.Children.Add(label);
        var border = new Border { CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1), RequestedTheme = key.Theme,
            Background = key.HighContrast ? SystemBrush("SystemColorWindowColorBrush", dark ? Colors.Black : Colors.White)
                : new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(0x13, 255, 255, 255) : Windows.UI.Color.FromArgb(0x0B, 0, 0, 0)),
            BorderBrush = key.HighContrast ? SystemBrush("SystemColorWindowTextColorBrush", dark ? Colors.White : Colors.Black)
                : new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(0x1D, 255, 255, 255) : Windows.UI.Color.FromArgb(0x1B, 0, 0, 0)) };
        var visual = new Grid { Height = metrics.Height, RequestedTheme = key.Theme };
        // The rendered size is the bounds of the element and its children. The clip keeps the shifted label from
        // growing those bounds, which would move the whole chip off the pixel grid (same tag,
        // src/dxaml/xcp/core/core/elements/uielement.cpp, CUIElement::ApplyUIEClipToBounds).
        var clipped = new Grid();
        clipped.Children.Add(border);
        clipped.Children.Add(content);
        visual.Children.Add(clipped);
        return new ChipVisual(key, visual, clipped, border, label, icon, alt, metrics.Height, label.BaselineOffset);
    }
    private static Brush SystemBrush(string name, Windows.UI.Color fallback)
        => Application.Current.Resources.TryGetValue(name, out var value) && value is Brush brush ? brush : new SolidColorBrush(fallback);
    private static async Task<FrameworkElement> ImageAsync(byte[] bytes, int size)
    {
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream)) { writer.WriteBytes(bytes); await writer.StoreAsync(); writer.DetachStream(); }
        stream.Seek(0);
        var bitmap = new BitmapImage { DecodePixelHeight = size * 2, DecodePixelWidth = size * 2 };
        try { await bitmap.SetSourceAsync(stream); }
        catch (Exception) { return new FontIcon { Glyph = "\uEB9F", FontSize = 16 }; }
        return new Image { Source = bitmap, Width = size, Height = size, Stretch = Stretch.UniformToFill };
    }
}
