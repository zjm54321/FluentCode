using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace FluentCode.Pages.OpenCode;

internal enum OpenCodeTabStatusGlyph { None, Working, Background, Retrying, NeedsYou, Failed, Interrupted, Unread }

/// <summary>会话标签标题前的 16×16 状态位；空闲时整格收起。状态文字由标签的 ItemStatus 承担，本格对 UIA 不可见。</summary>
internal sealed class OpenCodeTabStatusSlot : Grid, IOpenCodeWorkingClockSubscriber
{
    private const string AccentKey = "AccentFillColorDefaultBrush";
    private const string AccentTextKey = "AccentTextFillColorPrimaryBrush";
    private const string NeutralKey = "TextFillColorSecondaryBrush";
    private const string CautionKey = "SystemFillColorCautionBrush";
    private const string CriticalKey = "SystemFillColorCriticalBrush";
    private const string CautionDotStyleKey = "OpenCodeCautionDotStyle";
    private const string DesktopMonitorGlyph = "\uE7F4"; // TVMonitor：CUA 桌面操控进行中。
    private const double DesktopMonitorSize = 13;
    private const double DesktopDotSize = 6;
    private const double InterruptedMarkSize = 10; // 字形占字号的 7/8，约 8.75 DIP，与未读圆点同等分量。

    // 呼吸脉冲：沿用 B13 共享工作时钟相位（1.8s 周期），透明度在 0.45 ↔ 1.0 之间平滑余弦呼吸，零额外计时器。
    private const string DesktopDotPulseExpression = "0.725 + 0.275 * Cos(clock.Phase * 6.2831853)";

    private readonly List<(UIElement Element, long Token)> _visibilityWatches = new();
    private ProgressRing? _ring;
    private Ellipse? _ringDot, _dot, _desktopDot;
    private FontIcon? _retry;
    private InfoBadge? _badge;
    private FontIcon? _interrupted;
    private Grid? _failed, _desktopControl;
    private OpenCodeTabStatusGlyph _glyph;
    private bool _overlay;
    private bool _desktopControlActive;
    private bool _loaded;
    private bool _pulsing;

    internal OpenCodeTabStatusSlot()
    {
        Width = Height = OpenCodeWorkingMotion.StatusCellSize;
        Margin = new Thickness(0, 0, 8, 0);
        VerticalAlignment = VerticalAlignment.Center;
        IsHitTestVisible = false;
        Visibility = Visibility.Collapsed;
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    internal bool DesktopControlActive
    {
        get => _desktopControlActive;
        set
        {
            if (_desktopControlActive == value) return;
            _desktopControlActive = value;
            Render();
        }
    }

    internal void Clear()
    {
        var hadDesktop = _desktopControlActive;
        _desktopControlActive = false;
        UnwatchVisibility();
        if (_glyph == OpenCodeTabStatusGlyph.None && !_overlay && !hadDesktop)
        {
            UpdatePulse();
            return;
        }
        _glyph = OpenCodeTabStatusGlyph.None;
        _overlay = false;
        Render();
    }

    internal void Show(OpenCodeTabStatusGlyph glyph, bool unreadOverlay = false)
    {
        unreadOverlay &= glyph == OpenCodeTabStatusGlyph.Background;
        if (glyph == _glyph && unreadOverlay == _overlay) return;
        _glyph = glyph;
        _overlay = unreadOverlay;
        if (_desktopControlActive) return;
        Render();
    }

    void IOpenCodeWorkingClockSubscriber.OnWorkingClockStateChanged(OpenCodeWorkingClock clock) => RenderPulse();

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        if (_desktopControlActive) WatchVisibility();
        UpdatePulse();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) return; // The old parent's unload can follow the new Loaded.
        _loaded = false;
        UnwatchVisibility();
        UpdatePulse();
    }

    private void Render()
    {
        if (_ring is not null) _ring.IsActive = false;
        if (!_desktopControlActive) UpdatePulse();
        Children.Clear();
        if (_desktopControlActive)
        {
            Children.Add(EnsureDesktopControlVisual());
            Visibility = Visibility.Visible;
            UpdatePulse();
            return;
        }
        switch (_glyph)
        {
            case OpenCodeTabStatusGlyph.Working or OpenCodeTabStatusGlyph.Background:
                _ring ??= Raw(OpenCodeProgressRingSync.Create(
                    OpenCodeWorkingMotion.RingSize, OpenCodeWorkingMotion.RingAccessibleName));
                OpenCodeToolTheme.Apply(_ring, OpenCodeToolTheme.Ring(
                    _glyph == OpenCodeTabStatusGlyph.Working ? AccentKey : NeutralKey));
                _ring.IsActive = true;
                Children.Add(_ring);
                if (_overlay) Children.Add(_ringDot ??= Dot(6));
                break;
            case OpenCodeTabStatusGlyph.Retrying:
                Children.Add(_retry ??= Icon("\uE72C", CautionKey)); // Refresh：重试等待期间不旋转。
                break;
            case OpenCodeTabStatusGlyph.NeedsYou:
                Children.Add(_badge ??= Raw(new InfoBadge
                {
                    Style = OpenCodeInteractionUi.TryStyle("CautionIconInfoBadgeStyle"),
                    Width = OpenCodeWorkingMotion.StatusCellSize,
                    Height = OpenCodeWorkingMotion.StatusCellSize,
                }));
                break;
            case OpenCodeTabStatusGlyph.Failed:
                Children.Add(_failed ??= Outcome("\uF13D", CriticalKey)); // 环 + 叉：执行失败。
                break;
            case OpenCodeTabStatusGlyph.Interrupted:
                Children.Add(_interrupted ??= Icon("\uE73B", NeutralKey, InterruptedMarkSize)); // 灰色实心小方块：用户停止，不是错误。
                break;
            case OpenCodeTabStatusGlyph.Unread:
                Children.Add(_dot ??= Dot(8));
                break;
        }
        Visibility = _glyph == OpenCodeTabStatusGlyph.None ? Visibility.Collapsed : Visibility.Visible;
    }

    private Grid EnsureDesktopControlVisual()
    {
        if (_desktopControl is not null) return _desktopControl;
        var monitor = Icon(DesktopMonitorGlyph, AccentTextKey, DesktopMonitorSize);
        monitor.Margin = new Thickness(0, 0, 2, 2);
        var dot = Raw(new Ellipse { Style = OpenCodeInteractionUi.TryStyle(CautionDotStyleKey) });
        dot.Width = dot.Height = DesktopDotSize;
        dot.HorizontalAlignment = HorizontalAlignment.Right;
        dot.VerticalAlignment = VerticalAlignment.Bottom;
        dot.Margin = new Thickness(0, 0, 0, 1);
        _desktopDot = dot;
        _desktopControl = Raw(new Grid
        {
            Width = OpenCodeWorkingMotion.StatusCellSize,
            Height = OpenCodeWorkingMotion.StatusCellSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { monitor, dot },
        });
        return _desktopControl;
    }

    private void UpdatePulse()
    {
        var clock = OpenCodeWorkingClock.Shared;
        if (_desktopControlActive && _loaded)
        {
            if (_visibilityWatches.Count == 0) WatchVisibility();
            if (IsEffectivelyVisible())
            {
                OpenCodeWorkingClockComposition.EnsureInitialized();
                if (!clock.Join(this)) RenderPulse();
                return;
            }
        }
        else
        {
            UnwatchVisibility();
        }

        clock.Leave(this);
        RenderPulse();
    }

    private bool IsEffectivelyVisible()
    {
        if (!IsLoaded || Visibility != Visibility.Visible) return false;
        try
        {
            for (DependencyObject? node = this; node is not null; node = VisualTreeHelper.GetParent(node))
                if (node is UIElement { Visibility: Visibility.Collapsed }) return false;
            return true;
        }
        catch (COMException)
        {
            return false; // Native tree detached during Loaded/Unloaded.
        }
    }

    private void WatchVisibility()
    {
        UnwatchVisibility();
        if (!IsLoaded) return;
        try
        {
            for (DependencyObject? node = this; node is not null; node = VisualTreeHelper.GetParent(node))
                if (node is UIElement element)
                    _visibilityWatches.Add((element, element.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, OnVisibilityChanged)));
        }
        catch (COMException)
        {
            UnwatchVisibility();
        }
    }

    private void UnwatchVisibility()
    {
        foreach (var (element, token) in _visibilityWatches)
            try { element.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, token); }
            catch (COMException) { /* The native ancestor has already gone away. */ }
        _visibilityWatches.Clear();
    }

    private void OnVisibilityChanged(DependencyObject sender, DependencyProperty dp) => UpdatePulse();

    private void RenderPulse()
    {
        if (_desktopDot is null) return;
        var clock = OpenCodeWorkingClock.Shared;
        if (clock.IsJoined(this) && clock.IsRunning) StartPulse();
        else StopPulse();
    }

    private void StartPulse()
    {
        if (_pulsing || _desktopDot is null) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(_desktopDot);
            var compositor = visual.Compositor;
            var pulse = compositor.CreateExpressionAnimation(DesktopDotPulseExpression);
            pulse.SetReferenceParameter("clock", OpenCodeWorkingClockComposition.PhaseSet(compositor));
            visual.StartAnimation(nameof(Visual.Opacity), pulse);
            _pulsing = true;
        }
        catch
        {
            // 合成不可用时退回静态圆点（装饰脉冲失败不影响桌面操控状态）。
            _pulsing = true;
            StopPulse();
        }
    }

    private void StopPulse()
    {
        if (!_pulsing || _desktopDot is null) return;
        _pulsing = false;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(_desktopDot);
            visual.StopAnimation(nameof(Visual.Opacity));
            visual.Opacity = 1f;
        }
        catch
        {
        }
    }

    private static Grid Outcome(string mark, string brushKey) => Raw(new Grid
    {
        Width = OpenCodeWorkingMotion.RingSize,
        Height = OpenCodeWorkingMotion.RingSize,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Children = { Icon("\uF138", brushKey), Icon(mark, brushKey) },
    });

    private static FontIcon Icon(string glyph, string brushKey, double fontSize = OpenCodeWorkingMotion.RingSize)
    {
        var icon = Raw(new FontIcon
        {
            Glyph = glyph,
            FontSize = fontSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        OpenCodeToolTheme.Apply(icon, OpenCodeToolTheme.Icon(brushKey));
        return icon;
    }

    private static Ellipse Dot(double size)
    {
        var dot = Raw(new Ellipse { Style = OpenCodeInteractionUi.TryStyle(OpenCodeInteractionUi.AttentionDotStyleKey) });
        dot.Width = dot.Height = size;
        dot.HorizontalAlignment = HorizontalAlignment.Center;
        dot.VerticalAlignment = VerticalAlignment.Center;
        return dot;
    }

    private static T Raw<T>(T element) where T : FrameworkElement
    {
        AutomationProperties.SetAccessibilityView(element, AccessibilityView.Raw);
        return element;
    }
}
