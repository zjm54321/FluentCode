using System;
using System.Runtime.CompilerServices;
using FluentCode.Services.Appearance;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

internal static class ThemeResourcesTests
{
    private static int _checks;
    private static void Check(bool condition, string name)
    {
        _checks++;
        if (!condition) throw new InvalidOperationException(name);
    }

    private static void Main()
    {
        var source = new FrameworkElement { RequestedTheme = ElementTheme.Light };
        var owner = new XamlRoot { Content = source };
        var anchor = new FrameworkElement { RequestedTheme = ElementTheme.Dark };
        Check(ThemeResources.ResolveTheme(owner) == ElementTheme.Light
            && ThemeResources.ResolveTheme(owner, anchor) == ElementTheme.Dark
            && ThemeResources.ResolveTheme(null) == ElementTheme.Default, "theme source precedence and absent-owner default");
        var dialog = ThemeResources.CreateDialog(owner);
        Check(dialog.XamlRoot == owner && dialog.RequestedTheme == ElementTheme.Light && source.Subscribers == 0,
            "dialog has correct first-frame theme and does not subscribe before showing");
        var body = new FrameworkElement { RequestedTheme = ElementTheme.Dark };
        dialog.Content = body;
        source.Change(ElementTheme.Dark);
        dialog.Open();
        Check(dialog.RequestedTheme == ElementTheme.Dark && body.RequestedTheme == ElementTheme.Default && source.Subscribers == 1,
            "Loaded/Opened read current owner theme and release explicit body snapshots");
        source.Change(ElementTheme.Light);
        Check(dialog.RequestedTheme == ElementTheme.Light && body.ActualTheme == ElementTheme.Light,
            "open dialog and its inheriting subtree change with the owner");
        dialog.Close();
        source.Change(ElementTheme.Dark);
        Check(source.Subscribers == 0 && dialog.RequestedTheme == ElementTheme.Light, "Closed unsubscribes, closed dialog no longer updates");
        dialog.Open();
        dialog.Open();
        Check(source.Subscribers == 1 && dialog.RequestedTheme == ElementTheme.Dark, "reopening has one subscription");
        dialog.Unload();
        Check(source.Subscribers == 0, "unloaded/failed dialog releases its owner subscription");
        var anchored = ThemeResources.CreateDialog(owner, anchor);
        anchored.Open();
        source.Change(ElementTheme.Light);
        Check(anchored.RequestedTheme == ElementTheme.Dark && source.Subscribers == 0 && anchor.Subscribers == 1, "explicit anchor owns dialog theme");
        anchor.Change(ElementTheme.Light);
        Check(anchored.RequestedTheme == ElementTheme.Light, "anchor changes update dialog live");
        anchored.Close();
        Check(anchor.Subscribers == 0, "anchor subscription detached");

        var popup = new Popup();
        var child = new FrameworkElement();
        ThemeResources.BindPopupTheme(popup, child, owner);
        Check(child.RequestedTheme == ElementTheme.Light && source.Subscribers == 0, "popup themed before open, no premature subscription");
        popup.Open();
        source.Change(ElementTheme.Dark);
        Check(child.RequestedTheme == ElementTheme.Dark && source.Subscribers == 1, "popup updates live");
        popup.Close();
        Check(source.Subscribers == 0, "popup Closed unsubscribes");
        var alreadyOpen = new Popup { IsOpen = true };
        ThemeResources.BindPopupTheme(alreadyOpen, child, owner);
        Check(source.Subscribers == 1, "already-open popup attaches immediately");
        alreadyOpen.Close();

        var presenter = new FlyoutPresenter();
        var flyoutBody = new FrameworkElement { Parent = presenter };
        var style = new Style(typeof(FlyoutPresenter));
        var flyout = new Flyout { Content = flyoutBody, Target = source, FlyoutPresenterStyle = style };
        ThemeResources.BindFlyoutTheme(flyout);
        flyout.Open();
        Check(flyoutBody.RequestedTheme == ElementTheme.Dark && presenter.RequestedTheme == ElementTheme.Dark
            && flyout.FlyoutPresenterStyle?.BasedOn == style, "flyout body and presenter themed without losing original style");
        source.Change(ElementTheme.Light);
        Check(flyoutBody.RequestedTheme == ElementTheme.Light && presenter.RequestedTheme == ElementTheme.Light,
            "open flyout presenter and body update live");
        flyout.Close();
        Check(source.Subscribers == 0, "flyout Closed unsubscribes");
        var menuPresenter = new MenuFlyoutPresenter();
        var menu = new MenuFlyout { XamlRoot = owner };
        menu.Items.Add(new FrameworkElement { Parent = menuPresenter });
        ThemeResources.BindFlyoutTheme(menu);
        menu.Open();
        source.Change(ElementTheme.Dark);
        Check(menuPresenter.RequestedTheme == ElementTheme.Dark && menu.MenuFlyoutPresenterStyle?.TargetType == typeof(MenuFlyoutPresenter),
            "MenuFlyout chrome updates using XamlRoot fallback");
        menu.Close();
        Check(source.Subscribers == 0, "menu Closed unsubscribes");

        var tooltip = ThemeResources.BindToolTipTheme(new ToolTip(), source);
        Check(tooltip.RequestedTheme == ElementTheme.Dark && source.Subscribers == 0, "custom tooltip themed before open");
        tooltip.Open();
        source.Change(ElementTheme.Light);
        Check(tooltip.RequestedTheme == ElementTheme.Light && source.Subscribers == 1, "custom tooltip follows owner live");
        tooltip.Close();
        Check(source.Subscribers == 0, "custom tooltip Closed unsubscribes");

        var abandoned = AbandonedDialog(owner);
        for (var i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        Check(!abandoned.TryGetTarget(out _), "failed/unclosed dialog is not retained by the root event");
        source.Change(ElementTheme.Light);
        Check(source.Subscribers == 0, "dead weak subscription removes itself on the next owner change");
        Console.WriteLine($"PASS {_checks} production dialog/popup/flyout theme lifecycle checks.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<ContentDialog> AbandonedDialog(XamlRoot owner)
    {
        var dialog = ThemeResources.CreateDialog(owner);
        dialog.Open(); // Models template attachment followed by a failed ShowAsync without Closed.
        return new(dialog);
    }
}
