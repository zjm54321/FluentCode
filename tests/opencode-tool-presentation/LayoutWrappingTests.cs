using System;
using System.Collections.Generic;
using FluentCode.Pages.OpenCode;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

internal static class LayoutWrappingTests
{
    private static int _checks;
    private static void Check(bool value, string name)
    {
        if (!value) throw new InvalidOperationException(name);
        _checks++;
    }

    private static void Main()
    {
        var chip = new Border();
        var label = new TextBlock { FontSize = 14 };
        var icon = new Viewbox { Width = 14, Height = 14 };
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(icon);
        content.Children.Add(label);
        chip.Children.Add(content);
        OpenCodeLinkChipView.AlignForTest(chip, label, icon);
        Check(OpenCodeLinkChipView.IsChip(chip) && !OpenCodeLinkChipView.IsChip(content), "only chip root carries inline marker");
        OpenCodeToolDetailContent.EnforceWrapping(chip, 10);
        Check(label.TextWrapping == TextWrapping.NoWrap && double.IsPositiveInfinity(label.MaxWidth)
            && double.IsPositiveInfinity(chip.MaxWidth) && icon.Width == 14, "detail wrapping stops before chip caps or label wrapping");
        var changes = chip.MetricChanges + icon.MetricChanges;
        chip.Load();
        label.Resize();
        label.ChangeFont();
        Check(chip.MetricChanges + icon.MetricChanges == changes, "repeated inline alignment does not mutate settled geometry");
        Check(chip.XamlRoot!.Observers == 1, "loaded chip subscribes one root observer");
        chip.Load();
        Check(chip.XamlRoot.Observers == 1, "repeated loaded does not duplicate root observers");
        label.MeasuredHeight = 20;
        label.BaselineOffset = 16;
        chip.XamlRoot.RasterizationScale = 1;
        chip.XamlRoot.Change();
        Check(chip.Height == 20 && chip.Margin.Bottom == -4 && label.Invalidations == 1,
            "DPI root change remeasures height and preserves inline descent");
        chip.Unload();
        Check(chip.XamlRoot.Observers == 0, "unloaded chip unsubscribes root observer");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new(1, GridUnitType.Star), ActualWidth = 40 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new(1, GridUnitType.Star), ActualWidth = 40 });
        var text = new TextBlock();
        grid.Children.Add(text);
        OpenCodeToolDetailContent.EnforceWrapping(grid, 80);
        Check(text.MaxWidth == 80 && text.TextWrapping == TextWrapping.Wrap, "ordinary grid text wraps");
        OpenCodeToolDetailContent.EnforceWrapping(grid, 760);
        Check(text.MaxWidth == 760 && grid.MaxWidth == 760, "widen ignores stale column ActualWidth");
        var bounded = new TextBlock { MaxWidth = 420 };
        grid.Children.Add(bounded);
        OpenCodeToolDetailContent.EnforceWrapping(grid, 260);
        OpenCodeToolDetailContent.EnforceWrapping(grid, 760);
        Check(bounded.MaxWidth == 420, "widen preserves intentional original width limit");
        var viewport = new ScrollViewer { HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalOffset = 84 };
        var carousel = new StackPanel { Orientation = Orientation.Horizontal };
        viewport.Children.Add(carousel);
        OpenCodeToolDetailContent.EnforceWrapping(viewport, 260, preserveHorizontalViewports: true);
        Check(viewport.MaxWidth == 260 && viewport.HorizontalScrollMode == ScrollMode.Enabled
            && viewport.HorizontalScrollBarVisibility == ScrollBarVisibility.Auto && viewport.HorizontalOffset == 84
            && double.IsPositiveInfinity(carousel.MaxWidth), "child preview bounds carousel viewport without touching scrollable content");
        OpenCodeToolDetailContent.EnforceWrapping(viewport, 260);
        Check(viewport.HorizontalScrollMode == ScrollMode.Disabled && viewport.HorizontalOffset == 0,
            "ordinary detail wrapping still disables stray horizontal scrolling");
        Console.WriteLine($"PASS layout wrapping: {_checks} assertions; production wrapping/inline alignment bodies with inert metrics.");
    }
}

namespace FluentCode.Pages.OpenCode
{
    internal static partial class OpenCodeLinkChipView
    {
        internal static void AlignForTest(FrameworkElement chip, TextBlock label, Viewbox icon) => AlignInline(chip, label, icon);
    }
    internal sealed class OpenCodeMathBlockView : FrameworkElement { }
}

namespace Microsoft.UI.Xaml
{
    public sealed record PropertyMetadata(object? DefaultValue);
    public sealed record DependencyProperty(object? DefaultValue)
    {
        public static DependencyProperty RegisterAttached(string name, Type type, Type owner, PropertyMetadata metadata) => new(metadata.DefaultValue);
    }
    public class DependencyObject
    {
        private readonly Dictionary<DependencyProperty, object?> _values = new();
        public object GetValue(DependencyProperty property) => (_values.TryGetValue(property, out var value) ? value : property.DefaultValue)!;
        public void SetValue(DependencyProperty property, object value) => _values[property] = value;
        public List<DependencyObject> Children { get; } = new();
    }
    public readonly record struct Thickness(double Left, double Top, double Right, double Bottom);
    public readonly record struct Size(double Width, double Height);
    public sealed class XamlRootChangedEventArgs : EventArgs { }
    public sealed class SizeChangedEventArgs : EventArgs { }
    public sealed class XamlRoot
    {
        public double RasterizationScale { get; set; } = 1.25;
        public event Action<XamlRoot, XamlRootChangedEventArgs>? Changed;
        public int Observers => Changed?.GetInvocationList().Length ?? 0;
        public void Change() => Changed?.Invoke(this, new());
    }
    public class FrameworkElement : DependencyObject
    {
        private double _width = double.NaN, _height = double.NaN;
        private Thickness _margin;
        public int MetricChanges { get; private set; }
        public double Width { get => _width; set { _width = value; MetricChanges++; } }
        public double Height { get => _height; set { _height = value; MetricChanges++; } }
        public Thickness Margin { get => _margin; set { _margin = value; MetricChanges++; } }
        public double MaxWidth { get; set; } = double.PositiveInfinity;
        public Size DesiredSize { get; set; }
        public XamlRoot? XamlRoot { get; set; } = new();
        public bool IsLoaded { get; private set; }
        public int Invalidations { get; private set; }
        public void InvalidateMeasure() => Invalidations++;
        public event EventHandler? Loaded;
        public event EventHandler? Unloaded;
        public void Load() { IsLoaded = true; Loaded?.Invoke(this, EventArgs.Empty); }
        public void Unload() { IsLoaded = false; Unloaded?.Invoke(this, EventArgs.Empty); }
    }
}

namespace Microsoft.UI.Xaml.Controls
{
    public enum TextWrapping { NoWrap, Wrap }
    public enum Orientation { Vertical, Horizontal }
    public enum ScrollMode { Disabled, Enabled }
    public enum ScrollBarVisibility { Disabled, Auto }
    public enum GridUnitType { Auto, Pixel, Star }
    public readonly record struct GridLength(double Value, GridUnitType Type)
    {
        public bool IsAuto => Type == GridUnitType.Auto;
    }
    public sealed class ColumnDefinition
    {
        public GridLength Width { get; set; }
        public double ActualWidth { get; set; }
    }
    public sealed class Grid : FrameworkElement
    {
        public List<ColumnDefinition> ColumnDefinitions { get; } = new();
    }
    public sealed class Border : FrameworkElement { public Thickness Padding { get; set; } }
    public sealed class StackPanel : FrameworkElement
    {
        public Orientation Orientation { get; set; }
        public double Spacing { get; set; }
    }
    public sealed class Viewbox : FrameworkElement { }
    public sealed class FontIcon : FrameworkElement { }
    public sealed class TextBlock : FrameworkElement
    {
        public static readonly DependencyProperty FontSizeProperty = new(14d), FontFamilyProperty = new("Segoe UI");
        private readonly List<Action<DependencyObject, DependencyProperty>> _callbacks = new();
        public double FontSize { get; set; }
        public double MeasuredHeight { get; set; } = 19.2;
        public double BaselineOffset { get; set; } = 15.2;
        public TextWrapping TextWrapping { get; set; }
        public void Measure(Size size) => DesiredSize = new(42, MeasuredHeight);
        public event EventHandler<SizeChangedEventArgs>? SizeChanged;
        public void Resize() => SizeChanged?.Invoke(this, new());
        public void RegisterPropertyChangedCallback(DependencyProperty property, Action<DependencyObject, DependencyProperty> callback) => _callbacks.Add(callback);
        public void ChangeFont() { foreach (var callback in _callbacks) callback(this, FontSizeProperty); }
    }
    public sealed class RichTextBlock : FrameworkElement { public TextWrapping TextWrapping { get; set; } }
    public sealed class ScrollViewer : FrameworkElement
    {
        public ScrollMode HorizontalScrollMode { get; set; }
        public ScrollBarVisibility HorizontalScrollBarVisibility { get; set; }
        public double HorizontalOffset { get; set; }
        public void ChangeView(double x, double? y, double? zoom, bool disableAnimation) => HorizontalOffset = x;
    }
}

namespace Microsoft.UI.Xaml.Media
{
    public static class VisualTreeHelper
    {
        public static int GetChildrenCount(DependencyObject root) => root.Children.Count;
        public static DependencyObject GetChild(DependencyObject root, int index) => root.Children[index];
    }
}
