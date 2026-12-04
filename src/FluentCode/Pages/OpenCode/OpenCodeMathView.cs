using System;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.Appearance;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace FluentCode.Pages.OpenCode;

internal sealed class OpenCodeMathInlineView(OpenCodeMathFormula formula, RichTextBlock? typography)
    : OpenCodeMathView(formula, typography, OpenCodeRichTextStyle.Body, inline: true);

internal sealed class OpenCodeMathBlockView : Grid
{
    internal OpenCodeMathBlockView(OpenCodeMathFormula formula, OpenCodeRichTextStyle style)
    {
        var math = new OpenCodeMathView(formula, null, style, inline: false)
        {
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var viewport = new Grid();
        viewport.Children.Add(math);
        var scroll = new ScrollViewer
        {
            Content = viewport,
            HorizontalScrollMode = ScrollMode.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            ZoomMode = ZoomMode.Disabled,
            Padding = new Thickness(0, 4, 0, 4),
        };
        scroll.SizeChanged += (_, _) =>
        {
            if (scroll.ViewportWidth >= 0 && double.IsFinite(scroll.ViewportWidth))
                viewport.MinWidth = scroll.ViewportWidth;
        };
        Children.Add(scroll);
    }
}

/// <summary>The transcript retains native text and a bitmap only; the browser belongs to the XAML root.</summary>
internal class OpenCodeMathView : Grid
{
    private readonly OpenCodeMathFormula _formula;
    private readonly RichTextBlock? _typography;
    private readonly bool _inline;
    private readonly TextBlock _fallback;
    private readonly Image _image = new() { Stretch = Stretch.Fill, Visibility = Visibility.Collapsed };
    private XamlRoot? _root;
    private CancellationTokenSource? _pending;
    private (uint Argb, double Size, double Scale)? _visual;
    private long _sizeListener, _foregroundListener;

    internal OpenCodeMathView(OpenCodeMathFormula formula, RichTextBlock? typography, OpenCodeRichTextStyle style, bool inline)
    {
        _formula = formula;
        _typography = typography;
        _inline = inline;
        _fallback = new TextBlock
        {
            Text = formula.Source,
            TextWrapping = inline ? TextWrapping.NoWrap : TextWrapping.Wrap,
            Opacity = 0.75,
        };
        if (style == OpenCodeRichTextStyle.Reasoning) _fallback.FontSize = 12;
        Children.Add(_fallback);
        Children.Add(_image);

        AutomationProperties.SetName(this, formula.Tex);
        ToolTipService.SetToolTip(this, formula.Tex);
        ContextFlyout = OpenCodeContextMenu.Create(new OpenCodeContextCommand?[]
        {
            new("复制 LaTeX 源码", "\uE8C8", () => OpenCodeMessageContextMenu.Copy(formula.Tex, this)),
        });
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ThemeResources.Observe(this, Refresh);
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (_root is not null || (XamlRoot ?? _typography?.XamlRoot) is not { } root) return;
        _root = root;
        root.Changed += OnRootChanged;
        if (_typography is not null)
        {
            _sizeListener = _typography.RegisterPropertyChangedCallback(RichTextBlock.FontSizeProperty, OnTypographyChanged);
            _foregroundListener = _typography.RegisterPropertyChangedCallback(RichTextBlock.ForegroundProperty, OnTypographyChanged);
            _typography.Loaded += OnTypographyLoaded;
        }
        else
        {
            _sizeListener = _fallback.RegisterPropertyChangedCallback(TextBlock.FontSizeProperty, OnTypographyChanged);
            _foregroundListener = _fallback.RegisterPropertyChangedCallback(TextBlock.ForegroundProperty, OnTypographyChanged);
        }
        Refresh(fromLoaded: true);
        // Inside RichTextBlock's InlineUIContainer, WinUI 3 can deliver Child.Loaded before IsLoaded flips true
        // or before inherited Foreground resolves; retry once on the next UI turn if still unrendered.
        if (_visual is null)
            DispatcherQueue.TryEnqueue(() => Refresh());
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (IsLoaded || _root is null) return;
        _root.Changed -= OnRootChanged;
        _root = null;
        if (_typography is not null)
        {
            _typography.Loaded -= OnTypographyLoaded;
            _typography.UnregisterPropertyChangedCallback(RichTextBlock.FontSizeProperty, _sizeListener);
            _typography.UnregisterPropertyChangedCallback(RichTextBlock.ForegroundProperty, _foregroundListener);
        }
        else
        {
            _fallback.UnregisterPropertyChangedCallback(TextBlock.FontSizeProperty, _sizeListener);
            _fallback.UnregisterPropertyChangedCallback(TextBlock.ForegroundProperty, _foregroundListener);
        }
        _pending?.Cancel();
        _pending?.Dispose();
        _pending = null;
        _visual = null;
    }

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => Refresh();
    private void OnTypographyLoaded(object sender, RoutedEventArgs args) => Refresh();
    private void OnTypographyChanged(DependencyObject sender, DependencyProperty property) => Refresh();

    private void Refresh() => Refresh(fromLoaded: false);

    private void Refresh(bool fromLoaded)
    {
        if (_root is not { } root || (!fromLoaded && !IsLoaded && !(_typography?.IsLoaded ?? false))) return;
        var size = _typography?.FontSize ?? _fallback.FontSize;
        if (_typography is not null) _fallback.FontSize = size;
        var brush = _typography?.Foreground as SolidColorBrush ?? _fallback.Foreground as SolidColorBrush;
        if (brush is null) return;
        var color = brush.Color;
        var argb = ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
        var requested = (argb, size, root.RasterizationScale);
        if (_visual == requested) return;
        _visual = requested;
        _pending?.Cancel();
        _pending?.Dispose();
        _pending = new();
        _ = RenderAsync(root, argb, size, requested.RasterizationScale, _pending.Token);
    }

    private async Task RenderAsync(XamlRoot root, uint argb, double size, double scale, CancellationToken ct)
    {
        try
        {
            if (OpenCodeMathRenderer.Find(root) is not { } renderer) { Fallback(); return; }
            var raster = await renderer.RenderAsync(_formula, argb, size, scale).WaitAsync(ct);
            if (ct.IsCancellationRequested) return;
            if (raster is null) { Fallback(); return; }
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(raster.Png);
                await writer.StoreAsync();
            }
            if (ct.IsCancellationRequested) return;
            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            if (ct.IsCancellationRequested) return;
            _image.Width = raster.WidthDip;
            _image.Height = raster.HeightDip;
            _image.Source = bitmap;
            _image.Visibility = Visibility.Visible;
            _fallback.Visibility = Visibility.Collapsed;
            if (_inline) Margin = new Thickness(0, 0, 0, -raster.DescentDip);
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (!ct.IsCancellationRequested) Fallback(); }
    }

    private void Fallback()
    {
        _image.Source = null;
        _image.Visibility = Visibility.Collapsed;
        _fallback.Visibility = Visibility.Visible;
        if (_inline) Margin = new Thickness(0);
    }
}
