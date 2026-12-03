using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace FluentCode.Pages.OpenCode;

public sealed partial class OpenCodeComposerEditor
{
    private readonly Dictionary<Guid, (int Width, int Height, int Ascent)> _canonicalChipSizes = new();
    private const PointOptions TextClientOptions = PointOptions.ClientCoordinates | PointOptions.Start | PointOptions.AllowOffClient;
    private uint? _chipPointer;
    private int _chipPointerAnchor;
    private bool _chipGeometryCheckPending;
    private Point? _chipContextPoint;

    private void InitializeChipPointerInput()
    {
        // WinUI's public RichEditTextDocument has no object-resize/edit-style switch. Consume
        // object gestures even if the native text surface handled them; never normalise keyboard selections.
        AddHandler(PointerPressedEvent, new PointerEventHandler(OnChipPointerPressed), true);
        AddHandler(PointerMovedEvent, new PointerEventHandler(OnChipPointerDragged), true);
        AddHandler(PointerReleasedEvent, new PointerEventHandler(OnChipPointerReleased), true);
        AddHandler(DoubleTappedEvent, new DoubleTappedEventHandler(OnChipDoubleTapped), true);
        PointerCaptureLost += (_, args) => { if (_chipPointer == args.Pointer.PointerId) _chipPointer = null; };
    }

    private void OnChipContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (ContextFlyout is null || !args.TryGetPosition(this, out var point)) return;
        // ContentElement sees the routed request before RichEditBox opens its ContextFlyout.
        // Only the synchronous Opening consumes it; keyboard requests use the caret.
        _chipContextPoint = point;
        DispatcherQueue.TryEnqueue(() => _chipContextPoint = null);
    }

    internal Point? TakeChipContextPoint()
    {
        var point = _chipContextPoint;
        _chipContextPoint = null;
        return point;
    }

    private bool TryTextViewportPoint(Point point, out Point local, bool clamp = false)
    {
        local = default;
        if ((_chipPresenter ?? (_contentScroller is { } scroller ? Descendant<ScrollContentPresenter>(scroller) : null)) is not { } presenter)
            return false;
        local = TransformToVisual(presenter).TransformPoint(point);
        var width = presenter.ActualWidth;
        var height = presenter.ActualHeight;
        if (!OpenCodeComposerNativeGeometry.IsTrustedPoint(local.X, local.Y)
            || !OpenCodeComposerNativeGeometry.IsTrustedPoint(width, height) || width <= 0 || height <= 0) return false;
        if (clamp)
            local = new(Math.Clamp(local.X, 0, Math.Max(0, width - 1)), Math.Clamp(local.Y, 0, Math.Max(0, height - 1)));
        return new OpenCodeComposerNativeGeometry.ViewportBox(0, 0, width, height).Contains(local.X, local.Y);
    }

    private OpenCodeComposerNativeGeometry.TextViewport ReadTextViewport(double scroll)
    {
        Document.GetRange(0, 0).GetPoint(HorizontalCharacterAlignment.Left, VerticalCharacterAlignment.Top, TextClientOptions, out var first);
        return OpenCodeComposerNativeGeometry.Viewport(first.Y, scroll);
    }

    private bool TryChipRectangle(int position, out Rect rect)
    {
        rect = default;
        if (position < 0 || position >= _native.Length || _composing || _writing != 0 || _renderJobs != 0) return false;
        try
        {
            Document.GetRange(position, position + 1).GetRect(PointOptions.ClientCoordinates | PointOptions.AllowOffClient, out rect, out _);
            return double.IsFinite(rect.X) && double.IsFinite(rect.Y) && double.IsFinite(rect.Width) && double.IsFinite(rect.Height)
                && rect.Width > 0 && rect.Height > 0;
        }
        catch (Exception error) when (OpenCodeComposerNativeGeometry.IsRecoverable(error))
        {
            ReportNativeBoundary("chip rectangle", error);
            return false;
        }
    }

    private bool TryChipViewportBox(int position, Guid id, OpenCodeComposerNativeGeometry.TextViewport viewport,
        double scale, out OpenCodeComposerNativeGeometry.ViewportBox box)
    {
        box = default;
        if (LiveChips)
        {
            if (!_liveChips.TryGetValue(id, out var chip) || !chip.Shown || chip.Position != position) return false;
            box = LiveChipViewportBox(chip);
            return true;
        }
        if (!TryChipRectangle(position, out var rect) || !_canonicalChipSizes.TryGetValue(id, out var size)) return false;
        Document.GetRange(position, position + 1)
            .GetPoint(HorizontalCharacterAlignment.Left, VerticalCharacterAlignment.Baseline, TextClientOptions, out var baseline);
        if (!OpenCodeComposerNativeGeometry.IsTrustedPoint(rect.X, baseline.Y)) return false;
        box = new(OpenCodeComposerNativeGeometry.RoundPixel(rect.X * scale) / scale,
            (OpenCodeComposerNativeGeometry.RoundPixel(viewport.ToContent(baseline.Y) * scale) + viewport.ScrollPixels(scale)) / scale
                - size.Ascent, rect.Width, rect.Height);
        return true;
    }

    private (OpenCodeComposerInlineToken Token, int Edge)? HitChip(Point viewportPoint, bool includeSelectionHandle = false)
    {
        var scale = XamlRoot?.RasterizationScale ?? 1;
        var viewport = default(OpenCodeComposerNativeGeometry.TextViewport);
        int? nativePosition = null;
        if (LiveChips)
        {
            if (!new OpenCodeComposerNativeGeometry.ViewportBox(0, 0, _chipClip.Width, _chipClip.Height)
                .Contains(viewportPoint.X, viewportPoint.Y)) return null;
        }
        else
        {
            viewport = ReadTextViewport(_contentScroller?.VerticalOffset ?? 0);
            nativePosition = Document.GetRangeFromPoint(new Point(viewportPoint.X, viewport.ToNative(viewportPoint.Y, scale)),
                PointOptions.ClientCoordinates).StartPosition;
        }

        foreach (var item in _model.Objects)
        {
            if (nativePosition is int caret && item.Position != caret && item.Position + 1 != caret) continue;
            if (TryChipViewportBox(item.Position, item.Token.Id, viewport, scale, out var box)
                && box.Contains(viewportPoint.X, viewportPoint.Y))
                return (item.Token, Edge(item.Position, box));
        }

        if (!includeSelectionHandle || _selection.End - _selection.Start != 1) return null;
        // Also consume an existing object's exterior handle hit area (e.g. after keyboard range
        // selection). Clicking a handle must behave as a caret gesture, not begin OLE resizing.
        var selected = _model.Objects.FirstOrDefault(x => x.Position == _selection.Start);
        if (selected.Token is null || !TryChipViewportBox(selected.Position, selected.Token.Id, viewport, scale, out var selectedBox)
            || !selectedBox.Inflate(6 / scale).Contains(viewportPoint.X, viewportPoint.Y)) return null;
        return (selected.Token, Edge(selected.Position, selectedBox));

        int Edge(int position, OpenCodeComposerNativeGeometry.ViewportBox box)
            => position + (viewportPoint.X < box.X + box.Width / 2 ? 0 : 1);
    }

    private bool CanHitChips => !_composing && _writing == 0 && _renderJobs == 0 && _model.Objects.Count != 0 && !NativeBehindModel;

    internal OpenCodeComposerInlineToken? HitToken(Point point)
    {
        try
        {
            return CanHitChips && TryTextViewportPoint(point, out var local) ? HitChip(local)?.Token : null;
        }
        catch (Exception error) when (OpenCodeComposerNativeGeometry.IsRecoverable(error))
        {
            ReportNativeBoundary("chip hit test", error);
            return null;
        }
    }

    private void SetPointerSelection(int anchor, int head)
    {
        _selection = new OpenCodeComposerSelection(anchor, head).Clamp(_model.Length);
        _writing++;
        try { SetNativeSelection(); }
        finally { _writing--; }
        _before = _selection;
        _armed = false; // Selection alone is not an edit receipt.
    }

    private void OnChipPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (_composing || _writing != 0) return;
        HandleChipPointer(args, () =>
        {
            var point = args.GetCurrentPoint(this);
            if (!point.Properties.IsLeftButtonPressed || !CanHitChips || !TryTextViewportPoint(point.Position, out var local)
                || HitChip(local, includeSelectionHandle: true) is not { Edge: var edge }) return;
            args.Handled = true;
            var shift = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift) & CoreVirtualKeyStates.Down) != 0;
            _chipPointerAnchor = shift ? _selection.Anchor : edge;
            Focus(FocusState.Pointer);
            SetPointerSelection(_chipPointerAnchor, edge);
            CapturePointer(args.Pointer);
            _chipPointer = args.Pointer.PointerId; // The native child can lose capture synchronously above.
        });
    }

    private void OnChipPointerDragged(object sender, PointerRoutedEventArgs args)
    {
        if (_composing || _writing != 0 || _chipPointer != args.Pointer.PointerId) return;
        HandleChipPointer(args, () =>
        {
            if (_renderJobs != 0 || NativeBehindModel) return;
            var point = args.GetCurrentPoint(this);
            if (!point.Properties.IsLeftButtonPressed) return;
            args.Handled = true;
            if (!TryTextViewportPoint(point.Position, out var local, clamp: true)) return;
            var edge = HitChip(local)?.Edge;
            var head = edge ?? Document.GetRangeFromPoint(new Point(local.X,
                ReadTextViewport(_contentScroller?.VerticalOffset ?? 0).ToNative(local.Y, XamlRoot?.RasterizationScale ?? 1)),
                PointOptions.ClientCoordinates).StartPosition;
            SetPointerSelection(_chipPointerAnchor, head); // Text-range dragging, never OLE object dragging/resizing.
        });
    }

    private void OnChipPointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (_composing) return;
        if (_chipPointer == args.Pointer.PointerId)
        {
            _chipPointer = null;
            HandleChipPointer(args, () => ReleasePointerCapture(args.Pointer));
        }
        // Do not consume release: Ctrl+click link opening / previews keep their existing route.
        QueueChipGeometryCheck();
    }

    private void OnChipDoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (_composing || _writing != 0) return;
        try
        {
            if (!CanHitChips || !TryTextViewportPoint(args.GetPosition(this), out var local)
                || HitChip(local, includeSelectionHandle: true) is not { Edge: var edge }) return;
            args.Handled = true;
            SetPointerSelection(edge, edge);
            QueueChipGeometryCheck();
        }
        catch (Exception error) when (OpenCodeComposerNativeGeometry.IsRecoverable(error))
        {
            args.Handled = true;
            ReportNativeBoundary("chip double tap", error);
        }
    }

    private void HandleChipPointer(PointerRoutedEventArgs args, Action action)
    {
        try { action(); }
        catch (Exception error) when (OpenCodeComposerNativeGeometry.IsRecoverable(error))
        {
            args.Handled = true;
            _chipPointer = null;
            ReportNativeBoundary("chip pointer", error);
            try { ReleasePointerCapture(args.Pointer); }
            catch (Exception release) when (OpenCodeComposerNativeGeometry.IsRecoverable(release)) { ReportNativeBoundary("chip capture release", release); }
        }
    }

    private void QueueChipGeometryCheck()
    {
        if (_chipGeometryCheckPending || _composing || _writing != 0 || _canonicalChipSizes.Count == 0) return;
        _chipGeometryCheckPending = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _chipGeometryCheckPending = false;
            try
            {
                if (_composing || _writing != 0 || NativeBehindModel || NativeFailure is not null) return;
                var tolerance = 0.5 / (XamlRoot?.RasterizationScale ?? 1) + 0.001;
                foreach (var item in _native.Objects)
                {
                    if (!_canonicalChipSizes.TryGetValue(item.Token.Id, out var size) || !TryChipRectangle(item.Position, out var rect)) continue;
                    if (Math.Abs(rect.Width - size.Width) <= tolerance && Math.Abs(rect.Height - size.Height) <= tolerance) continue;
                    _nativeStyle = string.Empty;
                    QueueNativeRender(); // Canonical model projection: guarded, no model edit or undo entry.
                    break;
                }
            }
            catch (Exception error) when (OpenCodeComposerNativeGeometry.IsRecoverable(error)) { ReportNativeBoundary("chip extent callback", error); }
        });
    }
}
