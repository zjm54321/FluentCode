// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentCode.Services.NativeUi;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace FluentCode.Pages.OpenCode;

internal sealed partial class NativeUiRenderer
{
    private Flyout? _confirmation;
    private Brush ComponentBrush(string token, bool background = false) => NativeUiTheme.Brush(token, background, _root.ActualTheme);
    /// <summary>The brush of a role of <see cref="NativeUiTokens"/> in the card's theme; a card's own colour tokens go through ComponentBrush.</summary>
    private Brush RoleBrush(string resource) => NativeUiTheme.Role(resource, _root.ActualTheme);
    /// <summary>
    /// Whether the visual with this key is a key of a keypad. Its container is the nearest visual whose key begins
    /// its own (a container names its children's paths after itself) and already holds this pass's model when a
    /// child is applied; what a keypad is, the model alone says (<see cref="NativeUiTokens.Keypad"/>).
    /// </summary>
    private bool InKeypad(string key)
    {
        for (var cut = key.LastIndexOf('/'); cut > 0; cut = key.LastIndexOf('/', cut - 1))
            if (_visuals.TryGetValue(key[..cut], out var above)) return NativeUiTokens.Keypad(above.Model);
        return false;
    }
    // The high contrast scheme in use, or empty. Read on demand, no event is subscribed: turning high contrast on
    // does not raise ActualThemeChanged (microsoft/microsoft-ui-xaml, tag winui3/release/2.6.5,
    // src/dxaml/xcp/core/core/elements/framework.cpp, RaiseActiveThemeChangedEventIfChanging), so a component that
    // remembers theme colours compares this on each update.
    private Windows.UI.ViewManagement.AccessibilitySettings? _contrastProbe;
    private string ContrastScheme()
    {
        try { _contrastProbe ??= new(); return _contrastProbe.HighContrast ? _contrastProbe.HighContrastScheme ?? "on" : ""; }
        catch { return ""; }
    }
    private static object? P(NativeUiElement node, string key) => NativeUiTheme.Prop(node, key);
    private static string S(NativeUiElement node, string key) => NativeUiTheme.String(node, key);
    private static double N(NativeUiElement node, string key, double fallback = 0) => NativeUiComponentTheme.Number(node, key, fallback);
    private static bool B(NativeUiElement node, string key) => NativeUiTheme.Flag(node, key);
    // The host belongs to the component's Visual. Reusing it avoids moving realized
    // controls into a new parent during native template/layout-triggered refreshes.
    private void Slot(StackPanel panel, object? value, string path, int depth)
        => Sync(panel, Children(value, path, depth + 1).Cast<UIElement>().ToArray());
    private Visual CreateComponent(string type, string key, int depth)
    {
        var specialized = CreateData(type, key, depth) ?? CreateControls(type, key, depth) ?? CreateContent(type, key, depth) ?? CreateDrawing(type, key, depth);
        if (specialized is not null) return specialized;
        switch (type)
        {
            case "Popover":
                var triggerContent = new StackPanel { Spacing = NativeUiTheme.Gap(2) }; var popoverContent = new StackPanel { Spacing = NativeUiTheme.Gap(2) };
                var trigger = new Button { Content = triggerContent }; NativeUiTheme.TextButton(trigger); var flyout = new Flyout { Content = popoverContent }; var popover = new Visual(trigger); trigger.Flyout = flyout;
                NativeUiAirspace.Track(flyout); popover.Cleanup = flyout.Hide;
                popover.Apply = node => { Slot(triggerContent, P(node, "trigger"), key + "/trigger", depth); Slot(popoverContent, P(node, "content"), key + "/content", depth); }; return popover;
            default: return new(NativeUiTheme.Notice("未支持", type));
        }
    }
    private async Task<NativeUiHostResult> ConfirmUrlAsync(string url)
    {
        if (NativeUiSafety.UrlRefusal(url) is { } refusal) return new(false, refusal);
        if (_root.XamlRoot is null) return new(false, "卡片当前不可见");
        var completion = new TaskCompletionSource<bool>();
        var content = new StackPanel { Spacing = NativeUiTheme.Gap(3), MaxWidth = 480 };
        content.Children.Add(NativeUiComponentTheme.Text("是否在浏览器中打开此链接？"));
        content.Children.Add(new ScrollViewer { Content = NativeUiComponentTheme.Text(url), MaxHeight = 240, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = NativeUiTheme.Gap(2) }; var open = new Button { Content = "确认打开" }; var cancel = new Button { Content = "取消" };
        buttons.Children.Add(open); buttons.Children.Add(cancel); content.Children.Add(buttons);
        var flyout = new Flyout { Content = content }; NativeUiAirspace.Track(flyout);
        open.Click += (_, _) => { completion.TrySetResult(true); flyout.Hide(); };
        cancel.Click += (_, _) => flyout.Hide(); flyout.Closed += (_, _) => completion.TrySetResult(false);
        _confirmation?.Hide(); _confirmation = flyout; flyout.ShowAt(_root);
        if (!await completion.Task) return new(false, "已取消打开链接");
        try { return await Launcher.LaunchUriAsync(new Uri(url)) ? new(true, "已在浏览器中打开") : new(false, "系统未能打开此链接"); }
        catch (Exception error) { return new(false, "无法打开链接：" + error.Message); }
    }
    private Task OpenAsync(string url) => _runtime.ExecuteAsync(new(new NativeUiActionStep[] { new("open_url", Url: url) }));
}
