using System;
using FluentCode.Models;
using FluentCode.Pages.OpenCode;

internal static class ChromePresentationTests
{
    internal static int Run(Func<string, string> read)
    {
        var checks = 0;
        void Check(bool condition, string name) { if (!condition) throw new Exception(name); checks++; }
        OpenCodeBrowserAddressPresentation Web(string url, string? title = null, string? error = null, OpenCodeConnectionKind? kind = OpenCodeConnectionKind.Wsl)
            => OpenCodeBrowserChromePresentation.Describe(url, title, null, error, kind);
        OpenCodeBrowserAddressPresentation File(string path) => OpenCodeBrowserChromePresentation.Describe("https://fluentcode-preview.invalid/x", "ignored", path, null, OpenCodeConnectionKind.Wsl);

        var local = Web("http://localhost:5173/", "WSL probe");
        Check(local is { Lead: "http://", Emphasis: "localhost:5173", Trail: "", Title: "WSL probe", OriginLabel: "WSL 网络", IsBlank: false }, "address shows the URL and keeps the title as secondary text");
        Check(local.ToolTip == "WSL probe\nhttp://localhost:5173/", "address tooltip keeps only the title and full URL");
        Check(Web("http://127.0.0.1:3000/a", kind: OpenCodeConnectionKind.Remote).OriginLabel == "远程服务器" && Web("http://[::1]:3000/", kind: null).OriginLabel == "远程服务器", "remote and legacy connections name the remote server");

        var https = Web("https://example.com/a/b?c=1#d", "Example");
        Check(https is { Lead: "https://", Emphasis: "example.com", Trail: "/a/b?c=1#d", OriginLabel: null, Glyph: "\uE72E" }, "public HTTPS page has a lock and no origin label");
        var http = Web("http://example.com/");
        Check(http is { Emphasis: "example.com", Trail: "", OriginLabel: null, Glyph: "\uE946" } && http.ToolTip == "http://example.com/", "plain HTTP keeps its glyph and full-URL tooltip");
        Check(Web("https://example.com@evil.test/x") is { Lead: "https://example.com@", Emphasis: "evil.test", Trail: "/x" }, "credentials never pass as the highlighted host");
        Check(Web("http://localhost:5173/", "localhost:5173").Title is null && Web("https://a.test/p", "https://a.test/p").Title is null && Web("https://a.test/p", "  ").Title is null, "title that only repeats the address is dropped");
        Check(Web("http://localhost:5173/", "stale", "CannotConnect") is { Title: "无法访问此页面", Emphasis: "localhost:5173", OriginLabel: "WSL 网络" }, "failed page keeps its address and origin");
        Check(Web("about:blank") is { IsBlank: true, OriginLabel: null, Lead: "", Emphasis: "", Trail: "", Title: null } && OpenCodeBrowserChromePresentation.Describe(null, null, null, null, null).IsBlank, "blank tab has no address to show");
        Check(Web("data:text/html,hi") is { Lead: "", Emphasis: "", Trail: "data:text/html,hi", OriginLabel: null }, "address without a host stays whole");

        Check(File("/tmp/opencode/brtest/index.html") is { Lead: "/tmp/opencode/brtest/", Emphasis: "index.html", Trail: "", Title: null, OriginLabel: "服务器文件", IsBlank: false }, "file preview shows the path and names the server");
        Check(File("C:\\src\\a.txt") is { Lead: "C:\\src\\", Emphasis: "a.txt" } && File("a.txt") is { Lead: "", Emphasis: "a.txt" }, "file name splits on either separator");
        Check(File("/tmp/a.txt").ToolTip == "/tmp/a.txt", "file tooltip keeps only the full path");

        var path = OpenCodeBrowserChromePresentation.FitAddress(100, 300, 80, 0, 0);
        Check(path.Emphasis == 80 && path.Lead == 20, "long path trims its folders before the file name");
        var url = OpenCodeBrowserChromePresentation.FitAddress(100, 40, 80, 200, 0);
        Check(url.Emphasis == 80 && url.Lead == 20 && url.Trail == 0, "host outlives scheme and path");
        Check(OpenCodeBrowserChromePresentation.FitAddress(500, 40, 80, 100, 200).Side == 200, "title shows in full when it fits");
        Check(OpenCodeBrowserChromePresentation.FitAddress(320, 40, 80, 100, 200).Side == 84, "title trims to the room the address leaves");
        Check(OpenCodeBrowserChromePresentation.FitAddress(240, 40, 80, 100, 200).Side == 0, "title gives way to the address");
        Check(OpenCodeBrowserChromePresentation.FitAddress(-1, 40, 80, 100, 200) == default, "no room draws nothing");

        var overlay = read("Pages/OpenCode/OpenCodeBrowserOverlay.cs");
        var previewView = read("Pages/OpenCode/OpenCodeBrowserPreviewView.cs");
        var selection = read("Pages/OpenCode/OpenCodeBrowserSelection.cs");
        Check(overlay.Contains("OpenCodeBrowserChromePresentation.Describe(page.Url, page.Title") && overlay.Contains("_address.Text = _page?.PreviewPath ?? _page?.Url"), "STATIC chrome uses the tested address text; focus edits the full URL");
        Check(overlay.Contains("_back.Visibility = _forward.Visibility = _openExternal.Visibility = compact || preview ?"), "STATIC history and open-external are hidden on file previews");
        Check(overlay.Contains("_toolbar.Children.Add(_preview.Commands)") && !previewView.Contains("Height = new(48)"), "STATIC file preview commands share the one toolbar row");
        Check(overlay.Contains("OpenCodeToolBar.Create(height: 32, plateWidth: 36, gap: 2, glyph: 16)") && previewView.Contains("Width = 36, Height = 32") && previewView.Contains("MinHeight = 32"), "STATIC toolbar hit targets are at least 32px");
        Check(overlay.Contains("private readonly CommandBar _navigation = ToolBar(), _actions = ToolBar();")
            && overlay.Contains("foreach (var command in new[] { _back, _forward, _refresh }) _navigation.PrimaryCommands.Add(command);")
            && overlay.Contains("foreach (var command in new ICommandBarElement[] { _openExternal, more, _windowDivider, close }) _actions.PrimaryCommands.Add(command);")
            && overlay.Contains("_navigation.Margin = new(-4, 0, 2, 0)") && overlay.Contains("_actions.Margin = new(-2, 0, -4, 0);")
            && overlay.Contains("OpenCodeToolBar.Separator(plateHeight: 32, lineHeight: 20, side: 7)"),
            "STATIC toolbar commands are two stock CommandBars in today's order, with the plates and the 1x20 divider at the positions the separate buttons had");
        Check(overlay.Contains("more.Flyout = MoreMenu();")
            && read("Pages/OpenCode/OpenCodeToolBar.cs").Contains("<Visibility x:Key=\\\"AppBarButtonHasFlyoutChevronVisibility\\\">Collapsed</Visibility>"),
            "STATIC the more command opens its menu without the stock chevron over its icon, as the button it replaces had none");
        Check(overlay.Contains("bar.IsDynamicOverflowEnabled = false; bar.OverflowButtonVisibility = CommandBarOverflowButtonVisibility.Collapsed;"),
            "STATIC narrow toolbars keep one more menu: the stock overflow button is off because the existing rule already moves commands into it");
        Check(overlay.Contains("var shortcut = new KeyboardAccelerator { Key = key, Modifiers = modifiers, ScopeOwner = this };")
            && overlay.Contains("AddShortcut(VirtualKey.Left, VirtualKeyModifiers.Menu, page => page.PreviewPath is null && page.CanGoBack, page => page.GoBack());")
            && overlay.Contains("AddShortcut(VirtualKey.Right, VirtualKeyModifiers.Menu, page => page.PreviewPath is null && page.CanGoForward, page => page.GoForward());")
            && overlay.Contains("AddShortcut(VirtualKey.F5, VirtualKeyModifiers.None, _ => true, _ => Refresh(stopIfLoading: false));"),
            "STATIC back, forward and reload keys are scoped to the browser card and follow the same availability as their buttons");
        Check(overlay.Contains("\"后退\", () => _page?.GoBack(), \"Alt+向左键\")") && overlay.Contains("\"前进\", () => _page?.GoForward(), \"Alt+向右键\")")
            && overlay.Contains("ToolTipService.SetToolTip(button, name + \"（\" + shortcut + \"）\")")
            && overlay.Contains("ToolTipService.SetToolTip(_refresh, stopping ? refreshName : refreshName + \"（F5）\")")
            && overlay.Contains("_refresh.KeyboardAcceleratorTextOverride = stopping ? string.Empty : \"F5\";"),
            "STATIC tooltips show the key that really works; the stop state shows none because F5 loads again");
        foreach (var name in new[] { "\"页面地址\"", "\"后退\"", "\"前进\"", "\"刷新\"", "\"更多\"", "\"关闭浏览器浮窗\"", "\"在外部浏览器打开\"" }) Check(overlay.Contains(name), "STATIC toolbar keeps the Narrator name " + name);
        foreach (var name in new[] { "\"在编辑器中打开\"", "\"在文件资源管理器中显示\"", "\"自动换行\"", "\"渲染\"", "\"源码\"" }) Check(previewView.Contains(name), "STATIC preview commands keep the Narrator name " + name);
        Check(overlay.Contains("preview && _compactToolbar") && previewView.Contains("internal async Task OpenAsync(bool editor)"), "STATIC file commands stay reachable from the more menu on narrow toolbars");
        Check(previewView.Contains("OpenCodeCodePalette.BindSurface(surface)") && previewView.Contains("LineStackingStrategy.BlockLineHeight") && previewView.Contains("ScrollBarVisibility.Disabled"), "STATIC source view follows the code theme, keeps numbers aligned and can wrap");
        Check(!selection.Contains("\\uE7EF") && selection.Contains("\\uEF20"), "STATIC region tool uses the marquee icon");
        return checks;
    }
}
