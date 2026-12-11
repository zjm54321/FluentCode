using System;
using System.Collections.Generic;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using WindowsTerminalControl.WinUI;
using WinUIEx.Messaging;

namespace FluentCode.Pages.OpenCode;

/// <summary>Child HWND airspace lease. Hidden before overlapping XAML/unstable bounds are painted.</summary>
internal sealed class OpenCodePersistentPtyAirspace : IDisposable
{
    private readonly FrameworkElement _owner;
    private readonly TerminalControl _terminal;
    private readonly Func<bool> _blocked;
    private readonly Action<Action> _protocol;
    private readonly XamlRoot? _xamlRoot;
    private readonly FrameworkElement? _root;
    private readonly WindowMessageMonitor? _window;
    private readonly DispatcherQueueTimer _settleTimer;
    private readonly List<(UIElement Element, long Visibility, long Opacity)> _ancestors = new();
    private readonly PointerEventHandler _beforePointer;
    private readonly KeyEventHandler _beforeKey;
    private Rect _bounds;
    private long _quietUntil;
    private bool _geometryDirty = true;
    private Popup? _blockingPopup;
    private bool _ancestorsVisible;
    private bool _moving, _disposed, _restoreFocus;
    internal bool IsVisible { get; private set; }

    internal OpenCodePersistentPtyAirspace(FrameworkElement owner, TerminalControl terminal, Func<bool> blocked, Action<Action> protocol)
    {
        _owner = owner; _terminal = terminal; _blocked = blocked;
        _protocol = protocol;
        _beforePointer = new PointerEventHandler(BeforePointer); _beforeKey = new KeyEventHandler(BeforeKey);
        _xamlRoot = owner.XamlRoot;
        _root = _xamlRoot?.Content as FrameworkElement;
        _settleTimer = owner.DispatcherQueue.CreateTimer();
        _settleTimer.IsRepeating = false;
        _settleTimer.Tick += SettleTick;
        owner.SizeChanged += SizeChanged;
        owner.EffectiveViewportChanged += ViewportChanged;
        if (_xamlRoot is not null) _xamlRoot.Changed += RootChanged;
        for (DependencyObject? node = owner; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is UIElement element)
                _ancestors.Add((element,
                    element.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, AncestorChanged),
                    element.RegisterPropertyChangedCallback(UIElement.OpacityProperty, AncestorChanged)));
        _ancestorsVisible = AncestorsVisible();
        if (_root is not null)
        {
            _root.LayoutUpdated += Layout;
            _root.AddHandler(UIElement.PointerPressedEvent, _beforePointer, true);
            _root.AddHandler(UIElement.PreviewKeyDownEvent, _beforeKey, true);
        }
        var id = owner.XamlRoot?.ContentIslandEnvironment?.AppWindowId;
        if (id is { } windowId)
        {
            _window = new WindowMessageMonitor(Microsoft.UI.Win32Interop.GetWindowFromWindowId(windowId));
            _window.WindowMessageReceived += WindowMessage;
        }
        Hold(80);
    }

    internal void Hide()
    {
        _settleTimer.Stop();
        if (!IsVisible) return;
        if (_terminal.HasTerminalFocus) _restoreFocus = true;
        IsVisible = false;
        _protocol(() => _terminal.SetHostVisible(false));
    }

    internal void Hold(int milliseconds = 100)
    {
        if (_disposed) return;
        _geometryDirty = true;
        _quietUntil = Math.Max(_quietUntil, Environment.TickCount64 + milliseconds);
        Hide();
        QueueSettle();
    }

    internal void RestoreFocusWhenVisible() => _restoreFocus = true;

    private void BeforePointer(object sender, PointerRoutedEventArgs args)
    {
        // Button clicks open flyouts/dialogs after pointer routing. Hide in that same dispatch,
        // not one polling interval after the new popup has already painted.
        if (args.OriginalSource is DependencyObject source && !Within(source, _owner)) Hold();
    }
    private void BeforeKey(object sender, KeyRoutedEventArgs args)
    {
        if (_root?.XamlRoot is { } xamlRoot && !Within(FocusManager.GetFocusedElement(xamlRoot) as DependencyObject, _owner)) Hold();
    }
    private void WindowMessage(object? sender, WindowMessageEventArgs args)
    {
        switch (args.Message.MessageId)
        {
            case 0x0231: _moving = true; Hide(); break; // WM_ENTERSIZEMOVE (also window drag)
            case 0x0232: _moving = false; Hold(120); break;
            case 0x0005: case 0x02E0: Hold(120); break; // WM_SIZE / WM_DPICHANGED
        }
    }
    private void SizeChanged(object sender, SizeChangedEventArgs args) => _geometryDirty = true;
    private void ViewportChanged(FrameworkElement sender, EffectiveViewportChangedEventArgs args) => _geometryDirty = true;
    private void RootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => Hold(80);
    private void AncestorChanged(DependencyObject sender, DependencyProperty property)
    {
        _ancestorsVisible = AncestorsVisible();
        if (CanShow()) Hold(80);
        else Hide();
    }

    private bool CanShow() => !_disposed && !_moving && !_blocked() && _owner.IsLoaded
        && _owner.XamlRoot is not null && _ancestorsVisible;

    private void QueueSettle()
    {
        if (!CanShow() || _blockingPopup is not null || _settleTimer.IsRunning) return;
        _settleTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, _quietUntil - Environment.TickCount64));
        _settleTimer.Start();
    }

    private void Layout(object? sender, object args)
    {
        if (!CanShow()) { Hide(); return; }
        // WinUI has no root-level Popup.Opened event. Keep this synchronous as a backstop for
        // popups not opened through a renderer lease, including keyboard and delayed tooltips.
        // With no popup and no viewport/layout invalidation, there are no geometry reads.
        if (CheckLayout() && !IsVisible) QueueSettle();
    }

    private bool CheckLayout()
    {
        try
        {
            if (_geometryDirty)
            {
                var bounds = _owner.TransformToVisual(_root).TransformBounds(new Rect(0, 0, _owner.ActualWidth, _owner.ActualHeight));
                _geometryDirty = false;
                if (bounds != _bounds)
                {
                    _bounds = bounds;
                    _quietUntil = Math.Max(_quietUntil, Environment.TickCount64 + 80);
                    Hide();
                }
            }
            TrackBlockingPopup(FindOverlappingPopup(_bounds));
            if (_blockingPopup is not null || _bounds.Width <= 0 || _bounds.Height <= 0) { Hide(); return false; }
            return true;
        }
        catch (InvalidOperationException) { Hide(); return false; }
    }

    private void SettleTick(DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        if (!CanShow() || !CheckLayout()) return;
        if (Environment.TickCount64 < _quietUntil) { QueueSettle(); return; }
        try
        {
            _terminal.UpdateHostBounds();
            if (!IsVisible) { _protocol(() => _terminal.SetHostVisible(true)); IsVisible = true; }
            if (_restoreFocus)
            {
                _restoreFocus = false;
                if (Within(FocusManager.GetFocusedElement(_owner.XamlRoot) as DependencyObject, _owner)) _protocol(_terminal.FocusTerminal);
            }
        }
        catch (InvalidOperationException) { Hide(); }
    }

    private void TrackBlockingPopup(Popup? popup)
    {
        if (ReferenceEquals(popup, _blockingPopup)) return;
        if (_blockingPopup is { } previous) previous.Closed -= BlockingPopupClosed;
        _blockingPopup = popup;
        if (popup is not null) popup.Closed += BlockingPopupClosed;
    }

    private void BlockingPopupClosed(object? sender, object args)
    {
        if (!ReferenceEquals(sender, _blockingPopup)) return;
        TrackBlockingPopup(null);
        Hold(80);
    }

    private Popup? FindOverlappingPopup(Rect bounds)
    {
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(_owner.XamlRoot))
        {
            if (popup.Child is not FrameworkElement child || child.ActualWidth <= 0 || child.ActualHeight <= 0) return popup;
            try
            {
                var rectangle = child.TransformToVisual(_root).TransformBounds(new Rect(0, 0, child.ActualWidth, child.ActualHeight));
                rectangle.Intersect(bounds);
                if (!rectangle.IsEmpty && rectangle.Width > 0 && rectangle.Height > 0) return popup;
            }
            catch (InvalidOperationException) { return popup; }
        }
        return null;
    }

    private bool AncestorsVisible()
    {
        foreach (var (element, _, _) in _ancestors)
            if (element.Visibility != Visibility.Visible || element.Opacity < 1) return false;
        return true;
    }
    private static bool Within(DependencyObject? node, DependencyObject owner)
    {
        for (; node is not null; node = VisualTreeHelper.GetParent(node)) if (ReferenceEquals(node, owner)) return true;
        return false;
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; Hide();
        TrackBlockingPopup(null);
        _settleTimer.Tick -= SettleTick;
        _owner.SizeChanged -= SizeChanged;
        _owner.EffectiveViewportChanged -= ViewportChanged;
        if (_xamlRoot is not null) _xamlRoot.Changed -= RootChanged;
        foreach (var (element, visibility, opacity) in _ancestors)
        {
            element.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, visibility);
            element.UnregisterPropertyChangedCallback(UIElement.OpacityProperty, opacity);
        }
        _ancestors.Clear();
        if (_window is not null) { _window.WindowMessageReceived -= WindowMessage; _window.Dispose(); }
        if (_root is not null)
        {
            _root.LayoutUpdated -= Layout;
            _root.RemoveHandler(UIElement.PointerPressedEvent, _beforePointer);
            _root.RemoveHandler(UIElement.PreviewKeyDownEvent, _beforeKey);
        }
    }
}
