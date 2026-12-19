// Inert WinUI lifecycle surfaces. The actual production ThemeResources.cs executes unchanged.
using System;
using System.Collections.Generic;

namespace Windows.Foundation
{
    public delegate void TypedEventHandler<TSender, TResult>(TSender sender, TResult args);
}
namespace Microsoft.UI.Xaml
{
    using Windows.Foundation;
    public enum ElementTheme { Default, Light, Dark }
    public class DependencyObject { public DependencyObject? Parent { get; set; } }
    public class XamlRoot { public DependencyObject? Content { get; set; } }
    public class ResourceDictionary : Dictionary<string, object>
    {
        public Dictionary<string, object> ThemeDictionaries { get; } = new();
    }
    public class DispatcherQueue { public bool TryEnqueue(Action action) { action(); return true; } }
    public class FrameworkElement : DependencyObject
    {
        private ElementTheme _theme;
        public static object RequestedThemeProperty { get; } = new();
        public ElementTheme RequestedTheme { get => _theme; set => _theme = value; }
        public ElementTheme ActualTheme => _theme == ElementTheme.Default && Parent is FrameworkElement parent ? parent.ActualTheme : _theme;
        public XamlRoot? XamlRoot { get; set; }
        public Style? Style { get; set; }
        public DispatcherQueue DispatcherQueue { get; } = new();
        public ResourceDictionary Resources { get; } = new();
        private TypedEventHandler<FrameworkElement, object>? _changed;
        public event TypedEventHandler<FrameworkElement, object> ActualThemeChanged { add => _changed += value; remove => _changed -= value; }
        public int Subscribers => _changed?.GetInvocationList().Length ?? 0;
        public event EventHandler? Loaded;
        public event EventHandler? Unloaded;
        public void Load() => Loaded?.Invoke(this, EventArgs.Empty);
        public void Unload() => Unloaded?.Invoke(this, EventArgs.Empty);
        public void Change(ElementTheme theme) { RequestedTheme = theme; _changed?.Invoke(this, new()); }
    }
    public class Style(Type targetType)
    {
        public Type TargetType { get; } = targetType;
        public Style? BasedOn { get; set; }
        public List<Setter> Setters { get; } = new();
    }
    public class Setter(object property, object value)
    {
        public object Property { get; } = property;
        public object Value { get; } = value;
    }
}
namespace Microsoft.UI.Xaml.Media
{
    public class Brush;
    public static class VisualTreeHelper
    {
        public static Microsoft.UI.Xaml.DependencyObject? GetParent(Microsoft.UI.Xaml.DependencyObject element) => element.Parent;
    }
}
namespace Microsoft.UI.Xaml.Markup
{
    public static class XamlReader
    {
        public static object Load(string text) => new Microsoft.UI.Xaml.Controls.Border();
    }
}
namespace Microsoft.UI.Xaml.Controls
{
    using Microsoft.UI.Xaml;
    public class Border : FrameworkElement { public Media.Brush Background { get; } = new(); }
    public class ContentDialog : FrameworkElement
    {
        public object? Content { get; set; }
        public event EventHandler? Opened;
        public event EventHandler? Closed;
        public void Open()
        {
            if (Content is FrameworkElement content) content.Parent = this;
            Load();
            Opened?.Invoke(this, EventArgs.Empty);
        }
        public void Close() => Closed?.Invoke(this, EventArgs.Empty);
    }
    public class Flyout : Primitives.FlyoutBase
    {
        public object? Content { get; set; }
        public Style? FlyoutPresenterStyle { get; set; }
    }
    public class MenuFlyout : Primitives.FlyoutBase
    {
        public List<FrameworkElement> Items { get; } = new();
        public Style? MenuFlyoutPresenterStyle { get; set; }
    }
    public class FlyoutPresenter : FrameworkElement;
    public class MenuFlyoutPresenter : FrameworkElement;
    public class ToolTip : FrameworkElement
    {
        public bool IsOpen { get; set; }
        public event EventHandler? Opened;
        public event EventHandler? Closed;
        public void Open() { IsOpen = true; Opened?.Invoke(this, EventArgs.Empty); }
        public void Close() { IsOpen = false; Closed?.Invoke(this, EventArgs.Empty); }
    }
}
namespace Microsoft.UI.Xaml.Controls.Primitives
{
    using Microsoft.UI.Xaml;
    public class Popup
    {
        public bool IsOpen { get; set; }
        public event EventHandler? Opened;
        public event EventHandler? Closed;
        public void Open() { IsOpen = true; Opened?.Invoke(this, EventArgs.Empty); }
        public void Close() { IsOpen = false; Closed?.Invoke(this, EventArgs.Empty); }
    }
    public class FlyoutBase
    {
        public FrameworkElement? Target { get; set; }
        public XamlRoot? XamlRoot { get; set; }
        public event EventHandler? Opening;
        public event EventHandler? Opened;
        public event EventHandler? Closed;
        public void Open() { Opening?.Invoke(this, EventArgs.Empty); Opened?.Invoke(this, EventArgs.Empty); }
        public void Close() => Closed?.Invoke(this, EventArgs.Empty);
    }
}
