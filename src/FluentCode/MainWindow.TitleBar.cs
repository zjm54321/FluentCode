using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Foundation;
using Windows.Graphics;

namespace FluentCode;

/// <summary>
/// 资源管理器式标题栏：没有单独的标题栏行。OpenCodePage 的会话标签行就是标题栏——
/// 首页标签固定在最左，会话标签、“+”之后的空白（<c>TitleBarDragRegion</c>）可拖动窗口，右侧为系统 caption 按钮。
/// 欢迎页显示时，改由欢迎页顶部的空白承担拖动区。
/// </summary>
public sealed partial class MainWindow
{
    private AppWindowTitleBar? _appWindowTitleBar;
    private XamlRoot? _hookedXamlRoot;
    private bool _titleBarClosed;
    private bool _dragRectsDirty;
    private bool _dragRectsQueued;
    private FrameworkElement? _titleBarElement;
    private Pages.OpenCodePage? _titleBarTabsPage;
    private TitleBarDragRegionCalculator.Regions? _lastDragRects;

    private void SetupCustomTitleBar()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported()) return;

        _appWindowTitleBar = AppWindow.TitleBar;
        // Own the native region explicitly: the footer's X can change without its size changing.
        _appWindowTitleBar.ExtendsContentIntoTitleBar = true;
        _appWindowTitleBar.ButtonBackgroundColor = Colors.Transparent;
        _appWindowTitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        // Caption buttons stay within the 40px tab row (tabs sit at its bottom edge, like File Explorer).
        _appWindowTitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
        RootElement.Loaded += TitleBarRoot_Loaded;
        RootElement.SizeChanged += TitleBar_SizeChanged;
        RootElement.ActualThemeChanged += TitleBarRoot_ActualThemeChanged;
        AppWindow.Changed += TitleBarAppWindow_Changed;
        Activated += TitleBarWindow_Activated;
    }

    private void TitleBarRoot_Loaded(object sender, RoutedEventArgs e)
    {
        if (_hookedXamlRoot != RootElement.XamlRoot)
        {
            if (_hookedXamlRoot != null) _hookedXamlRoot.Changed -= XamlRoot_Changed;
            _hookedXamlRoot = RootElement.XamlRoot;
            if (_hookedXamlRoot != null) _hookedXamlRoot.Changed += XamlRoot_Changed;
        }
        UpdateCaptionColors();
        UpdateTitleBarTarget();
    }

    // Includes DPI-only changes and visibility changes after restoring from the tray.
    private void XamlRoot_Changed(XamlRoot sender, XamlRootChangedEventArgs args) => RefreshTitleBarGeometry();

    private void TitleBarWindow_Activated(object sender, WindowActivatedEventArgs args) => RefreshTitleBarGeometry();

    private void TitleBarAppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidSizeChange || args.DidPresenterChange) RefreshTitleBarGeometry();
    }

    private void TitleBar_SizeChanged(object sender, SizeChangedEventArgs args) => InvalidateTitleBarDragRectangles();

    private void TitleBarTarget_Loaded(object sender, RoutedEventArgs args) => RefreshTitleBarGeometry();

    /// <summary>按当前界面（欢迎页 / 会话标签）登记拖动区；切换时调用。</summary>
    private void UpdateTitleBarTarget()
    {
        if (_appWindowTitleBar == null || _titleBarClosed) return;
        HookTitleBarTabs(_welcome is null ? ContentFrame.Content as Pages.OpenCodePage : null);
        var target = _welcome?.TitleBarDragElement ?? _titleBarTabsPage?.TitleBarDragElement;
        HookTitleBarTarget(target);
        RefreshTitleBarGeometry();
    }

    private void HookTitleBarTarget(FrameworkElement? target)
    {
        if (ReferenceEquals(target, _titleBarElement)) return;
        if (_titleBarElement is { } old)
        {
            old.Loaded -= TitleBarTarget_Loaded;
            old.SizeChanged -= TitleBar_SizeChanged;
        }
        _titleBarElement = target;
        if (target is not null)
        {
            target.Loaded += TitleBarTarget_Loaded;
            target.SizeChanged += TitleBar_SizeChanged;
        }
    }

    private void HookTitleBarTabs(Pages.OpenCodePage? page)
    {
        if (ReferenceEquals(page, _titleBarTabsPage)) return;
        if (_titleBarTabsPage is { } old) old.TitleBarTabGeometryChanged -= InvalidateTitleBarDragRectangles;
        _titleBarTabsPage = page;
        if (page is not null) page.TitleBarTabGeometryChanged += InvalidateTitleBarDragRectangles;
    }

    private void RefreshTitleBarGeometry() => UpdateCaptionInset();

    private void InvalidateTitleBarDragRectangles()
    {
        if (_titleBarClosed) return;
        _dragRectsDirty = true;
        if (_dragRectsQueued || _titleBarTabsPage?.IsDraggingTab == true) return;
        _dragRectsQueued = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _dragRectsQueued = false;
            if (!_dragRectsDirty || _titleBarClosed || _titleBarTabsPage?.IsDraggingTab == true) return;
            _dragRectsDirty = false;
            UpdateDragRectangles();
        });
    }

    private void UpdateDragRectangles()
    {
        if (_appWindowTitleBar == null || _titleBarClosed || RootElement.XamlRoot is not { } root) return;

        TitleBarDragRegionCalculator.Bounds? targetBounds = null;
        if (_titleBarElement is { IsLoaded: true, Visibility: Visibility.Visible } target && target.XamlRoot == root)
        {
            var bounds = target.TransformToVisual(null)
                .TransformBounds(new Rect(0, 0, target.ActualWidth, target.ActualHeight));
            targetBounds = new(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        }

        var size = AppWindow.ClientSize;
        var regions = TitleBarDragRegionCalculator.Calculate(targetBounds,
            _titleBarTabsPage?.MeasureTitleBarTopStrip(root), root.RasterizationScale,
            size.Width, size.Height, _appWindowTitleBar.RightInset);
        if (_lastDragRects == regions) return;
        _appWindowTitleBar.SetDragRectangles(regions switch
        {
            { Target: { } main, Strip: { } strip } => [ToNativeRect(main), ToNativeRect(strip)],
            { Target: { } main } => [ToNativeRect(main)],
            { Strip: { } strip } => [ToNativeRect(strip)],
            _ => [],
        });
        _lastDragRects = regions;
    }

    private static RectInt32 ToNativeRect(TitleBarDragRegionCalculator.PixelRect rect)
        => new(rect.X, rect.Y, rect.Width, rect.Height);

    /// <summary>标签行右端为系统 caption 按钮保留宽度（RightInset 为物理像素，换算为 DIP）。</summary>
    private void UpdateCaptionInset()
    {
        if (_appWindowTitleBar == null || _titleBarClosed || RootElement.XamlRoot is not { } root) return;
        double scale = root.RasterizationScale;
        // Minimized / RDP-reconnect windows can report a zero scale or garbage insets: ignore them.
        if (!(scale > 0) || double.IsInfinity(scale)) return;
        double inset = _appWindowTitleBar.RightInset / scale;
        if (!double.IsFinite(inset) || inset < 0) return;
        (ContentFrame.Content as Pages.OpenCodePage)?.SetTitleBarCaptionInset(inset);
        InvalidateTitleBarDragRectangles();
    }

    private void TitleBarRoot_ActualThemeChanged(FrameworkElement sender, object args) => UpdateCaptionColors();

    private void UpdateCaptionColors()
    {
        if (_appWindowTitleBar is not { } titleBar) return;
        bool dark = RootElement.ActualTheme == ElementTheme.Dark;
        var foreground = dark ? Colors.White : Colors.Black;
        titleBar.ButtonForegroundColor = foreground;
        titleBar.ButtonInactiveForegroundColor = dark ? Colors.Silver : Colors.DimGray;
        titleBar.ButtonHoverForegroundColor = foreground;
        titleBar.ButtonPressedForegroundColor = foreground;
        titleBar.ButtonHoverBackgroundColor = dark
            ? Windows.UI.Color.FromArgb(0x19, 0xFF, 0xFF, 0xFF)
            : Windows.UI.Color.FromArgb(0x14, 0, 0, 0);
        titleBar.ButtonPressedBackgroundColor = dark
            ? Windows.UI.Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF)
            : Windows.UI.Color.FromArgb(0x0B, 0, 0, 0);
    }

    private void ShutdownCustomTitleBar()
    {
        _titleBarClosed = true;
        Activated -= TitleBarWindow_Activated;
        RootElement.Loaded -= TitleBarRoot_Loaded;
        RootElement.SizeChanged -= TitleBar_SizeChanged;
        RootElement.ActualThemeChanged -= TitleBarRoot_ActualThemeChanged;
        if (_appWindowTitleBar != null) AppWindow.Changed -= TitleBarAppWindow_Changed;
        if (_hookedXamlRoot != null) _hookedXamlRoot.Changed -= XamlRoot_Changed;
        _hookedXamlRoot = null;
        HookTitleBarTarget(null);
        HookTitleBarTabs(null);
    }
}
