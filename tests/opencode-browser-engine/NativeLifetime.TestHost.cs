using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

// Native storage/event seams only. Move and visibility walks are extracted verbatim from production.
namespace Microsoft.UI.Xaml
{
    public enum Visibility { Visible, Collapsed }
    public class DependencyObject
    {
        internal DependencyObject? VisualParent;
        internal bool ThrowParent;
    }
    public class UIElement : DependencyObject
    {
        public static readonly object VisibilityProperty = new();
        private readonly Dictionary<long, Action<DependencyObject, object>> _watches = new();
        private Visibility _visibility;
        public Visibility Visibility
        {
            get => _visibility;
            set { _visibility = value; foreach (var callback in new List<Action<DependencyObject, object>>(_watches.Values)) callback(this, VisibilityProperty); }
        }
        public object? Parent { get; set; }
        private long _token;
        public long RegisterPropertyChangedCallback(object property, Action<DependencyObject, object> callback)
        { _watches.Add(++_token, callback); return _token; }
        public void UnregisterPropertyChangedCallback(object property, long token) => _watches.Remove(token);
        internal int WatchCount => _watches.Count;
    }
}
namespace Microsoft.UI.Xaml.Controls
{
    public sealed class ElementCollection : System.Collections.ObjectModel.Collection<UIElement>
    {
        internal bool ThrowAdd, ThrowRemove;
        protected override void InsertItem(int index, UIElement item)
        {
            if (ThrowAdd) throw new COMException("invalid visual parent");
            base.InsertItem(index, item);
        }
        protected override void RemoveItem(int index)
        {
            if (ThrowRemove) throw new COMException("detach failed");
            base.RemoveItem(index);
        }
    }
    public class Panel : UIElement { public ElementCollection Children { get; } = new(); }
    public class Grid : Panel { }
    public class TextBlock : UIElement { public bool IsLoaded { get; set; } }
}
namespace Microsoft.UI.Xaml.Media
{
    public static class VisualTreeHelper
    {
        internal static int ParentCalls;
        public static DependencyObject? GetParent(DependencyObject node)
        {
            ParentCalls++;
            if (node.ThrowParent) throw new COMException("detached tree", unchecked((int)0x80004005));
            return node.VisualParent;
        }
    }
}

internal sealed partial class IndicatorVisibilityProbe
{
    private readonly TextBlock _label = new();
    private readonly List<(UIElement Element, long Token)> _visibilityWatches = new();
    private void Update() => Running = AncestorsVisible();
    internal bool Running;
    internal TextBlock Label => _label;
    internal void Watch() { WatchVisibility(); Update(); }
    internal bool Visible() => AncestorsVisible();
    internal void Clear() => UnwatchVisibility();
}
internal static partial class BrowserMoveProbe
{
    internal static bool Run(Grid surface, Grid to) => Move(surface, to);
    internal static bool Detach(Grid surface) => DetachSurface(surface);
}

internal static class NativeLifetimeTests
{
    private static int _checks;
    private static void Check(bool value, string name)
    { if (!value) throw new Exception("r33 native lifetime: " + name); _checks++; }
    [ModuleInitializer]
    internal static void Run()
    {
        var first = new Grid(); var second = new Grid(); var surface = new Grid();
        second.Children.Add(surface);
        surface.Parent = first; surface.VisualParent = first;
        BrowserMoveProbe.Run(surface, second);
        Check(second.Children.Count == 1, "idempotent target membership wins over stale Parent");
        second.Children.Clear();
        first.Children.Add(surface);
        surface.Parent = null;
        BrowserMoveProbe.Run(surface, second);
        Check(first.Children.Count == 0 && second.Children.Count == 1, "visual parent detached when logical Parent is null");
        var logical = new Grid(); var visual = new Grid(); var target = new Grid();
        logical.Children.Add(surface); visual.Children.Add(surface);
        surface.Parent = logical; surface.VisualParent = visual;
        BrowserMoveProbe.Run(surface, target);
        Check(logical.Children.Count == 0 && visual.Children.Count == 0 && target.Children.Count == 1,
            "both differing logical and visual owners detached");
        BrowserMoveProbe.Run(surface, target);
        Check(target.Children.Count == 1, "repeat Move never double-adds");
        var failing = new Grid(); failing.Children.ThrowAdd = true;
        Check(!BrowserMoveProbe.Run(new(), failing) && failing.Children.Count == 0, "COM Add failure is contained without duplicate ownership");
        surface.ThrowParent = true;
        Check(!BrowserMoveProbe.Run(surface, new()) && !BrowserMoveProbe.Detach(surface), "COM parent failure is contained by move and removal");
        surface.ThrowParent = false; surface.Parent = target; surface.VisualParent = target;
        target.Children.ThrowRemove = true;
        Check(!BrowserMoveProbe.Detach(surface) && target.Children.Count == 1, "COM detach failure preserves existing owner and returns failure");

        var indicator = new IndicatorVisibilityProbe();
        indicator.Label.ThrowParent = true;
        var calls = Microsoft.UI.Xaml.Media.VisualTreeHelper.ParentCalls;
        indicator.Watch();
        Check(!indicator.Visible() && indicator.Label.WatchCount == 0
            && Microsoft.UI.Xaml.Media.VisualTreeHelper.ParentCalls == calls, "unloaded label never walks native parents");
        indicator.Label.IsLoaded = true;
        indicator.Watch();
        Check(!indicator.Visible() && indicator.Label.WatchCount == 0, "COM failure unwinds partial visibility watches and stops clock");
        indicator.Label.ThrowParent = false;
        var ancestor = new Grid(); indicator.Label.VisualParent = ancestor;
        indicator.Watch();
        Check(indicator.Running && ancestor.WatchCount == 1, "loaded visible ancestors register");
        ancestor.Visibility = Visibility.Collapsed;
        Check(!indicator.Running, "collapsed pooled ancestor immediately stops working indicator");
        ancestor.Visibility = Visibility.Visible;
        Check(indicator.Running, "reactivated ancestor resumes indicator");
        indicator.Clear();
        Check(indicator.Label.WatchCount == 0 && ancestor.WatchCount == 0, "visibility watchers fully release");
        Console.WriteLine($"PASS r33 native lifetime: {_checks} assertions (verbatim Move/visibility methods, inert WinUI storage).");
    }
}
