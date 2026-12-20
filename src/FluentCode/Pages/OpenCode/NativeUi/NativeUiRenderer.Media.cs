// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.Appearance;
using FluentCode.Services.NativeUi;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace FluentCode.Pages.OpenCode;

internal sealed partial class NativeUiRenderer
{
    internal Func<string, Task<NativeUiHostResult>>? OpenBrowser { get; set; }
    internal Func<string, string, CancellationToken, Task<NativeUiMediaAsset>>? MediaAssetLoader { get; set; }
    /// <summary>
    /// <paramref name="automaticLimit"/>: the longest file a card fetches by itself (audio and video). A host's own
    /// loader is held to the same limit, after the fact.
    /// </summary>
    private async Task<NativeUiMediaAsset> Asset(string source, string kind, CancellationToken cancellationToken, long? automaticLimit = null)
    {
        if (MediaAssetLoader is not { } loader) return await NativeUiMediaAssets.LoadAsync(source, kind, cancellationToken, automaticLimit);
        var asset = await loader(source, kind, cancellationToken);
        if (automaticLimit is { } limit && asset.Bytes.LongLength > limit) throw new NativeUiMediaTooLargeException(asset.Bytes.LongLength);
        return asset;
    }
    private static async Task<InMemoryRandomAccessStream> AssetStream(byte[] bytes)
    {
        var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream)) { writer.WriteBytes(bytes); await writer.StoreAsync(); writer.DetachStream(); }
        stream.Seek(0); return stream;
    }
    private Visual CreateMedia(string type)
    {
        var title = NativeUiComponentTheme.Text(""); var url = NativeUiComponentTheme.Text("", true); var load = new Button { Content = "点击加载" };
        var player = new MediaPlayer { AutoPlay = false }; var transport = new MediaTransportControls { IsCompact = false };
        var element = new MediaPlayerElement { AreTransportControlsEnabled = true, AutoPlay = false, TransportControls = transport, Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Stretch };
        element.SetMediaPlayer(player); var status = NativeUiComponentTheme.Text("点击后加载到卡片；不会自动播放。", true);
        // No full-window control: Windows App SDK 2.6.5 compiles IsFullWindow handling out
        // (#if false // DISABLE_FULL_WINDOW): https://github.com/microsoft/microsoft-ui-xaml,
        // branch winui3/release/2.6.5, src/dxaml/xcp/dxaml/lib/MediaPlayerElement_partial.cpp:257-263, 370-383.
        var panel = new StackPanel { Spacing = 8, Children = { title, url, load, element, status } }; var visual = new Visual(panel);
        var gate = new NativeUiLoadGate(); CancellationTokenSource? pending = null; InMemoryRandomAccessStream? stream = null; MediaSource? media = null; var version = 0;
        var auto = new AutoStart(panel); var automatic = false; bool? shown = null;
        void Stop()
        {
            version++; pending?.Cancel(); pending?.Dispose(); pending = null; player.Pause(); player.Source = null;
            media?.Dispose(); media = null; stream?.Dispose(); stream = null;
            // Waiting for a click, an empty player is hidden. Loading by itself, it keeps its place from the start,
            // so the card does not grow when the file arrives.
            element.Visibility = automatic && !visual.Disposed ? Visibility.Visible : Visibility.Collapsed;
        }
        var dispatcher = panel.DispatcherQueue;
        player.MediaOpened += (_, _) => dispatcher.TryEnqueue(() => { if (!visual.Disposed) status.Text = "已加载 · 使用原生播放控件。"; });
        player.MediaFailed += (_, _) => dispatcher.TryEnqueue(() => { if (!visual.Disposed) { status.Text = "媒体无法播放；请检查格式、编码或地址后重试。"; load.IsEnabled = true; } });
        void OnUnloaded(object sender, RoutedEventArgs args) { if (!visual.Disposed) player.Pause(); }
        element.Unloaded += OnUnloaded;
        // One routine for both ways in. byItself: the card started it, so it takes one of the shared download
        // places and stops at the automatic size limit; a click does neither. Nothing here ever starts playback.
        async Task Load(bool byItself)
        {
            if (visual.Disposed || !NativeUiMediaPolicy.Https(gate.Source) || !gate.Request()) return;
            Stop(); pending = new(); var token = pending.Token; var generation = version; NativeUiFocus.Release(load); load.IsEnabled = false; status.Text = "正在加载…";
            try
            {
                NativeUiMediaAsset asset;
                using (byItself ? await NativeUiAutoLoad.Downloads.EnterAsync(token) : null)
                    asset = await Asset(gate.Source, type == "Audio" ? "audio" : "video", token, byItself ? NativeUiAutoLoad.AutomaticMediaBytes : null);
                if (visual.Disposed || generation != version) return;
                var loaded = await AssetStream(asset.Bytes); if (visual.Disposed || generation != version) { loaded.Dispose(); return; }
                stream = loaded; media = MediaSource.CreateFromStream(stream, asset.ContentType); player.Source = media;
                element.Visibility = Visibility.Visible; load.Content = "重新加载"; status.Text = "媒体已加载；点击原生播放按钮开始。";
            }
            // Stop() moves the version on, so a cancellation that still belongs to this load is the time limit.
            catch (OperationCanceledException) { if (!visual.Disposed && generation == version) status.Text = "下载超时，请检查网络后重试。"; }
            catch (NativeUiMediaTooLargeException large) { if (!visual.Disposed && generation == version) status.Text = large.Message; }
            catch (Exception error) { if (!visual.Disposed && generation == version) status.Text = NativeUiAutoLoad.FailureText(error); }
            finally { if (!visual.Disposed && generation == version) load.IsEnabled = true; }
        }
        load.Click += async (_, _) => await Load(false);
        visual.Apply = node =>
        {
            var source = S(node, "src"); automatic = LoadDecision(type, source) == NativeUiAutoLoadDecision.Automatic;
            var changed = source != gate.Source; if (changed) { Stop(); gate.Bind(source); load.Content = "点击加载"; }
            if (media is null) element.Visibility = automatic ? Visibility.Visible : Visibility.Collapsed;
            if (shown != automatic || (automatic && changed)) { shown = automatic; if (!gate.Requested) status.Text = automatic ? "即将自动加载；不会自动播放。" : "点击后加载到卡片；不会自动播放。"; }
            title.Text = S(node, "title") is { Length: > 0 } label ? label : type == "Audio" ? "音频" : "视频"; url.Text = source;
            load.IsEnabled = NativeUiMediaPolicy.Https(source); element.Height = type == "Audio" ? 96 : Math.Clamp(N(node, "height", 300), 180, 480);
            AutomationProperties.SetName(element, title.Text); AutomationProperties.SetAutomationId(element, "NativeUi" + type);
            ToolTipService.SetToolTip(load, source);
            // A file that failed or was too long is not tried again by itself: the button retries.
            auto.Want(automatic && !gate.Requested, () => _ = Load(true));
        };
        visual.Cleanup = () => { auto.Detach(); element.Unloaded -= OnUnloaded; Stop(); element.SetMediaPlayer(null); player.Dispose(); }; return visual;
    }
    private Visual CreateGallery()
    {
        var title = NativeUiComponentTheme.Text(""); var urls = NativeUiComponentTheme.Text("", true); var load = new Button { Content = "加载图片集" }; var status = NativeUiComponentTheme.Text("点击后加载图片；选择大图可全尺寸查看。", true);
        var flip = new FlipView { Height = 320, Visibility = Visibility.Collapsed };
        // The stock pager that belongs to this FlipView: it shows the position in the set and pages the gallery
        // without a hand-built pager. It stays hidden for a single image, where pips would carry no information.
        var pager = new PipsPager { Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        AutomationProperties.SetName(pager, "图片导航"); AutomationProperties.SetAutomationId(pager, "NativeUiGalleryPager");
        var panel = new StackPanel { Spacing = 8, Children = { title, urls, load, flip, pager, status } };
        var visual = new Visual(panel); var gate = new NativeUiLoadGate(); CancellationTokenSource? pending = null; var generation = 0; ContentDialog? viewer = null; var navigating = false;
        var auto = new AutoStart(panel); var automatic = false; bool? shown = null;
        IReadOnlyDictionary<string, object?>[] images = [];
        void Reset()
        {
            generation++; pending?.Cancel(); pending?.Dispose(); pending = null; viewer?.Hide(); viewer = null;
            navigating = true;
            try
            {
                flip.Items.Clear(); flip.Visibility = pager.Visibility = Visibility.Collapsed; pager.NumberOfPages = -1; pager.SelectedPageIndex = 0;
                // Loading by itself, the gallery and its page dots keep their place from the start, so the card
                // does not grow as the pictures arrive.
                if (automatic && !visual.Disposed) { flip.Visibility = Visibility.Visible; pager.NumberOfPages = images.Length; pager.Visibility = images.Length > 1 ? Visibility.Visible : Visibility.Collapsed; }
            }
            finally { navigating = false; }
        }
        // Both directions are guarded: an empty FlipView reports -1, but PipsPager clamps negative selection to 0;
        // NumberOfPages = 0 clears all pips. A reset must not echo back into the FlipView. Source:
        // https://github.com/microsoft/microsoft-ui-xaml, branch winui3/release/2.6.5,
        // src/controls/dev/PipsPager/PipsPager.cpp:310-346, 418-446.
        flip.SelectionChanged += (_, _) =>
        {
            if (navigating || visual.Disposed) return;
            navigating = true;
            try { if (flip.SelectedIndex >= 0 && pager.SelectedPageIndex != flip.SelectedIndex) pager.SelectedPageIndex = flip.SelectedIndex; }
            finally { navigating = false; }
        };
        pager.SelectedIndexChanged += (_, _) =>
        {
            if (navigating || visual.Disposed) return;
            navigating = true;
            try { if (pager.SelectedPageIndex >= 0 && pager.SelectedPageIndex < flip.Items.Count && flip.SelectedIndex != pager.SelectedPageIndex) flip.SelectedIndex = pager.SelectedPageIndex; }
            finally { navigating = false; }
        };
        // The page dots only stand for pictures that are there.
        void Failed(string text) { status.Text = text; if (automatic) { pager.NumberOfPages = flip.Items.Count; pager.Visibility = flip.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed; } }
        // One routine for both ways in. byItself: the card started it, so each picture takes one of the shared
        // download places; a click never waits for one.
        async Task Load(bool byItself)
        {
            if (visual.Disposed || !gate.Request()) return;
            Reset(); pending = new(); var token = pending.Token; var version = generation; NativeUiFocus.Release(load); load.IsEnabled = false; status.Text = "正在加载图片集…";
            try
            {
                foreach (var entry in images)
                {
                    var source = NativeUiValues.Text(entry.GetValueOrDefault("src")); var alt = NativeUiValues.Text(entry.GetValueOrDefault("alt"));
                    NativeUiMediaAsset asset;
                    using (byItself ? await NativeUiAutoLoad.Downloads.EnterAsync(token) : null) asset = await Asset(source, "image", token);
                    if (visual.Disposed || version != generation) return;
                    using var stream = await AssetStream(asset.Bytes); var bitmap = new BitmapImage(); await bitmap.SetSourceAsync(stream);
                    if (visual.Disposed || version != generation) return;
                    var image = new Image { Source = bitmap, Stretch = Stretch.Uniform, MaxHeight = 480 }; AutomationProperties.SetName(image, alt);
                    var open = new Button { Content = image, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch, Padding = new(0) };
                    AutomationProperties.SetName(open, "全尺寸查看：" + alt);
                    open.Click += async (_, _) =>
                    {
                        if (visual.Disposed || viewer is not null) return;
                        var full = new Image { Source = bitmap, Stretch = Stretch.None }; AutomationProperties.SetName(full, alt);
                        // Ctrl+wheel and pinch zoom, as the stock ScrollViewer supports, so the full picture can be
                        // inspected without leaving the card.
                        var scroller = new ScrollViewer { Content = full, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Enabled, ZoomMode = ZoomMode.Enabled, MinZoomFactor = .5f, MaxZoomFactor = 4f, MaxHeight = 720 };
                        viewer = ThemeResources.CreateDialog(panel.XamlRoot, panel);
                        viewer.Title = alt;
                        viewer.CloseButtonText = "关闭";
                        viewer.FullSizeDesired = true;
                        viewer.Content = scroller;
                        NativeUiAirspace? airspace = null;
                        try
                        {
                            airspace = NativeUiAirspace.Begin(panel.XamlRoot?.Content, snapshot: true);
                            await viewer.ShowAsync();
                        }
                        finally { airspace?.Dispose(); viewer = null; }
                    };
                    flip.Items.Add(new StackPanel { Spacing = 4, Children = { open, NativeUiComponentTheme.Text(alt, true) } });
                }
                // The stock pager follows the realized set: its page count is the number of slides, and it only adds
                // information (and only takes a row) when there is more than one picture.
                flip.Visibility = Visibility.Visible;
                pager.NumberOfPages = flip.Items.Count;
                pager.SelectedPageIndex = Math.Max(0, flip.SelectedIndex);
                pager.Visibility = flip.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
                status.Text = images.Length + " 张图片 · 使用左右箭头或页码切换，点击大图全尺寸查看（可缩放）。"; load.Content = "重新加载图片集";
            }
            // Reset() moves the generation on, so a cancellation that still belongs to this load is the time limit.
            catch (OperationCanceledException) { if (!visual.Disposed && version == generation) Failed("下载超时，请检查网络后重试。"); }
            catch (Exception) { if (!visual.Disposed && version == generation) Failed("图片加载失败；请检查 HTTPS 地址和图片大小。"); }
            finally { if (!visual.Disposed && version == generation) load.IsEnabled = true; }
        }
        load.Click += async (_, _) => await Load(false);
        visual.Apply = node =>
        {
            images = (P(node, "images") as IReadOnlyList<object?> ?? []).OfType<IReadOnlyDictionary<string, object?>>().Take(12).ToArray();
            var source = string.Join("\n", images.Select(item => NativeUiValues.Text(item.GetValueOrDefault("src"))));
            automatic = LoadDecision("ImageGallery", source) == NativeUiAutoLoadDecision.Automatic; var changed = source != gate.Source;
            if (changed) { Reset(); gate.Bind(source); load.Content = "加载图片集"; }
            else if (shown != automatic && !gate.Requested) Reset();
            if (shown != automatic || (automatic && changed)) { shown = automatic; if (!gate.Requested) status.Text = automatic ? "即将自动加载图片。" : "点击后加载图片；选择大图可全尺寸查看。"; }
            urls.Text = source; title.Text = S(node, "title"); flip.Height = Math.Clamp(N(node, "height", 320), 180, 480);
            load.IsEnabled = images.Length > 0 && images.All(item => NativeUiMediaPolicy.Https(NativeUiValues.Text(item.GetValueOrDefault("src"))));
            AutomationProperties.SetAutomationId(flip, "NativeUiGallery");
            // A set that failed is not tried again by itself: the button retries.
            auto.Want(automatic && !gate.Requested, () => _ = Load(true));
        };
        visual.Cleanup = () => { auto.Detach(); Reset(); }; return visual;
    }
    private Visual CreateYouTube()
    {
        var title = NativeUiComponentTheme.Text(""); var url = NativeUiComponentTheme.Text("", true); var load = new Button { Content = "加载 YouTube 缩略图" }; var open = new Button { Content = "在应用内浏览器观看" };
        var thumbnail = new Image { Height = 260, Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed }; var status = NativeUiComponentTheme.Text("点击才会请求缩略图；视频在应用内浏览器标签页播放，不嵌入卡片。", true);
        var panel = new StackPanel { Spacing = 8, Children = { title, url, thumbnail, load, open, status } }; var visual = new Visual(panel);
        var gate = new NativeUiLoadGate(); CancellationTokenSource? pending = null; var version = 0; string? id = null;
        var auto = new AutoStart(panel); var automatic = false; var failed = false; bool? shown = null;
        // Waiting for a click: the preview appears when it has arrived and its button stays. Loading by itself:
        // the preview keeps its place from the start and the button only appears to retry a failed load.
        void Box()
        {
            thumbnail.Visibility = thumbnail.Source is not null || (automatic && !failed) ? Visibility.Visible : Visibility.Collapsed;
            load.Visibility = automatic && !failed ? Visibility.Collapsed : Visibility.Visible;
        }
        void Fail() { failed = true; Box(); status.Text = "缩略图加载失败；仍可在应用内浏览器观看。"; }
        async Task Open() { if (visual.Disposed || id is null) return; var result = OpenBrowser is { } browser ? await browser("https://www.youtube.com/watch?v=" + id) : new NativeUiHostResult(false, "当前会话浏览器不可用"); status.Text = result.Message; }
        open.Click += async (_, _) => await Open(); thumbnail.Tapped += async (_, _) => await Open();
        // One routine for both ways in. Only the preview picture is fetched; the video itself opens in the in-app
        // browser, and only on a click.
        async Task Load(bool byItself)
        {
            if (visual.Disposed || id is null || !gate.Request()) return;
            pending?.Cancel(); pending?.Dispose(); pending = new(); var token = pending.Token; var generation = ++version; NativeUiFocus.Release(load); load.IsEnabled = false; failed = false; Box();
            try
            {
                NativeUiMediaAsset asset;
                using (byItself ? await NativeUiAutoLoad.Downloads.EnterAsync(token) : null) asset = await Asset("https://i.ytimg.com/vi/" + id + "/hqdefault.jpg", "image", token);
                if (visual.Disposed || generation != version) return;
                using var stream = await AssetStream(asset.Bytes); var bitmap = new BitmapImage(); await bitmap.SetSourceAsync(stream);
                if (visual.Disposed || generation != version) return; thumbnail.Source = bitmap; Box();
                status.Text = "缩略图已加载；点击缩略图或按钮在应用内浏览器观看。";
            }
            // A new address moves the version on, so a cancellation that still belongs to this load is the time limit.
            catch (OperationCanceledException) { if (!visual.Disposed && generation == version) Fail(); }
            catch (Exception) { if (!visual.Disposed && generation == version) Fail(); }
            finally { if (!visual.Disposed && generation == version) load.IsEnabled = true; }
        }
        load.Click += async (_, _) => await Load(false);
        visual.Apply = node =>
        {
            id = NativeUiMediaPolicy.YouTubeId(S(node, "video")); var source = id is null ? "" : "https://www.youtube.com/watch?v=" + id;
            automatic = LoadDecision("YouTube", S(node, "video")) == NativeUiAutoLoadDecision.Automatic; var changed = gate.Source != source;
            if (changed) { version++; pending?.Cancel(); gate.Bind(source); thumbnail.Source = null; failed = false; }
            Box();
            if (shown != automatic || (automatic && changed)) { shown = automatic; if (!gate.Requested) status.Text = automatic ? "视频在应用内浏览器标签页播放，不嵌入卡片。" : "点击才会请求缩略图；视频在应用内浏览器标签页播放，不嵌入卡片。"; }
            title.Text = S(node, "title") is { Length: > 0 } label ? label : "YouTube 视频"; url.Text = source; load.IsEnabled = open.IsEnabled = id is not null; AutomationProperties.SetName(thumbnail, title.Text);
            auto.Want(automatic && id is not null && !gate.Requested, () => _ = Load(true));
        };
        visual.Cleanup = () => { auto.Detach(); version++; pending?.Cancel(); pending?.Dispose(); thumbnail.Source = null; }; return visual;
    }
}
