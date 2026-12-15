using System;
using System.Collections.Generic;
using System.IO;
using FluentCode.Pages;
using FluentCode.Pages.OpenCode;

internal static class WindowAccessibilityTests
{
    internal static void Run()
    {
        var assertions = 0;
        void Check(bool value, string description)
        {
            assertions++;
            if (!value) throw new InvalidOperationException(description);
        }
        foreach (var (path, name) in new (string?, string)[]
        {
            (null, ""), ("", ""), ("  ", ""), ("/", ""), ("///", ""), (@"C:\", ""), ("C:", ""),
            (@"C:\work\FluentCode\", "FluentCode"), ("/mnt/c/work/FluentCode/", "FluentCode"),
            (@"\\server\share\project\", "project"), ("project", "project"), ("/work/name with spaces/", "name with spaces"),
        })
            Check(OpenCodeAccessibilityText.WorkspaceName(path) == name, "workspace: " + path);
        Check(OpenCodeAccessibilityText.FormatWindowTitle(null, "/work/project") == "FluentCode", "Home ignores stale directory");
        Check(OpenCodeAccessibilityText.FormatWindowTitle(" ", "/work/project") == "FluentCode", "blank title");
        Check(OpenCodeAccessibilityText.FormatWindowTitle("review", "/") == "FluentCode — review", "root");
        Check(OpenCodeAccessibilityText.FormatWindowTitle("review", null) == "FluentCode — review", "missing directory");
        Check(OpenCodeAccessibilityText.FormatWindowTitle("Project", "/work/project") == "FluentCode — Project", "duplicate name");
        Check(OpenCodeAccessibilityText.FormatWindowTitle("review", @"C:\work\project\") == "FluentCode — review · project", "Windows title");

        // Actual page context getter, with tab/binding actors replaced by inert state.
        var page = new OpenCodePage { _activeTabSessionId = "ses_a" };
        page._sessionTitles["ses_a"] = "review";
        page.Directories["ses_a"] = "/work/project";
        Check(page.CurrentSessionWindowTitle == "FluentCode — review · project", "active session");
        page._messageBinding = new("/new/loaded");
        Check(page.CurrentSessionWindowTitle == "FluentCode — review · loaded", "loaded directory replaces catalog");
        page.BindingCurrent = false;
        Check(page.CurrentSessionWindowTitle == "FluentCode — review · project", "stale binding excluded");
        page._settingsSurfaceShown = true;
        Check(page.CurrentSessionWindowTitle == "FluentCode — 设置" && page.CurrentSessionWorkspaceDirectory is null, "Settings");
        page._settingsSurfaceShown = false; page._homeActive = true;
        Check(page.CurrentSessionWindowTitle == "FluentCode", "Home");
        page._homeActive = false; page._newSessionDraftActive = true;
        Check(page.CurrentSessionWindowTitle == "FluentCode", "blank new session");
        page._newSessionDraftActive = false; page._sessionMissing = true;
        Check(page.CurrentSessionWorkspaceDirectory is null, "missing session");
        page._sessionMissing = false; page._activeTabSessionId = "ses_b"; page._sessionTitles["ses_b"] = "other";
        page.Directories["ses_b"] = "/work/second";
        Check(page.CurrentSessionWindowTitle == "FluentCode — other · second", "tab switch");
        page._sessionTitles["ses_b"] = "renamed";
        Check(page.CurrentSessionWindowTitle == "FluentCode — renamed · second", "rename");

        var repo = Environment.GetEnvironmentVariable("FC_TABS_REPO")!;
        string Read(string path) => File.ReadAllText(Path.Combine(repo, "src/FluentCode", path));
        var window = Read("MainWindow.xaml.cs");
        Check(window.Contains("openCodePage.WindowContextChanged += RefreshSessionWindowTitle;")
            && window.Contains("openCodePage.WindowContextChanged -= RefreshSessionWindowTitle;")
            && window.Contains("_cachedOpenCodePage?.CurrentSessionWindowTitle"), "OS title event wiring and cleanup");
        var metadata = Read("Pages/OpenCodePage.RightPanelMetadata.cs");
        Check(metadata.Contains("WindowContextChanged?.Invoke();") && metadata.IndexOf("WindowContextChanged?.Invoke();", StringComparison.Ordinal)
            < metadata.IndexOf("if (_rightPanelMetadata is not", StringComparison.Ordinal), "directory-load notification independent of view");
        Check(Read("Pages/OpenCodePage.Tabs.cs").Contains("SessionTitleChanged?.Invoke(CurrentSessionTitle);"), "pure rename event contract");
        Console.WriteLine($"PASS window accessibility: {assertions} assertions; actual context getter and formatter, inert tab/binding state.");
    }
}

namespace FluentCode.Pages
{
    public sealed partial class OpenCodePage
    {
        internal bool _settingsSurfaceShown, _homeActive, _newSessionDraftActive, _sessionMissing;
        internal string? _activeTabSessionId;
        internal readonly Dictionary<string, string> _sessionTitles = new();
        internal readonly Dictionary<string, string> Directories = new();
        internal sealed record Binding(string Directory);
        internal Binding? _messageBinding;
        internal bool BindingCurrent = true;
        internal string? CurrentSessionTitle => !_homeActive && !_newSessionDraftActive && _activeTabSessionId is { } id
            ? _sessionTitles.GetValueOrDefault(id, id) : null;
        private bool IsSameMessageBinding(string id, string? directory) => BindingCurrent && directory is not null;
        private string? KnownSessionDirectory(string id) => Directories.GetValueOrDefault(id);
        internal void NotifyForTest() => WindowContextChanged?.Invoke();
    }
}
