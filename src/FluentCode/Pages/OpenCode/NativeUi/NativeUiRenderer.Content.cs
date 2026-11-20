// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.NativeUi;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace FluentCode.Pages.OpenCode;

internal sealed partial class NativeUiRenderer
{
    private sealed class ListSlotRow
    {
        internal readonly Grid Row = new() { ColumnSpacing = NativeUiTheme.Gap(3) };
        internal readonly StackPanel Body = new() { Spacing = NativeUiTheme.Gap(2) };
        internal readonly TextBlock Marker = NativeUiComponentTheme.Text("", true, tabular: true);
        internal readonly Border Line = new() { Width = 1, MinHeight = 24, HorizontalAlignment = HorizontalAlignment.Center };
        internal ListSlotRow()
        {
            Row.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); Row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            Row.Children.Add(new StackPanel { MinWidth = 20, Children = { Marker, Line } });
            Grid.SetColumn(Body, 1); Row.Children.Add(Body);
        }
    }
    private Visual? CreateContent(string type, string key, int depth)
    {
        switch (type)
        {
            case "Label": case "Math":
                var text = NativeUiComponentTheme.Text(""); var textVisual = new Visual(text);
                textVisual.Apply = node => { text.Text = S(node, type == "Math" ? "tex" : "text"); text.FontFamily = type == "Math" ? new FontFamily("Cambria Math") : text.FontFamily; AutomationProperties.SetName(text, type == "Math" ? "公式原文 " + text.Text : text.Text); }; return textVisual;
            case "Code":
                var code = new OpenCodeRichTextPresenter(nativeUiSandbox: true); var codeVisual = new Visual(code.Element);
                codeVisual.Apply = node => { var source = S(node, "code"); var fence = new string('`', Math.Max(3, Regex.Matches(source, "`+").Select(match => match.Length + 1).DefaultIfEmpty(3).Max())); var language = Regex.Replace(S(node, "language"), "[^a-zA-Z0-9_+-]", ""); code.Render(fence + language + "\n" + source + "\n" + fence, OpenCodeRichTextStyle.Body); }; return codeVisual;
            case "Quote":
                var quoteText = NativeUiComponentTheme.Text(""); var cite = NativeUiComponentTheme.Text("", true); var quotePanel = new StackPanel { Spacing = NativeUiTheme.Gap(2), Children = { quoteText, cite } }; var quote = new Border { Child = quotePanel, BorderThickness = new(3, 0, 0, 0), Padding = new(NativeUiTheme.Gap(3), NativeUiTheme.Gap(1), 0, NativeUiTheme.Gap(1)) }; var quoteVisual = new Visual(quote);
                quoteVisual.Apply = node => { quoteText.Text = S(node, "text"); cite.Text = S(node, "cite"); cite.Visibility = cite.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; quote.BorderBrush = RoleBrush(NativeUiTokens.QuoteBar); }; return quoteVisual;
            case "Link":
                var link = new HyperlinkButton(); var linkVisual = new Visual(link);
                link.Click += async (_, _) => { if (!linkVisual.Disposed) await OpenAsync(S(linkVisual.Model, "url")); };
                // A target that cannot be opened disables the link and the tooltip says why instead of repeating it, so a
                // URL that carries a password is never put on screen by the card.
                linkVisual.Apply = node => { var refusal = NativeUiSafety.UrlRefusal(S(node, "url")); link.Content = S(node, "text"); link.IsEnabled = refusal is null && !_runtime.IsExecuting; ToolTipService.SetToolTip(link, refusal ?? S(node, "url")); }; return linkVisual;
            case "ListItem":
                // Inside a List the List draws the marker column (below). Anywhere else nothing did, so the item's own
                // `marker` was dropped; it now sits in the same place, with the same width, gap and text style.
                var item = new StackPanel { Spacing = NativeUiTheme.Gap(1) }; var ownMarker = NativeUiStyleMath.ListItemOwnsMarker(key);
                var itemMarker = NativeUiComponentTheme.Text("", true, tabular: true); itemMarker.MinWidth = 20; itemMarker.Margin = new Thickness(0, 0, NativeUiTheme.Gap(3), 0); itemMarker.Visibility = Visibility.Collapsed;
                var itemRow = new Grid { ColumnDefinitions = { new() { Width = GridLength.Auto }, new() { Width = new(1, GridUnitType.Star) } }, Children = { itemMarker, item } }; Grid.SetColumn(item, 1);
                var itemVisual = new Visual(itemRow);
                itemVisual.Apply = node =>
                {
                    var nodes = new List<UIElement> { NativeUiComponentTheme.Text(S(node, "title")) }; if (S(node, "description").Length > 0) nodes.Add(NativeUiComponentTheme.Text(S(node, "description"), true)); nodes.AddRange(Children(P(node, "children"), key + "/children", depth + 1)); Sync(item, nodes);
                    itemMarker.Text = ownMarker ? S(node, "marker") : ""; itemMarker.Visibility = itemMarker.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                }; return itemVisual;
            case "List":
                var list = new StackPanel { Spacing = NativeUiTheme.Gap(2) }; var listVisual = new Visual(list); var rows = new List<ListSlotRow>();
                listVisual.Apply = node =>
                {
                    var values = P(node, "items") as IReadOnlyList<object?> ?? []; var children = new List<UIElement>();
                    if (rows.Count > values.Count) rows.RemoveRange(values.Count, rows.Count - values.Count);
                    for (var i = 0; i < values.Count; i++)
                    {
                        if (i == rows.Count) rows.Add(new ListSlotRow());
                        var row = rows[i];
                        var custom = values[i] is NativeUiElement entry ? S(entry, "marker") : "";
                        var marker = custom.Length > 0 ? custom : S(node, "marker") switch { "none" => "", "number" => (i + 1).ToString(CultureInfo.InvariantCulture), _ => "•" };
                        row.Marker.Text = marker; row.Line.Background = ComponentBrush("faint");
                        row.Line.Visibility = B(node, "timeline") && i < values.Count - 1 ? Visibility.Visible : Visibility.Collapsed;
                        Slot(row.Body, values[i], key + "/items/" + i, depth); children.Add(row.Row);
                    }
                    Sync(list, children);
                }; return listVisual;
            case "Flashcard":
                var flashFace = new StackPanel { Spacing = NativeUiTheme.Gap(2) }; var flashHint = NativeUiComponentTheme.Text("", true);
                var flashContent = new StackPanel { Spacing = NativeUiTheme.Gap(2), Children = { flashFace, flashHint } };
                var flash = new Button { Content = flashContent, HorizontalContentAlignment = HorizontalAlignment.Stretch, HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 140, Padding = new(NativeUiTheme.Gap(4)) }; var flashVisual = new Visual(flash);
                var flipKey = "$ui:" + key + ":flipped";
                flash.Click += (_, _) => { if (!flashVisual.Disposed) _runtime.TrySetField(flipKey, null, _runtime.Field(flipKey, false) is not true); };
                // The adapter owns which face is on screen; it hands that face to this callback, so the painted side
                // can never disagree with the flip that is actually current.
                void RenderFace(bool flipped)
                {
                    var node = flashVisual.Model;
                    Slot(flashFace, P(node, flipped ? "back" : "front"), key + (flipped ? "/back" : "/front"), depth);
                    flashHint.Text = flipped ? "点击返回正面" : S(node, "hint") is { Length: > 0 } hint ? hint : "点击翻面";
                    AutomationProperties.SetName(flash, flipped ? "闪卡背面，点击返回" : "闪卡正面，点击翻面");
                }
                var flip = NativeUiCommunityEffects.Flip(flash, RenderFace, Repaint);
                // Every pass reports the wanted face and the adapter paints the one that shows: mid-turn that is
                // still the old face. The face changes edge-on, in a pass of its own that the adapter asks for.
                flashVisual.Apply = node => flip.Request(_runtime.Field(flipKey, false) is true);
                flashVisual.Cleanup = flip.Dispose; return flashVisual;
            case "Celebration":
                // The burst, its 640x100 footprint and its teardown live in the effects adapter.
                var celebration = NativeUiCommunityEffects.Celebration(); var celebrationVisual = new Visual(celebration.Host);
                celebrationVisual.Apply = node => celebration.SetActive(B(node, "when"));
                celebrationVisual.Cleanup = celebration.Dispose; return celebrationVisual;
            case "Icon":
                var iconHost = new ContentControl(); var iconVisual = new Visual(iconHost);
                iconVisual.Apply = node => { var icon = NativeUiTheme.Icon(S(node, "name")); if (icon is not null) { icon.FontSize = S(node, "size") switch { "sm" => 14, "lg" => 24, "xl" => 32, _ => 16 }; if (S(node, "color").Length > 0) icon.Foreground = ComponentBrush(S(node, "color")); } iconHost.Content = icon; AutomationProperties.SetName(iconHost, S(node, "name")); }; return iconVisual;
            case "Image": return CreateImage(key);
            case "SearchImage":
                var searchPanel = new StackPanel { Spacing = NativeUiTheme.Gap(2) }; var searchText = NativeUiComponentTheme.Text(""); var searchButton = new Button { Content = "在浏览器中搜索图片" }; var searchPreview = MediaPreview("image", searchText, searchButton); searchPanel.Children.Add(searchPreview); searchPanel.Children.Add(NativeUiComponentTheme.Text("图片搜索 · 确认后在浏览器中查看，不自动联网", true)); var searchVisual = new Visual(searchPanel);
                searchButton.Click += async (_, _) => { if (!searchVisual.Disposed) await OpenAsync("https://www.google.com/search?tbm=isch&q=" + Uri.EscapeDataString(S(searchVisual.Model, "query"))); };
                searchVisual.Apply = node => { searchText.Text = S(node, "query"); searchPreview.Height = Math.Clamp(320 / Math.Clamp(N(node, "aspectRatio", 1.5), .2, 5), 80, 320); searchPreview.CornerRadius = NativeUiComponentTheme.Radius(P(node, "radius")); }; return searchVisual;
            case "YouTube": return CreateYouTube();
            case "Video": case "Audio": return CreateMedia(type);
            case "ImageGallery": return CreateGallery();
            case "Map": case "MapMarker": return CreateMap(type, key);
            default: return null;
        }
    }
    private static Border MediaPreview(string glyph, TextBlock title, Button action)
    {
        var content = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16) };
        if (NativeUiTheme.Icon(glyph) is { } icon) { icon.FontSize = 32; icon.HorizontalAlignment = HorizontalAlignment.Center; content.Children.Add(icon); }
        title.TextAlignment = TextAlignment.Center; action.HorizontalAlignment = HorizontalAlignment.Center;
        content.Children.Add(title); content.Children.Add(action);
        return new Border { Child = content, Height = 180, CornerRadius = new CornerRadius(4), Style = OpenCodeThemedXaml.BrushStyle("Border", ("Background", "SubtleFillColorSecondaryBrush")) };
    }
    private Visual CreateImage(string key)
    {
        var panel = new StackPanel { Spacing = NativeUiTheme.Gap(2) }; var description = NativeUiComponentTheme.Text(""); var urlText = NativeUiComponentTheme.Text("", true); var load = new Button { Content = "点击加载" }; var image = new Image { Visibility = Visibility.Collapsed, MaxHeight = 480 }; var placeholder = MediaPreview("image", description, load); var frame = new Border { Child = new Grid { Children = { image, placeholder } } };
        panel.Children.Add(frame); panel.Children.Add(urlText); var visual = new Visual(panel); string current = ""; var generation = 0; var aspect = 1.5;
        var auto = new AutoStart(panel); CancellationTokenSource? pending = null; var requested = false; var loading = false;
        // Ends whatever load is under way: its result is dropped and its place in the download queue is given up.
        void Abandon() { generation++; loading = false; pending?.Cancel(); pending?.Dispose(); pending = null; }
        void ImageSize() { image.Height = placeholder.Height = Math.Clamp((frame.ActualWidth > 0 ? frame.ActualWidth : 320) / (NativeUiFlex.PictureOfRow(panel) ? 4d / 3 : aspect), 80, 480); }
        frame.SizeChanged += (_, _) => ImageSize();
        // One routine for both ways in. byItself: the card started it, so it takes one of the shared download
        // places; a click never waits for one.
        async Task Load(bool byItself)
        {
            if (visual.Disposed || !NativeUiMediaPolicy.Https(current)) return;
            Abandon(); pending = new(); var token = pending.Token;
            var source = current; var version = generation; requested = loading = true; NativeUiFocus.Release(load); load.IsEnabled = false; load.Content = "正在加载…";
            try
            {
                byte[] bytes;
                using (byItself ? await NativeUiAutoLoad.Downloads.EnterAsync(token) : null) bytes = await NativeUiImages.LoadAsync(source, token);
                if (visual.Disposed || version != generation) return;
                using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                using (var writer = new Windows.Storage.Streams.DataWriter(stream)) { writer.WriteBytes(bytes); await writer.StoreAsync(); writer.DetachStream(); }
                stream.Seek(0); var bitmap = new BitmapImage { DecodePixelWidth = 1280 }; await bitmap.SetSourceAsync(stream);
                if (visual.Disposed || version != generation) return;
                image.Source = bitmap; image.Visibility = Visibility.Visible; NativeUiFocus.Release(placeholder); placeholder.Visibility = Visibility.Collapsed;
            }
            catch (Exception error) { if (!visual.Disposed && version == generation) { load.Content = "加载失败，点击重试"; ToolTipService.SetToolTip(load, NativeUiAutoLoad.FailureText(error)); load.IsEnabled = true; } }
            finally { if (version == generation) loading = false; }
        }
        load.Click += async (_, _) => await Load(false);
        visual.Apply = node =>
        {
            var source = S(node, "src"); description.Text = S(node, "alt"); urlText.Text = source;
            if (source != current) { Abandon(); current = source; requested = false; image.Source = null; image.Visibility = Visibility.Collapsed; placeholder.Visibility = Visibility.Visible; load.Content = "点击加载"; }
            var decision = LoadDecision("Image", source);
            load.IsEnabled = decision != NativeUiAutoLoadDecision.Refused && !loading; if (decision == NativeUiAutoLoadDecision.Refused) load.Content = "仅支持 HTTPS 图片";
            image.Stretch = S(node, "fit") == "contain" ? Stretch.Uniform : Stretch.UniformToFill; aspect = Math.Clamp(N(node, "aspectRatio", 1.5), 0.2, 5); ImageSize(); AutomationProperties.SetName(image, S(node, "alt"));
            frame.CornerRadius = placeholder.CornerRadius = NativeUiComponentTheme.Radius(P(node, "radius"));
            // The frame already has the picture's height (ImageSize), so nothing moves when it arrives. A failed
            // load is not tried again by itself: the button says so and retries.
            auto.Want(decision == NativeUiAutoLoadDecision.Automatic && !requested, () => _ = Load(true));
        }; visual.Cleanup = () => { auto.Detach(); Abandon(); image.Source = null; }; return visual;
    }
}
