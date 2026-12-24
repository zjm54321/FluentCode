using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentCode.Pages.OpenCode;

internal static class CommandPaletteTests
{
    private static int _assertions;
    private static readonly string[] Ids =
    {
        "session.new", "session.home", "session.locate", "session.pin", "session.rename", "session.fork",
        "session.fork-message", "session.archive", "session.copy-id", "session.copy-link", "session.export-markdown", "session.export-json", "session.delete", "session.stop",
        "tab.next", "tab.previous", "tab.close", "tab.close-others", "composer.focus", "composer.model", "composer.variant",
        "composer.agent", "composer.shell", "composer.attach", "view.sidebar", "view.pty", "view.browser",
        "view.connection", "view.insights", "automation.open", "automation.create", "app.settings", "app.refresh",
    };
    private static readonly OpenCodeCommandPaletteContext Root = new()
    {
        SourceReady = true, Session = true, Root = true, ManageRoot = true, Fork = true, HasUserMessages = true,
        Composer = true, ChooseModel = true, ChooseAgent = true, ChooseVariant = true, Shell = true, Attach = true,
        Sidebar = true, Insights = true, Pty = true, Browser = true, Connection = true, TabCount = 4,
        SessionTabCount = 2, ClosableTab = true, SessionTitle = "修复登录流程", ModelDetail = "GPT Sol", AgentDetail = "Build",
    };
    private static void Check(bool value, string label)
    {
        _assertions++;
        if (!value) throw new InvalidOperationException("Command palette: " + label);
    }
    private static IReadOnlyList<OpenCodeCommandPaletteItem> Catalog(OpenCodeCommandPaletteContext context,
        Action<string>? invoked = null)
        => OpenCodeCommandPalette.CreateCatalog(context, Ids.ToDictionary(id => id,
            id => (Func<Task>)(() => { invoked?.Invoke(id); return Task.CompletedTask; })));
    private static bool Has(IReadOnlyList<OpenCodeCommandPaletteItem> items, string id) => items.Any(item => item.Id == id);

    internal static void Run()
    {
        Filtering();
        ContextsAndExecution();
        Cycling();
        Wiring();
        Console.WriteLine($"PASS: 4 command-palette scenario groups, {_assertions} assertions; pure catalog/ranking/execution and source wiring.");
    }

    private static void Filtering()
    {
        var items = Catalog(Root);
        Check(OpenCodeCommandPalette.FilterAndRank(items, null).Select(i => i.Id).SequenceEqual(items.Select(i => i.Id)), "empty category/priority order");
        Check(OpenCodeCommandPalette.FilterAndRank(items, " \t ").Count == items.Count, "whitespace");
        foreach (var (query, id) in new[] { ("固定", "session.pin"), ("重命名", "session.rename"), ("分叉", "session.fork"),
            ("FORK", "session.fork-message"), ("pin", "session.pin"), ("tab", "tab.next"), ("model", "composer.model"),
            ("模型", "composer.model"), ("mcp", "view.connection"), ("pty", "view.pty"), ("browser", "view.browser"),
            ("settings", "app.settings"), ("归档", "session.archive"), ("GPT Sol", "composer.model"),
            ("自动化", "automation.open"), ("AUTOMATIONS", "automation.open"), ("新建自动化", "automation.create") })
            Check(Has(OpenCodeCommandPalette.FilterAndRank(items, query), id), "alias/title/detail " + query);
        Check(OpenCodeCommandPalette.FilterAndRank(items, "fork 消息").Single().Id == "session.fork-message", "multi-token across fields");
        Check(OpenCodeCommandPalette.FilterAndRank(items, "zzzzzzzzz").Count == 0, "no match");
        Check(OpenCodeCommandPalette.FilterAndRank(items, "frk").Any(i => i.Id == "session.fork"), "fuzzy subsequence");
        OpenCodeCommandPaletteItem Item(string id, string title) => new(id, title, "应用", "\uE713",
            Array.Empty<string>(), () => Task.CompletedTask);
        var ranked = OpenCodeCommandPalette.FilterAndRank(new[] { Item("substring", "unmodel"), Item("fuzzy", "m-o-d-e-l"),
            Item("boundary", "switch model"), Item("prefix", "model picker") }, "model");
        Check(ranked.Select(i => i.Id).SequenceEqual(new[] { "prefix", "boundary", "substring", "fuzzy" }), "prefix > boundary > substring > fuzzy");
        Check(OpenCodeCommandPalette.FilterAndRank(new[] { Item("a", "settings one"), Item("b", "settings two") }, "settings")
            .Select(i => i.Id).SequenceEqual(new[] { "a", "b" }), "stable ties");
        var scrambled = new[] { items.Last(), items.First(), items.First(i => i.Category == "标签") };
        Check(OpenCodeCommandPalette.FilterAndRank(scrambled, "").Select(i => i.Category)
            .SequenceEqual(new[] { "会话", "标签", "应用" }), "category order independent of input");
    }

    private static void ContextsAndExecution()
    {
        var root = Catalog(Root);
        foreach (var id in Ids.Where(id => id != "session.stop")) Check(Has(root, id), "root action " + id);
        Check(!Has(root, "session.stop"), "idle has no stop");
        Check(root.Single(i => i.Id == "session.pin").Title == "固定当前会话", "pin label");
        var archived = Catalog(Root with { Archived = true, Pinned = true });
        Check(archived.Single(i => i.Id == "session.pin").Title == "取消固定当前会话", "unpin label");
        Check(archived.Single(i => i.Id == "session.archive").Title == "取消归档当前会话", "unarchive label");
        foreach (var id in new[] { "session.rename", "session.delete", "session.fork" })
            Check(Has(archived, id), "archived real root capability " + id);
        var blocked = Catalog(Root with { ManageRoot = false, Fork = false, ChooseModel = false, ChooseAgent = false, ChooseVariant = false });
        foreach (var id in new[] { "session.rename", "session.archive", "session.delete", "session.fork", "session.fork-message",
            "composer.model", "composer.agent", "composer.variant" }) Check(!Has(blocked, id), "unavailable handler " + id);
        Check(Has(blocked, "session.pin"), "local pin independent of server mutation protection");
        var child = Catalog(Root with { Root = false, Shell = false, Attach = false, Stop = true });
        foreach (var id in new[] { "session.pin", "session.rename", "session.archive", "session.delete", "session.fork",
            "session.fork-message", "composer.shell", "composer.attach" }) Check(!Has(child, id), "child gating " + id);
        Check(Has(child, "session.copy-id") && Has(child, "session.stop"), "child copy and own stop");
        Check(!Has(Catalog(Root with { HasUserMessages = false }), "session.fork-message"), "no loaded user messages");
        Check(!Has(Catalog(Root with { Fork = false }), "session.fork"), "empty history cannot fork");
        Check(Has(Catalog(Root with { Stop = true }), "session.stop"), "busy stop");
        var home = Catalog(new() { SourceReady = true, TabCount = 3, Connection = true });
        foreach (var id in new[] { "session.new", "session.home", "tab.next", "tab.previous", "app.settings", "app.refresh", "view.connection" })
            Check(Has(home, id), "home action " + id);
        Check(home.Count == 9 && Has(home, "automation.open") && Has(home, "automation.create") && !Has(home, "tab.close"), "Home not closable / automation entries available");
        var blank = Catalog(new() { SourceReady = true, Composer = true, ChooseModel = true, ChooseAgent = true,
            ChooseVariant = true, Shell = true, Attach = true, ClosableTab = true, TabCount = 2 });
        foreach (var id in new[] { "composer.focus", "composer.model", "composer.agent", "composer.variant", "composer.shell", "composer.attach", "tab.close" })
            Check(Has(blank, id), "blank action " + id);
        Check(!Has(blank, "session.pin") && !Has(blank, "session.fork"), "blank has no server session actions");
        Check(Catalog(new()).Select(i => i.Id).SequenceEqual(new[] { "session.home", "app.settings" }), "disconnected default");
        Check(!Has(Catalog(Root with { SessionTabCount = 1 }), "tab.close-others"), "single session no close others");
        Check(Catalog(Root with { ShellActive = true }).Single(i => i.Id == "composer.shell").Title == "切换到普通输入模式", "shell label");
        Check(Catalog(Root with { SidebarOpen = true }).Single(i => i.Id == "view.sidebar").Title == "隐藏右侧信息栏", "sidebar label");
        var calls = new List<string>();
        var all = Catalog(Root with { Stop = true }, calls.Add);
        Check(all.Count == 33 && all.Select(i => i.Id).Distinct().Count() == 33, "complete unique real catalog");
        Check(Has(child, "session.export-markdown") && Has(child, "session.export-json"), "child session export entries");
        Check(!Has(home, "session.export-markdown") && !Has(blank, "session.export-json"), "export only for a session tab");
        Check(!Has(Catalog(Root with { SourceReady = false }), "session.export-json"), "export requires ready source");
        foreach (var command in all) command.Invoke().GetAwaiter().GetResult();
        Check(calls.SequenceEqual(Ids), "every included action executes its own handler exactly once");
        Check(OpenCodeCommandPalette.CreateCatalog(Root, new Dictionary<string, Func<Task>>()).Count == 0, "no invented fallback handlers");
        foreach (var excluded in new[] { "worktree", "branch", "review", "transcript-search", "project-tree",
            "provider", "lsp", "plugin", "skill", "updater", "zoom", "voice", "compact" })
            Check(!all.Any(item => item.Id.Contains(excluded, StringComparison.OrdinalIgnoreCase)), "excluded/unwired command " + excluded);
    }

    private static void Cycling()
    {
        Check(OpenCodeCommandPalette.CycleIndex(4, 3, 1) == 0, "next wraps through Home");
        Check(OpenCodeCommandPalette.CycleIndex(4, 0, -1) == 3, "previous wraps through final tab");
        Check(OpenCodeCommandPalette.CycleIndex(4, 1, 1) == 2, "strip order next");
        Check(OpenCodeCommandPalette.CycleIndex(4, 2, -1) == 1, "strip order previous");
        Check(OpenCodeCommandPalette.CycleIndex(0, -1, 1) == -1, "empty");
        Check(OpenCodeCommandPalette.CycleIndex(1, 0, -1) == 0, "single");
        Check(OpenCodeCommandPalette.CycleIndex(4, -1, 1) == 0, "unselected next");
        Check(OpenCodeCommandPalette.CycleIndex(4, -1, -1) == 3, "unselected previous");
    }

    private static void Wiring()
    {
        var repo = Environment.GetEnvironmentVariable("FC_TABS_REPO") ?? throw new InvalidOperationException("FC_TABS_REPO required");
        string Read(string path) => File.ReadAllText(Path.Combine(repo, path));
        var window = Read("src/FluentCode/MainWindow.xaml.cs");
        var page = Read("src/FluentCode/Pages/OpenCodePage.CommandPalette.cs");
        var dialog = Read("src/FluentCode/Pages/OpenCode/OpenCodeCommandPaletteDialog.cs");
        var home = Read("src/FluentCode/Pages/OpenCode/OpenCodeHomeView.cs");
        Check(window.Contains("Key = Windows.System.VirtualKey.P") && window.Contains("VirtualKeyModifiers.Control | Windows.System.VirtualKeyModifiers.Shift")
            && window.Contains("RootElement.KeyboardAccelerators.Add(commandPaletteAccelerator)"), "global Ctrl+Shift+P");
        Check(window.Contains("_cachedOpenCodePage?.OpenCommandPaletteAsync()"), "cached page available on Settings/Welcome");
        Check(home.Contains("Key = VirtualKey.K, Modifiers = VirtualKeyModifiers.Control")
            && home.Contains("_search.Focus(FocusState.Programmatic); e.Handled = true;"), "Home Ctrl+K unchanged");
        Check(page.Contains("if (_commandPalettePending") && page.Contains("finally { _commandPalettePending = false; }"), "reentrancy settled");
        Check(dialog.Contains("dialog.Hide();") && !dialog.Contains(".Invoke(") && !dialog.Contains(".Invoke()"), "dialog closes without executing");
        Check(page.IndexOf("await OpenCodeCommandPaletteDialog.ShowAsync", StringComparison.Ordinal)
            < page.IndexOf("await current.Invoke()", StringComparison.Ordinal), "native close completes before invocation");
        Check(dialog.Contains("NativeUiAirspace.Begin(owner.Content)") && dialog.Contains("dialog.Opened +="), "airspace and initial search focus");
        Check(dialog.Contains("search.TextChanged") && dialog.Contains("list.SelectedIndex = list.Items.Count == 0 ? -1 : 0")
            && dialog.Contains("list.ScrollIntoView(selected)") && dialog.Contains("VirtualKey.Escape") && dialog.Contains("VirtualKey.Enter"), "keyboard/live filtering");
        foreach (var handler in new[] { "OpenNewSessionTab", "RequestSessionTabRename", "TogglePinSessionAsync", "ForkCurrentSessionAsync",
            "RequestSessionTabArchive", "OpenCodeLinkChipView.Copy", "OpenCodeSessionLink.Write", "InterruptSelectedSessionAsync",
            "CloseOtherSessionTabs", "ComposerModelButton_Click", "ComposerEffortButton_Click", "ComposerAgentButton_Click",
            "EnterShellComposer", "ExitShellComposer", "PickComposerFilesAsync", "SessionInsightsButton_Click",
            "ToggleOverlay", "OpenBrowserPanelPage", "OpenRightPanelConnectionDetails", "OpenContextDetails", "OpenSettingsPage", "RefreshSessionsAsync" })
            Check(page.Contains(handler), "real production handler " + handler);
        Check(page.Contains("OpenCodeHomeSessionAction.Delete, tab") && !page.Contains("DeleteSessionGuardedAsync"), "deletion uses existing confirmed flow");
        Check(Read("src/FluentCode/Pages/OpenCodePage.HomeActions.cs").Contains("await ConfirmHomeSessionActionAsync(owner, action)"), "confirmation preserved");
        Check(page.Contains("beforeMessageId: message.Id, seedDraftText: message.Text") && page.Contains(".Reverse().ToArray()"), "loaded newest-first fork with seed");
        Check(page.Contains("SessionTabs.SelectedItem = SessionTabs.TabItems[index]"), "cycling uses actual strip and reconciliation");
        Check(window.Contains("VirtualKey.W") && window.Contains("CloseCommandPaletteTab()") && window.Contains("CycleCommandPaletteTab(-1)"), "displayed tab shortcuts registered");
        Check(!dialog.Contains("Colors.") && !dialog.Contains("FromArgb"), "theme-native colors");
        Check(!Read("src/FluentCode/Pages/OpenCode/OpenCodeCommandPalette.cs").Contains("Microsoft.UI"), "pure engine has zero WinUI dependencies");
        Check(page.Contains("Action(\"automation.open\", ShowHomeAutomations)") && page.Contains("await CreateAutomationAsync(sessionId, directory)")
            && !page.Contains("ShowAutomationsTab"),
            "automation Home in-place navigation and direct session-prefilled create handlers");
        Check(home.Contains("OpenCodeHomeAutomationsChip") && home.Contains("OpenCodeHomeAutomations"), "wide and narrow home automation entrances");
    }
}
