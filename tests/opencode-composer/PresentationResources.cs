using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;

internal static partial class Program
{
    // Source/resource contracts only: actual theme resolution and glyph rendering need the desktop pass.
    private static void PresentationResources()
    {
        var before = checks;
        var repo = SplashRepo();
        string Source(string name) => File.ReadAllText(Path.Combine(repo, "src/FluentCode/Pages/OpenCode", name));
        var bitmap = Source("OpenCodeComposerBitmapCache.cs");
        Check(bitmap.Contains("FontFamily = (FontFamily)Application.Current.Resources[\"SymbolThemeFontFamily\"]", StringComparison.Ordinal)
            && !bitmap.Contains("Segoe Fluent Icons", StringComparison.Ordinal), "bitmap glyphs use the platform symbol font resource, not a machine-specific font literal");
        Check(bitmap.Contains("FontFamily = new FontFamily(key.Font)", StringComparison.Ordinal)
            && bitmap.Contains("editor.FontFamily.Source, editor.FontSize, textScale, scale, _colors", StringComparison.Ordinal)
            && bitmap.Contains("var textScale = editor.EffectiveTextScale;") && bitmap.Contains("FontSize = key.EffectiveFontSize"),
            "atomic chip labels and bitmap cache retain editor font/size/text/raster scale identity");
        var editor = Source("OpenCodeComposerEditor.cs");
        var overlay = Source("OpenCodeComposerEditor.ChipOverlay.cs");
        var pointer = Source("OpenCodeComposerEditor.Pointer.cs");
        var viewLinks = Source("OpenCodeComposerView.LinkChips.cs");
        var render = editor[editor.IndexOf("private async Task RenderNativeAsync(", StringComparison.Ordinal)..];
        Check(editor.Contains("RegisterPropertyChangedCallback(FontSizeProperty, (_, _) => QueueNativeRender());")
            && editor.Contains("RegisterPropertyChangedCallback(FontFamilyProperty, (_, _) => QueueNativeRender());")
            && editor.Contains("RegisterPropertyChangedCallback(IsTextScaleFactorEnabledProperty, (_, _) => QueueNativeRender());")
            && editor.Contains("{FontFamily.Source}|{FontSize}|{EffectiveTextScale}")
            && overlay.Contains("current.Visual.Key == key") && bitmap.Contains("Cache.TryGetValue(key, out var cached)"),
            "effective font changes invalidate the projection and separate both live and bitmap cache entries");
        var turn = render.IndexOf("await turn.Task;", StringComparison.Ordinal);
        var prepare = render.IndexOf("await PrepareLiveChipAsync", StringComparison.Ordinal);
        var patch = render.IndexOf("Document.SetText(", StringComparison.Ordinal);
        Check(turn >= 0 && turn < prepare && prepare < patch && render.Contains("if (_nativeStyle != style)")
            && render.Contains("_model.SameContent(document) && style == StyleKey"),
            "warm-cache style renders wait past the property callback and cannot commit superseded metrics");
        Check(pointer.Contains("TransformToVisual(presenter).TransformPoint(point)") && pointer.Contains("box = LiveChipViewportBox(chip);")
            && overlay.Contains("_chipShift.X - _chipClip.X, _chipShift.Y - _chipClip.Y")
            && pointer.Contains("ReadTextViewport(_contentScroller?.VerticalOffset ?? 0).ToNative(local.Y"),
            "live pointer input reads the painted box; dragging through ordinary text inverts the scroll for TOM");
        Check(editor.Contains("scroller.ContextRequested += OnChipContextRequested;")
            && viewLinks.Contains("editor.TakeChipContextPoint()") && viewLinks.Contains("editor.HitToken(pointer)")
            && viewLinks.Contains("editor.HitToken(point.Position)") && overlay.Contains("ChipViewportChanged?.Invoke();"),
            "pointer menus, Ctrl+click and hover use the same scrolled hit geometry; keyboard menus retain the caret");
        Check(overlay.Contains("active ? SelectionHighlightColor : SelectionHighlightColorWhenNotFocused")
            && overlay.Contains("UIElementType.HighlightText") && overlay.Contains("UIElementType.Highlight)")
            && overlay.Contains("SelectionInk(highlight.R, highlight.G, highlight.B)")
            && overlay.Contains("visual.Border.Background = fill;") && overlay.Contains("shape.Fill = ink")
            && overlay.Contains("visual.Label.Foreground = ink;") && overlay.Contains("icon.Foreground = ink"),
            "selected labels, glyphs and vector marks use contrasting ink on the effective fill, preserving the system HC pair");
        Check(bitmap.Contains("token.Color, editor.ActualTheme,") && bitmap.Contains("var dark = key.Theme == ElementTheme.Dark;")
            && bitmap.Contains("SystemBrush(\"SystemColorWindowColorBrush\"") && bitmap.Contains("SystemBrush(\"SystemColorWindowTextColorBrush\"")
            && !bitmap.Contains("TextFillColorPrimaryBrush")
            && editor.Contains("Application.Current.Resources[\"DefaultRichEditBoxStyle\"]"),
            "composer paint follows editor ActualTheme; app lookups retain only the shared style, symbol font and HC system brushes");
        var view = Source("OpenCodeComposerView.cs");
        foreach (var element in new[] { "_mentionQueryText", "title", "where", "name", "h" })
            Check(view.Contains($"AppFonts.Apply({element}, AppFontSlot.Monospace);", StringComparison.Ordinal),
                "composer candidate font tracks the user monospace slot: " + element);
        var picker = Source("OpenCodePickerFlyout.cs");
        // The fixed presenter chrome moved to App.xaml; the body font and the owner-dependent width stay per open.
        Check(picker.Contains("BasedOn = OpenCodeInteractionUi.TryStyle(\"OpenCodePickerFlyoutPresenterStyle\")", StringComparison.Ordinal)
            && picker.Contains("Application.Current.Resources.TryGetValue(FluentCode.Services.Appearance.AppFonts.BodyResourceKey, out var bodyFont)", StringComparison.Ordinal)
            && picker.Contains("new Setter(Control.FontFamilyProperty, bodyFont)", StringComparison.Ordinal)
            && !picker.Contains("XamlReader", StringComparison.Ordinal),
            "explicit picker presenter reads the body font on every open and takes its fixed chrome from the shared style");
        Check(picker.Contains("new Setter(FrameworkElement.MaxWidthProperty, Math.Max(1, anchor.XamlRoot.Size.Width - 24))", StringComparison.Ordinal),
            "picker presenter keeps its owner-dependent width");
        var pickerStyle = XDocument.Load(Path.Combine(repo, "src/FluentCode/App.xaml")).Descendants()
            .Single(s => s.Name.LocalName == "Style" && s.Attributes().Any(a => a.Name.LocalName == "Key" && a.Value == "OpenCodePickerFlyoutPresenterStyle"));
        var pickerSetters = pickerStyle.Elements().Where(e => e.Name.LocalName == "Setter")
            .Select(e => (string?)e.Attribute("Property") + "=" + (string?)e.Attribute("Value")).ToArray();
        Check((string?)pickerStyle.Attribute("TargetType") == "FlyoutPresenter" && pickerStyle.Attribute("BasedOn") is null
            && pickerSetters.SequenceEqual(new[] { "CornerRadius={ThemeResource OverlayCornerRadius}", "Padding=4", "MinWidth=0" }),
            "shared picker presenter style keeps the overlay radius, padding 4 and no minimum width, and nothing else");
        var dialogs = Source("OpenCodeComposerNativeDialogs.cs");
        Check(dialogs.Contains("Style = OpenCodeInteractionUi.TryStyle(\"SubtleButtonStyle\")", StringComparison.Ordinal)
            && dialogs.Contains("Debug.Assert(favorite.Style is not null", StringComparison.Ordinal),
            "model favorite keeps its optional native subtle style with a Debug resolution assertion");
        Check(Source("OpenCodeContextMenu.cs").Contains("Style = OpenCodeInteractionUi.TryStyle(\"OpenCodeDividerSurfaceStyle\")", StringComparison.Ordinal),
            "context separator reuses the same-value divider resource");
        Check(Source("OpenCodeUserAttachmentsView.cs").Contains("Style = OpenCodeInteractionUi.TryStyle(\"OpenCodeSubtleSurfaceStyle\")", StringComparison.Ordinal),
            "noninteractive attachment chip reuses the same-value subtle surface resource");

        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var app = XDocument.Load(Path.Combine(repo, "src/FluentCode/App.xaml"));
        var cautionIcon = app.Descendants(xaml + "Style").Single(s => (string?)s.Attribute(x + "Key") == "OpenCodeCautionIconStyle");
        Check((string?)cautionIcon.Attribute("TargetType") == "FontIcon"
            && cautionIcon.Elements(xaml + "Setter").Count() == 1
            && (string?)cautionIcon.Element(xaml + "Setter")?.Attribute("Property") == "Foreground"
            && (string?)cautionIcon.Element(xaml + "Setter")?.Attribute("Value") == "{ThemeResource SystemFillColorCautionBrush}",
            "existing caution icon resource changes foreground only");
        var cautionText = app.Descendants(xaml + "Style").Single(s => (string?)s.Attribute(x + "Key") == "OpenCodeQuestionCautionTextStyle");
        Check((string?)cautionText.Attribute("TargetType") == "TextBlock"
            && (string?)cautionText.Attribute("BasedOn") == "{StaticResource CaptionTextBlockStyle}"
            && cautionText.Elements(xaml + "Setter").Count() == 1
            && (string?)cautionText.Element(xaml + "Setter")?.Attribute("Property") == "Foreground"
            && (string?)cautionText.Element(xaml + "Setter")?.Attribute("Value") == "{ThemeResource SystemFillColorCautionBrush}",
            "unavailable command caption preserves caption ramp and caution foreground");
        foreach (var (key, property, resource) in new[]
        {
            ("OpenCodeDividerSurfaceStyle", "Background", "DividerStrokeColorDefaultBrush"),
            ("OpenCodeSubtleSurfaceStyle", "Background", "SubtleFillColorSecondaryBrush"),
            ("OpenCodeCautionBadgeStyle", "Background", "SystemFillColorCautionBackgroundBrush"),
        })
        {
            var style = app.Descendants(xaml + "Style").Single(s => (string?)s.Attribute(x + "Key") == key);
            var setters = style.Elements(xaml + "Setter").ToArray();
            Check((string?)style.Attribute("TargetType") == "Border" && style.Attribute("BasedOn") is null
                && setters.Length == 1 && (string?)setters[0].Attribute("Property") == property
                && (string?)setters[0].Attribute("Value") == "{ThemeResource " + resource + "}",
                "same-value resource has no extra geometry or behavior: " + key);
        }
        Console.WriteLine($"PASS presentation resources: {checks - before} source/resource assertions; no native XAML resolution.");
    }
}
