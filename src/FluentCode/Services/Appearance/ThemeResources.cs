using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace FluentCode.Services.Appearance;

internal static class ThemeResources
{
    private static readonly ConditionalWeakTable<FrameworkElement, List<Action>> Observers = new();
    private static readonly List<WeakReference<FrameworkElement>> Hosts = new();
    private static int _pruneHostsAt = 16;

    // Images without theme-resource properties can be skipped by WinUI's theme walk even though
    // ActualTheme subsequently reports the new value. Reconcile those hosts after the root changes.
    internal static void Observe(FrameworkElement host, Action refresh)
    {
        if (!Observers.TryGetValue(host, out var callbacks))
        {
            Observers.Add(host, callbacks = new());
            if (Hosts.Count >= _pruneHostsAt)
            {
                Hosts.RemoveAll(static entry => !entry.TryGetTarget(out _));
                _pruneHostsAt = Math.Max(16, Hosts.Count * 2);
            }
            Hosts.Add(new(host));
        }
        callbacks.Add(refresh);
        host.Loaded += (_, _) => refresh();
        host.ActualThemeChanged += (_, _) => host.DispatcherQueue.TryEnqueue(() => refresh());
        refresh();
    }

    internal static void RefreshRoot(FrameworkElement root)
        => root.DispatcherQueue.TryEnqueue(() =>
        {
            for (var i = Hosts.Count - 1; i >= 0; i--)
            {
                if (!Hosts[i].TryGetTarget(out var host)) { Hosts.RemoveAt(i); continue; }
                if (host.XamlRoot is not null && host.XamlRoot == root.XamlRoot && Observers.TryGetValue(host, out var callbacks))
                    foreach (var refresh in callbacks) refresh();
            }
            _pruneHostsAt = Math.Max(16, Hosts.Count * 2);
        });

    /// <summary>Resolve in the element's theme, not Application.RequestedTheme (which may differ).</summary>
    internal static Brush Brush(FrameworkElement scope, string key)
        => ResolveBrush(scope.ActualTheme, key);

    internal static Brush Brush(ElementTheme theme, string key) => ResolveBrush(theme, key);

    internal static ElementTheme ResolveTheme(XamlRoot? owner, FrameworkElement? anchor = null)
        => (anchor ?? owner?.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default;

    /// <summary>PopupRoot is outside the window root's theme inheritance tree.</summary>
    internal static ContentDialog CreateDialog(XamlRoot? owner, FrameworkElement? anchor = null)
    {
        var dialog = new ContentDialog { XamlRoot = owner };
        void Apply(ElementTheme theme)
        {
            dialog.RequestedTheme = theme;
            // Never pin a dialog body to a snapshot of the owner's theme.
            if (dialog.Content is FrameworkElement content && content.RequestedTheme != ElementTheme.Default)
                content.RequestedTheme = ElementTheme.Default;
        }
        Apply(ResolveTheme(owner, anchor));
        var binding = new ThemeBinding(() => anchor ?? owner?.Content as FrameworkElement, Apply);
        // ContentDialog has no Opening event in WinUI. Loaded covers template attachment;
        // Opened reconciles again after any reparenting performed while showing the dialog.
        dialog.Loaded += (_, _) => binding.Start();
        dialog.Opened += (_, _) => binding.Start();
        dialog.Closed += (_, _) => binding.Stop();
        dialog.Unloaded += (_, _) => binding.Stop();
        return dialog;
    }

    internal static void BindPopupTheme(Popup popup, FrameworkElement child, XamlRoot? owner, FrameworkElement? anchor = null)
    {
        child.RequestedTheme = ResolveTheme(owner, anchor);
        var binding = new ThemeBinding(() => anchor ?? owner?.Content as FrameworkElement, theme => child.RequestedTheme = theme);
        popup.Opened += (_, _) => binding.Start();
        popup.Closed += (_, _) => binding.Stop();
        if (popup.IsOpen) binding.Start();
    }

    internal static void BindFlyoutTheme(FlyoutBase flyout, FrameworkElement? anchor = null)
    {
        var originalStyle = flyout switch
        {
            Flyout content => content.FlyoutPresenterStyle,
            MenuFlyout menu => menu.MenuFlyoutPresenterStyle,
            _ => null,
        };
        void Apply(ElementTheme theme)
        {
            // Opening can precede presenter creation. Its style covers the very first chrome frame.
            var style = new Style(flyout is MenuFlyout ? typeof(MenuFlyoutPresenter) : typeof(FlyoutPresenter))
            { BasedOn = originalStyle };
            style.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, theme));
            if (flyout is Flyout content)
            {
                content.FlyoutPresenterStyle = style;
                if (content.Content is FrameworkElement body)
                {
                    body.RequestedTheme = theme;
                    ApplyPresenter(body, theme);
                }
            }
            else if (flyout is MenuFlyout menu)
            {
                menu.MenuFlyoutPresenterStyle = style;
                foreach (var item in menu.Items) ApplyPresenter(item, theme);
            }
        }
        var binding = new ThemeBinding(() => anchor ?? flyout.Target ?? flyout.XamlRoot?.Content as FrameworkElement, Apply);
        flyout.Opening += (_, _) => binding.Start();
        flyout.Opened += (_, _) => binding.Refresh();
        flyout.Closed += (_, _) => binding.Stop();
    }

    internal static ToolTip BindToolTipTheme(ToolTip tooltip, FrameworkElement anchor)
    {
        tooltip.RequestedTheme = anchor.ActualTheme;
        var binding = new ThemeBinding(() => anchor, theme => tooltip.RequestedTheme = theme);
        tooltip.Opened += (_, _) => binding.Start();
        tooltip.Closed += (_, _) => binding.Stop();
        if (tooltip.IsOpen) binding.Start();
        return tooltip;
    }

    private static void ApplyPresenter(DependencyObject child, ElementTheme theme)
    {
        for (DependencyObject? current = child; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is FlyoutPresenter or MenuFlyoutPresenter)
            {
                ((FrameworkElement)current).RequestedTheme = theme;
                return;
            }
    }

    // The owner must not retain an unshown/failed popup. Only the popup holds this binding strongly;
    // the root event holds a weak reference, and normal Closed/Unloaded paths remove it synchronously.
    private sealed class ThemeBinding(Func<FrameworkElement?> resolveSource, Action<ElementTheme> apply)
    {
        private FrameworkElement? _source;
        private Windows.Foundation.TypedEventHandler<FrameworkElement, object>? _changed;

        internal void Start()
        {
            Stop();
            _source = resolveSource();
            Refresh();
            if (_source is null) return;
            var weak = new WeakReference<ThemeBinding>(this);
            Windows.Foundation.TypedEventHandler<FrameworkElement, object>? changed = null;
            changed = (sender, _) =>
            {
                if (weak.TryGetTarget(out var binding)) binding.Refresh();
                else sender.ActualThemeChanged -= changed;
            };
            _changed = changed;
            _source.ActualThemeChanged += changed;
        }

        internal void Refresh() => apply(_source?.ActualTheme ?? ElementTheme.Default);

        internal void Stop()
        {
            if (_source is not null && _changed is not null) _source.ActualThemeChanged -= _changed;
            _source = null;
            _changed = null;
        }
    }

    // Why this still goes through the XAML parser (audit row B26 asked for a direct resource lookup; not done):
    // a {ThemeResource} on an element with RequestedTheme is resolved by the framework in that element's theme,
    // and in the high-contrast dictionary while high contrast is on. A lookup from code cannot ask for a theme:
    // Application.Current.Resources[key] always answers for the application theme, and the window root's theme
    // can differ from it (AppThemeController sets RequestedTheme on the root, not on the application). Indexing
    // ThemeDictionaries["Light" / "Default" / "HighContrast"] by hand would have to repeat the framework's
    // merge order and has not been compared with this path on screen. Do not replace it with a plain lookup.
    // Framework source read for this: microsoft-ui-xaml main (9402930972f2), dxaml/xcp/components/DependencyObject/
    // Theming.cpp (SetThemeResourceBinding), dxaml/xcp/core/core/elements/Resources.cpp (EnsureActiveThemeDictionary),
    // dxaml/xcp/dxaml/lib/ResourceDictionary_partial.cpp (GetItem).
    private static Brush ResolveBrush(ElementTheme theme, string key)
    {
        try
        {
            var probe = (Border)XamlReader.Load(
                "<Border xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" RequestedTheme=\""
                + theme + "\" Background=\"{ThemeResource " + key + "}\"/>");
            return probe.Background;
        }
        catch (System.Exception ex)
        {
            throw new System.InvalidOperationException($"Cannot resolve theme brush {key} ({theme}).", ex);
        }
    }

    /// <summary>Keep native template aliases in theme dictionaries so WinUI invalidates active visual states.</summary>
    internal static void Aliases(FrameworkElement scope, params (string Alias, string Key)[] aliases)
    {
        foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
        {
            var resources = new ResourceDictionary();
            foreach (var (alias, key) in aliases) resources[alias] = ResolveBrush(theme, key);
            scope.Resources.ThemeDictionaries[theme.ToString()] = resources;
        }
        // Do not shadow the native high-contrast template resources with normal-theme snapshots.
        scope.Resources.ThemeDictionaries["HighContrast"] = new ResourceDictionary();
    }
}
