using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace FluentCode.Pages.OpenCode;

/// <summary>
/// Chips drawn live over their pictures. A picture in a WinUI RichEditBox is one pixel per DIP, magnified by the display
/// scale, so it is soft above 100% (OpenCodeComposerNativeGeometry.ChipRaster). The document therefore keeps a transparent
/// picture with the chip's box, ascent and alternate text, and the chip itself is the XAML the picture used to be rendered
/// from (OpenCodeComposerBitmapCache.BuildAsync), shown in a layer above the text.
/// The layer only paints. It never writes the document, the selection or the focus, takes no input, is not a tab stop and
/// has nothing for assistive technology: the picture keeps the alternate text.
/// If the layer cannot be trusted, this editor goes back to opaque pictures and stays there (FailChipLayer).
/// </summary>
public sealed partial class OpenCodeComposerEditor
{
    /// <summary>One chip of the layer: the visual, the box of its picture, and the block that repaints a selected picture.</summary>
    private sealed class LiveChip
    {
        internal required Guid Id { get; init; }
        internal required OpenCodeComposerBitmapCache.ChipVisual Visual { get; init; }
        internal required OpenCodeComposerNativeGeometry.ChipRasterPlan Plan { get; init; }
        internal required Border Cover { get; init; }
        internal required OpenCodeComposerBitmapCache.Bitmap Placeholder { get; init; }
        internal byte[]? Thumbnail { get; init; }
        internal Brush? LabelBrush { get; init; }
        internal Brush? Fill { get; init; }
        internal Brush? Outline { get; init; }
        internal object? IconBrush { get; init; }
        internal int Position { get; set; } = -1;
        internal Rect Box { get; set; }
        internal bool Shown { get; set; }
        internal (Color Highlight, Color Ink, bool HighContrast)? SelectionPaint { get; set; }
    }

    /// <summary>The layer's panel: its content does not exist for UI Automation.</summary>
    private sealed partial class ChipLayerPanel : Canvas
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new ChipLayerPeer(this);
    }

    private sealed partial class ChipLayerPeer : FrameworkElementAutomationPeer
    {
        internal ChipLayerPeer(ChipLayerPanel owner) : base(owner) { }
        protected override IList<AutomationPeer> GetChildrenCore() => new List<AutomationPeer>();
        protected override bool IsControlElementCore() => false;
        protected override bool IsContentElementCore() => false;
    }

    private readonly Dictionary<Guid, LiveChip> _liveChips = new();
    private readonly TranslateTransform _chipShift = new();
    private ChipLayerPanel? _chipLayer;
    private Canvas? _chipSurface;
    private ScrollViewer? _chipScroller;
    private ScrollContentPresenter? _chipPresenter;
    // The last native story whose pictures were known, and which chip each of them is.
    private string _chipStory = "";
    private IReadOnlyList<(int Position, Guid Id)> _chipMap = Array.Empty<(int, Guid)>();
    private Rect _chipClip;
    private bool _chipRefreshing;
    private bool _chipRefreshQueued;
    private bool _chipRechecked;
    private bool _chipPatching;

    /// <summary>Chips are drawn live. False from the first failure on, for the life of this editor.</summary>
    internal bool LiveChips => _chipLayer is not null && ChipLayerFailure is null;
    /// <summary>Why this editor went back to opaque pictures, or null.</summary>
    internal string? ChipLayerFailure { get; private set; }
    /// <summary>What the layer shows, for measurements: each chip's box in DIPs of the text viewport.</summary>
    internal IReadOnlyList<(Guid Id, int Position, Rect Box, bool Shown, bool Selected)> LiveChipBoxes
        => _chipMap.Where(x => _liveChips.ContainsKey(x.Id)).Select(x => _liveChips[x.Id])
            .Select(x =>
            {
                var box = LiveChipViewportBox(x);
                return (x.Id, x.Position, new Rect(box.X, box.Y, box.Width, box.Height), x.Shown, x.SelectionPaint is not null);
            }).ToArray();

    private OpenCodeComposerNativeGeometry.ViewportBox LiveChipViewportBox(LiveChip chip)
        => OpenCodeComposerNativeGeometry.DisplayedBox(new(chip.Box.X, chip.Box.Y, chip.Box.Width, chip.Box.Height),
            _chipShift.X - _chipClip.X, _chipShift.Y - _chipClip.Y);

    // Busy states are not failures: a composition, a guarded write, a render in flight, the native text ahead of the model.
    // An editor that has no size yet (not arranged, or inside a collapsed panel) shows nothing and is not at rest either.
    // Nor is one whose look has changed since the document was written (the window moved to a monitor with another scale,
    // a new theme or font): the chips are those of the old look until the render that the change queued has written.
    private bool ChipLayerBusy => !CanReparent || ActualWidth <= 0 || ActualHeight <= 0 || _nativeStyle != StyleKey;

    /// <summary>How often the layer has read the document, for measurements: it must not while it holds no chip.</summary>
    internal int ChipLayerReads { get; private set; }

    private void InitializeChipLayer()
    {
        // The editor's own events only. They run after the adapter's handlers above, which bring the model up to date.
        TextChanging += OnChipLayerTextChanging;
        TextChanged += OnChipLayerEvent;
        SelectionChanged += OnChipLayerEvent;
        TextCompositionStarted += OnChipLayerComposition;
        TextCompositionChanged += OnChipLayerComposition;
        TextCompositionEnded += OnChipLayerComposition;
        GotFocus += OnChipLayerFocus;
        LostFocus += OnChipLayerFocus;
        SizeChanged += OnChipLayerSize;
        Loaded += OnChipLayerEvent;
        RegisterPropertyChangedCallback(SelectionHighlightColorProperty, OnChipLayerProperty);
        RegisterPropertyChangedCallback(SelectionHighlightColorWhenNotFocusedProperty, OnChipLayerProperty);
    }

    private void OnChipLayerProperty(DependencyObject sender, DependencyProperty property) => QueueChipLayerRefresh();

    private void OnChipLayerTextChanging(RichEditBox sender, RichEditBoxTextChangingEventArgs args) => QueueChipLayerRefresh();
    private void OnChipLayerEvent(object sender, RoutedEventArgs args) => QueueChipLayerRefresh();
    private void OnChipLayerComposition(RichEditBox sender, object args) => QueueChipLayerRefresh();
    private void OnChipLayerSize(object sender, SizeChangedEventArgs args) => QueueChipLayerRefresh();
    internal event Action? ChipViewportChanged;

    private void OnChipLayerView(object? sender, ScrollViewerViewChangedEventArgs args)
    {
        QueueChipLayerRefresh();
        ChipViewportChanged?.Invoke();
    }
    // RichEdit learns of the focus change after this event: read the selection's state again after this turn.
    private void OnChipLayerFocus(object sender, RoutedEventArgs args) => QueueChipLayerRefresh();

    /// <summary>Puts the layer into the editor's own template, above the text, so that it travels with the editor.</summary>
    private void AttachChipLayer()
    {
        DetachChipLayer();
        if (ChipLayerFailure is not null) return;
        try
        {
            if (_contentScroller is not { } scroller || VisualTreeHelper.GetParent(scroller) is not Grid root)
            {
                FailChipLayer("the editor's template has no ContentElement inside a Grid");
                return;
            }
            var surface = new Canvas { RenderTransform = _chipShift, IsHitTestVisible = false };
            var layer = new ChipLayerPanel { IsHitTestVisible = false };
            AutomationProperties.SetAccessibilityView(layer, AccessibilityView.Raw);
            Grid.SetRow(layer, Grid.GetRow(scroller));
            Grid.SetColumn(layer, Grid.GetColumn(scroller));
            Grid.SetRowSpan(layer, Grid.GetRowSpan(scroller));
            Grid.SetColumnSpan(layer, Grid.GetColumnSpan(scroller));
            layer.Children.Add(surface);
            root.Children.Insert(root.Children.IndexOf(scroller) + 1, layer);
            scroller.SizeChanged += OnChipLayerSize;
            _chipScroller = scroller;
            _chipSurface = surface;
            _chipLayer = layer;
            if (IsLoaded) QueueNativeRender();
        }
        catch (Exception error) when (OpenCodeComposerNativeGeometry.IsRecoverable(error))
        {
            FailChipLayer("the layer could not be added to the template: " + error.GetType().Name);
        }
    }

    private void DetachChipLayer()
    {
        if (_chipScroller is { } scroller) scroller.SizeChanged -= OnChipLayerSize;
        if (_chipPresenter is { } presenter) presenter.SizeChanged -= OnChipLayerSize;
        if (_chipLayer is { } layer && VisualTreeHelper.GetParent(layer) is Panel parent) parent.Children.Remove(layer);
        if (_chipLayer is null) return;
        // A new template: the chips of the old one are gone, so the document is written again.
        _chipSurface?.Children.Clear();
        _liveChips.Clear();
        _chipMap = Array.Empty<(int, Guid)>();
        _chipStory = "";
        _chipScroller = null;
        _chipPresenter = null;
        _chipSurface = null;
        _chipLayer = null;
        _nativeStyle = string.Empty;
    }

    /// <summary>
    /// Ends the live layer for this editor: one diagnostic line, then the document is written again with opaque pictures.
    /// The chips stay as they are until that write has happened, so nothing is missing in between. There is no way back.
    /// </summary>
    internal void FailChipLayer(string reason)
    {
        if (ChipLayerFailure is not null) return;
        ChipLayerFailure = reason;
        System.Diagnostics.Debug.WriteLine("Composer live chips: off for this editor, opaque pictures from now on: " + reason);
        try { QueueNativeRender(); } // The style key names the mode, so this renders again.
        catch (Exception error) when (OpenCodeComposerNativeGeometry.IsRecoverable(error)) { ReportNativeBoundary("picture fallback", error); }
    }

    /// <summary>
    /// The chip for a token, built for the editor's current look and measured, or null when chips are pictures. A chip
    /// whose look has not changed is used again. Building never touches the document.
    /// </summary>
    private async Task<LiveChip?> PrepareLiveChipAsync(OpenCodeComposerInlineToken token, byte[]? thumbnail)
    {
        if (!LiveChips) return null;
        var key = OpenCodeComposerBitmapCache.KeyFor(this, token);
        if (_liveChips.TryGetValue(token.Id, out var current) && current.Visual.Key == key && ReferenceEquals(current.Thumbnail, thumbnail))
            return current;
        var visual = await OpenCodeComposerBitmapCache.BuildAsync(this, token, thumbnail);
        if (!LiveChips || _chipSurface is not { } surface) return null;
        var cover = new Border { Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        visual.Root.Opacity = 0;
        visual.Root.IsHitTestVisible = false;
        // High contrast gives the chip an opaque fill. One DIP on either side stays free for the caret, which the text
        // layer draws underneath.
        if (visual.Key.HighContrast) visual.Border.Margin = new Thickness(1, 0, 1, 0);
        surface.Children.Insert(0, cover);
        surface.Children.Add(visual.Root);
        try
        {
            var plan = visual.Size();
            return new LiveChip
            {
                Id = token.Id, Visual = visual, Plan = plan, Cover = cover, Thumbnail = thumbnail,
                Placeholder = new(OpenCodeComposerNativeGeometry.TransparentPicture, plan.Width, plan.Height, plan.Ascent, visual.Alt),
                LabelBrush = visual.Label.Foreground, Fill = visual.Border.Background, Outline = visual.Border.BorderBrush,
                IconBrush = visual.Icon switch
                {
                    IconElement icon => icon.ReadLocalValue(IconElement.ForegroundProperty),
                    Shape shape => shape.Fill,
                    _ => null,
                },
            };
        }
        catch
        {
            surface.Children.Remove(cover);
            surface.Children.Remove(visual.Root);
            throw;
        }
    }

    /// <summary>After the guarded write: these are the chips of the document now. Every other chip leaves the layer.</summary>
    private void CommitLiveChips(OpenCodeComposerDocument document, IReadOnlyList<LiveChip> chips)
    {
        if (_chipSurface is not { } surface) return;
        var kept = new HashSet<LiveChip>(chips);
        foreach (var old in _liveChips.Values.Where(x => !kept.Contains(x)).ToArray()) RemoveLiveChip(surface, old);
        _liveChips.Clear();
        foreach (var chip in chips) _liveChips[chip.Id] = chip;
        _chipStory = document.Story;
        _chipMap = chips.Count == 0 ? Array.Empty<(int, Guid)>() : ObjectMap;
        // Pictures are opaque again: the layer has nothing left to show.
        if (!LiveChips && _chipLayer is { } layer) layer.Visibility = Visibility.Collapsed;
    }

    /// <summary>A render that did not reach the document takes its new chips back out of the layer.</summary>
    private void DiscardLiveChips(IReadOnlyList<LiveChip> chips)
    {
        if (_chipSurface is not { } surface) return;
        foreach (var chip in chips)
            if (!_liveChips.TryGetValue(chip.Id, out var current) || !ReferenceEquals(current, chip)) RemoveLiveChip(surface, chip);
    }

    private static void RemoveLiveChip(Canvas surface, LiveChip chip)
    {
        surface.Children.Remove(chip.Cover);
        surface.Children.Remove(chip.Visual.Root);
    }

    private void QueueChipLayerRefresh()
    {
        if (_model.Objects.Count == 0 && _liveChips.Count == 0) { _chipRechecked = false; return; }
        if (_chipRefreshQueued || !LiveChips || _liveChips.Count == 0) return;
        _chipRefreshQueued = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _chipRefreshQueued = false;
            RefreshChipLayer();
        });
    }

    /// <summary>
    /// Reads where the pictures are and puts the chips there. It reads only. A reading that fails while the editor is busy
    /// leaves the chips where they are; one that fails at rest is repeated once and then ends the layer
    /// (OpenCodeComposerNativeGeometry.OverlayStep).
    /// </summary>
    private void RefreshChipLayer()
    {
        // During the adapter's own write the story is half written; the write refreshes when it is done.
        if (!LiveChips || _chipRefreshing || _chipPatching) return;
        // No chips: an input box as it was before the layer. No native call, no failure, no second reading. The chips of a
        // first render are in the layer by the time the write's own refresh runs (CommitLiveChips).
        if (!OpenCodeComposerNativeGeometry.OverlayReads(_liveChips.Count))
        {
            _chipRechecked = false;
            return;
        }
        _chipRefreshing = true;
        var trusted = false;
        var reason = "";
        var busy = true;
        try
        {
            ChipLayerReads++;
            trusted = TryPlaceChips(out reason);
            busy = !trusted && ChipLayerBusy; // Asked only when it decides something: it reads the story again.
        }
        catch (Exception error) when (OpenCodeComposerNativeGeometry.IsRecoverable(error))
        {
            reason = "reading the pictures failed: " + error.GetType().Name;
            try { busy = ChipLayerBusy; }
            catch (Exception state) when (OpenCodeComposerNativeGeometry.IsRecoverable(state)) { busy = true; }
        }
        finally { _chipRefreshing = false; }
        switch (OpenCodeComposerNativeGeometry.OverlayStep(_liveChips.Count, trusted, busy, _chipRechecked))
        {
            case OpenCodeComposerNativeGeometry.ChipOverlayStep.Place: _chipRechecked = false; break;
            case OpenCodeComposerNativeGeometry.ChipOverlayStep.Wait: break;
            case OpenCodeComposerNativeGeometry.ChipOverlayStep.Recheck: _chipRechecked = true; QueueChipLayerRefresh(); break;
            case OpenCodeComposerNativeGeometry.ChipOverlayStep.Idle: _chipRechecked = false; break;
            default: FailChipLayer(reason); break;
        }
    }

    private bool TryPlaceChips(out string reason)
    {
        reason = "";
        if (_chipLayer is not { } layer || _chipSurface is null || _chipScroller is not { } scroller) { reason = "the layer is not in the template"; return false; }
        if (_chipPresenter is null)
        {
            if (Descendant<ScrollContentPresenter>(scroller) is not { } found) { reason = "the text viewport was not found"; return false; }
            found.SizeChanged += OnChipLayerSize;
            _chipPresenter = found;
        }
        var presenter = _chipPresenter;
        var scale = XamlRoot?.RasterizationScale ?? 0;
        if (!double.IsFinite(scale) || scale <= 0) { reason = "the display scale is unknown"; return false; }

        // Which picture is which chip. The pictures are found in the native story itself, so this holds while the model
        // and the native story differ.
        var story = ReadStory();
        int[] positions;
        if (story == _native.Story && ObjectMap.Count == OpenCodeComposerNativeGeometry.PicturePositions(story).Length)
        {
            _chipStory = story;
            _chipMap = ObjectMap;
            positions = ObjectMap.Select(x => x.Position).ToArray();
            if (positions.Length == 0)
            {
                // The accepted document has no picture left (the user deleted the last chip and the edit was accepted):
                // the chips that were hidden when it went leave the layer, which is idle from here on.
                foreach (var gone in _liveChips.Values) RemoveLiveChip(_chipSurface, gone);
                _liveChips.Clear();
                return true;
            }
        }
        else if (!OpenCodeComposerNativeGeometry.TryMatchPictures(_chipStory, _chipMap.Select(x => x.Position).ToArray(), story,
            _composing ? (_imeSelection.Start, _imeSelection.End) : null, out positions))
        {
            reason = "the pictures of the document are not the chips of the layer";
            return false;
        }

        // Where they are. Nothing is moved until every picture has been read.
        var origin = presenter.TransformToVisual(layer).TransformPoint(new Point(0, 0));
        var clip = new Rect(origin.X, origin.Y, presenter.ActualWidth, presenter.ActualHeight);
        if (!OpenCodeComposerNativeGeometry.IsTrustedPoint(clip.X, clip.Y) || !OpenCodeComposerNativeGeometry.IsTrustedPoint(clip.Width, clip.Height)
            || clip.Width <= 0 || clip.Height <= 0) { reason = "the text viewport is empty"; return false; }
        var viewport = ReadTextViewport(scroller.VerticalOffset);
        var placed = new List<(LiveChip Chip, int Position, OpenCodeComposerNativeGeometry.PixelBox Box, OpenCodeComposerNativeGeometry.PixelBox Cover)>();
        for (var index = 0; index < _chipMap.Count; index++)
        {
            if (!_liveChips.TryGetValue(_chipMap[index].Id, out var chip)) { reason = "a picture has no chip"; return false; }
            // A chip built for another display scale is not placed with this one; the render the change queued replaces it.
            if (chip.Visual.Key.RasterScale != scale) { reason = "a chip was built for another display scale"; return false; }
            var position = positions[index];
            if (position < 0) { placed.Add((chip, -1, default, default)); continue; }
            var range = Document.GetRange(position, position + 1);
            range.GetRect(PointOptions.ClientCoordinates | PointOptions.AllowOffClient, out var rect, out _);
            range.GetPoint(HorizontalCharacterAlignment.Left, VerticalCharacterAlignment.Baseline, TextClientOptions, out var baseline);
            if (!OpenCodeComposerNativeGeometry.IsTrustedPoint(rect.X, rect.Y) || !OpenCodeComposerNativeGeometry.IsTrustedPoint(rect.Width, rect.Height)
                || rect.Width <= 0 || rect.Height <= 0 || !OpenCodeComposerNativeGeometry.IsTrustedPoint(baseline.X, baseline.Y))
            {
                reason = "a picture has no rectangle";
                return false;
            }
            if (Math.Abs(rect.Width - chip.Plan.Width) > 0.75 || Math.Abs(rect.Height - chip.Plan.Height) > 0.75)
            {
                // The existing check writes the canonical pictures again; until then the chip does not fit its picture.
                QueueChipGeometryCheck();
                reason = FormattableString.Invariant($"a picture is {rect.Width}x{rect.Height} DIP and its chip {chip.Plan.Width}x{chip.Plan.Height}");
                return false;
            }
            // A selected picture is repainted over its own box, which hangs from the baseline, and over the line's box that
            // TOM reports: the two differ when the label's ascent is not the line's.
            var own = OpenCodeComposerNativeGeometry.SelectionCover(rect.X, viewport.ToContent(baseline.Y) - chip.Plan.Ascent, chip.Plan, scale, 0);
            var line = OpenCodeComposerNativeGeometry.SelectionCover(rect.X, viewport.ToContent(rect.Y), chip.Plan, scale, 0);
            var top = Math.Min(own.Top, line.Top);
            placed.Add((chip, position, OpenCodeComposerNativeGeometry.PlaceChip(rect.X, viewport.ToContent(baseline.Y), chip.Plan, scale),
                new(own.Left, top, own.Width, Math.Max(own.Bottom, line.Bottom) - top)));
        }

        // RichEdit shows a selection while it has the focus, or always when a colour for the unfocused state is set.
        var selection = Document.Selection;
        int start = selection.StartPosition, end = selection.EndPosition;
        var active = (selection.Options & SelectionOptions.Active) != 0;
        var selectionBrush = active ? SelectionHighlightColor : SelectionHighlightColorWhenNotFocused;
        var shown = start != end && (active || selectionBrush is { Color.A: not 0 });
        var highContrast = _accessibility.HighContrast;
        var highlight = highContrast ? _settings.UIElementColor(UIElementType.Highlight) : selectionBrush?.Color ?? default;
        highlight.A = 255;
        var ink = OpenCodeComposerNativeGeometry.SelectionInk(highlight.R, highlight.G, highlight.B);
        var highlightText = highContrast ? _settings.UIElementColor(UIElementType.HighlightText) : Color.FromArgb(255, ink, ink, ink);

        if (clip != _chipClip)
        {
            layer.Clip = new RectangleGeometry { Rect = clip };
            _chipClip = clip;
        }
        _chipShift.X = clip.X;
        _chipShift.Y = clip.Y + viewport.ScrollPixels(scale) / scale;
        var live = new HashSet<LiveChip>();
        foreach (var (chip, position, box, cover) in placed)
        {
            live.Add(chip);
            chip.Position = position;
            chip.Shown = position >= 0;
            if (position < 0) { Hide(chip); continue; }
            chip.Box = new(box.Left / scale, box.Top / scale, box.Width / scale, box.Height / scale);
            Canvas.SetLeft(chip.Visual.Root, chip.Box.X);
            Canvas.SetTop(chip.Visual.Root, chip.Box.Y);
            chip.Visual.Root.Opacity = 1;
            Canvas.SetLeft(chip.Cover, cover.Left / scale);
            Canvas.SetTop(chip.Cover, cover.Top / scale);
            chip.Cover.Width = cover.Width / scale;
            chip.Cover.Height = cover.Height / scale;
            Paint(chip, shown && OpenCodeComposerNativeGeometry.SelectionCovers(start, end, position)
                ? (highlight, highlightText, highContrast) : null);
        }
        foreach (var chip in _liveChips.Values)
            if (!live.Contains(chip)) { chip.Position = -1; chip.Shown = false; Hide(chip); }
        return true;
    }

    private static void Hide(LiveChip chip)
    {
        chip.Visual.Root.Opacity = 0;
        Paint(chip, null);
    }

    /// <summary>
    /// A selected chip. RichEdit draws a selected picture with inverted colours, which turns the transparent picture into
    /// a light block; the cover repaints the whole box in the selection colour. Ink must contrast with that actual fill
    /// (or follow the system's paired highlight text colour in high contrast).
    /// </summary>
    private static void Paint(LiveChip chip, (Color Highlight, Color Ink, bool HighContrast)? selection)
    {
        if (chip.SelectionPaint == selection) return;
        chip.SelectionPaint = selection;
        var visual = chip.Visual;
        chip.Cover.Visibility = selection is null ? Visibility.Collapsed : Visibility.Visible;
        if (selection is { } colors)
        {
            var fill = new SolidColorBrush(colors.Highlight);
            var ink = new SolidColorBrush(colors.Ink);
            chip.Cover.Background = fill;
            visual.Label.Foreground = ink;
            // An extra ink-colored tint under the label would reduce the contrast.
            visual.Border.Background = fill;
            visual.Border.BorderBrush = colors.HighContrast ? ink
                : new SolidColorBrush(Color.FromArgb(0x66, colors.Ink.R, colors.Ink.G, colors.Ink.B));
            if (visual.Icon is IconElement icon) icon.Foreground = ink;
            else if (visual.Icon is Shape shape) shape.Fill = ink;
            return;
        }
        visual.Label.Foreground = chip.LabelBrush;
        visual.Border.Background = chip.Fill;
        visual.Border.BorderBrush = chip.Outline;
        if (visual.Icon is IconElement glyph)
        {
            if (chip.IconBrush is Brush brush) glyph.Foreground = brush;
            else glyph.ClearValue(IconElement.ForegroundProperty);
        }
        else if (visual.Icon is Shape mark) mark.Fill = chip.IconBrush as Brush;
    }

    private static T? Descendant<T>(DependencyObject parent) where T : class
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T found) return found;
            if (Descendant<T>(child) is { } deeper) return deeper;
        }
        return null;
    }
}
