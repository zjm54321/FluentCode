using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode.Pages;

public sealed partial class OpenCodePage
{
    private bool _commandPalettePending;

    internal async Task OpenCommandPaletteAsync()
    {
        if (_commandPalettePending || XamlRoot is not { } root || _homeDialog is not null || HasPendingNativeAction()) return;
        _commandPalettePending = true; // Includes secondary dialogs; repeated global gestures are ignored.
        try
        {
            var source = _source;
            var generation = _pageGeneration;
            var sessionGeneration = _sessionGeneration;
            var selectedTab = SessionTabs.SelectedItem;
            var chosen = await OpenCodeCommandPaletteDialog.ShowAsync(root, CreateCommandPaletteCatalog());
            if (chosen is null) return;
            // The native ShowAsync has completed (including its closing animation) before any Invoke.
            var contextual = chosen.Id.StartsWith("session.", StringComparison.Ordinal)
                && chosen.Id is not ("session.new" or "session.home")
                || chosen.Id.StartsWith("composer.", StringComparison.Ordinal)
                || chosen.Id.StartsWith("view.", StringComparison.Ordinal)
                || chosen.Id.StartsWith("automation.", StringComparison.Ordinal);
            if (contextual && (!ReferenceEquals(source, _source) || generation != _pageGeneration
                || sessionGeneration != _sessionGeneration || !ReferenceEquals(selectedTab, SessionTabs.SelectedItem))) return;
            var current = CreateCommandPaletteCatalog().FirstOrDefault(item => item.Id == chosen.Id && item.Title == chosen.Title);
            if (current is not null) await current.Invoke();
        }
        catch (Exception)
        {
            // A different native dialog (e.g. Settings confirmation) can already own this XamlRoot.
            // Do not retry or execute a command when presentation/invocation did not complete.
            if (_pageActive) ShowMessage(InfoBarSeverity.Warning, "命令未完成", "请先关闭当前对话框，并检查连接或会话状态后重试。");
        }
        finally { _commandPalettePending = false; }
    }

    private IReadOnlyList<OpenCodeCommandPaletteItem> CreateCommandPaletteCatalog()
    {
        var tab = SessionTabs.SelectedItem is TabViewItem { Tag: string id } item
            && _sessionTabs.TryGetValue(id, out var entry) && ReferenceEquals(item, entry.Item) ? entry : null;
        var session = _pageActive && !_homeActive && !_newSessionDraftActive && !IsSettingsTabSelected && !IsAutomationsTabSelected
            && !_sessionMissing && tab is not null && tab.SessionId == _selectedSessionId && tab.SessionId == _activeTabSessionId;
        OpenCodeSessionInfo? info = null;
        if (session && TryGetSessionInfo(tab!.SessionId, out var known)) info = known;
        var snapshot = _composerController?.Snapshot;
        var composer = _pageActive && !IsSettingsTabSelected && !IsAutomationsTabSelected && !_homeActive && !_sessionMissing
            && snapshot is { IsActive: true } && (session || _newSessionDraftActive);
        var canEdit = composer && SessionControlCardCanEdit() && !HasPendingNativeAction() && !_blankPickerPending;
        var selectedModel = _newSessionDraftActive ? _blankPreferences?.Model : _agentSelector.CurrentModel;
        var models = _newSessionDraftActive ? _blankModels : _agentSelector.ModelChoices;
        var model = selectedModel is null ? null
            : models.FirstOrDefault(m => m.Id == selectedModel.Id && m.ProviderId == selectedModel.ProviderId);
        var userMessages = session ? CommandPaletteForkMessages() : Array.Empty<OpenCodeMessage>();
        var fork = session && info?.ParentId is null && info is not null && SourceReady && !_sessionForkPending
            && !IsChildComposerSession && !HasPendingNativeAction()
            && ProjectMessageHistory(MergeMessageHistory()).Count > 0;
        var c = new OpenCodeCommandPaletteContext
        {
            SourceReady = _pageActive && SourceReady,
            Session = session, Root = info is { ParentId: null }, Pinned = tab is not null && IsSessionPinned(tab.SessionId),
            Archived = info?.IsArchived == true,
            ManageRoot = tab is not null && SessionTabRenameUnavailableReason(tab) is null,
            Fork = fork, HasUserMessages = userMessages.Length > 0,
            Stop = session && (IsChildComposerSession ? CanStopChildSession() : ShouldStopSelectedSession()),
            Composer = composer, ChooseModel = canEdit && !_shellComposer.Active,
            ChooseAgent = canEdit && !_shellComposer.Active,
            ChooseVariant = canEdit && !_shellComposer.Active && model?.Variants?.Count > 0,
            Shell = composer && !IsChildComposerSession && !HasPendingNativeAction()
                && !ComposerCoveredByOverlay && snapshot is { IsBusy: false } && !_isSending,
            ShellActive = _shellComposer.Active,
            Attach = composer && !_shellComposer.Active && !IsChildComposerSession && !_composerPickerPending
                && !HasPendingNativeAction() && !_isSending && snapshot is { IsBusy: false, IsProtected: false },
            Sidebar = !_sidebarLayout.IsWide && SessionInsightsButton.IsEnabled,
            SidebarOpen = _sidebarLayout.RightOpen,
            Insights = session && TryCaptureInsightsBinding(out _),
            Pty = _persistentPtyInventoryView.Button.Visibility == Visibility.Visible && _persistentPtyInventoryView.Button.IsEnabled,
            Browser = _browserPanelWorkspace is not null,
            Connection = _pageActive && !IsSettingsTabSelected,
            TabCount = SessionTabs.TabItems.Count, SessionTabCount = _sessionTabs.Count,
            ClosableTab = SessionTabs.SelectedItem is TabViewItem { IsClosable: true } closable && !ReferenceEquals(closable, HomeTab),
            SessionTitle = info?.Title ?? tab?.LastTitle,
            ModelDetail = model?.Name ?? selectedModel?.Id,
            AgentDetail = _newSessionDraftActive ? _blankPreferences?.Agent : _agentSelector.CurrentAgentDisplay,
        };
        var handlers = new Dictionary<string, Func<Task>>(StringComparer.Ordinal);
        void Action(string command, Action action) => handlers.Add(command, () => { action(); return Task.CompletedTask; });
        Action("session.new", () => { RevealSessionSurface(); OpenNewSessionTab(); });
        Action("session.home", OpenCommandPaletteHome);
        Action("session.locate", () =>
        {
            if (tab is null) return;
            var archived = info?.IsArchived == true;
            LocateSessionInPane();
            if (_homeActive) _homeView.LocateSession(tab.SessionId, archived);
        });
        handlers.Add("session.pin", () => tab is null ? Task.CompletedTask : TogglePinSessionAsync(tab.SessionId));
        Action("session.rename", () => { if (tab is not null) RequestSessionTabRename(tab); });
        handlers.Add("session.fork", () => ForkCurrentSessionAsync());
        handlers.Add("session.fork-message", ForkFromPaletteMessageAsync);
        Action("session.archive", () => { if (tab is not null) RequestSessionTabArchive(tab); });
        Action("session.copy-id", () => { if (tab is not null) OpenCodeLinkChipView.Copy(tab.SessionId); });
        Action("session.copy-link", () =>
        {
            if (tab is not null && OpenCodeSessionLink.Write(tab.SessionId) is { } link) OpenCodeLinkChipView.Copy(link);
        });
        handlers.Add("session.delete", () => DeleteSessionFromPaletteAsync(tab));
        handlers.Add("session.export-markdown", () => tab is null ? Task.CompletedTask : ExportSessionAsync(tab, markdown: true));
        handlers.Add("session.export-json", () => tab is null ? Task.CompletedTask : ExportSessionAsync(tab, markdown: false));
        handlers.Add("session.stop", () => InterruptSelectedSessionAsync(childStop: IsChildComposerSession));
        Action("tab.next", () => CycleCommandPaletteTab(1, fromPalette: true));
        Action("tab.previous", () => CycleCommandPaletteTab(-1, fromPalette: true));
        Action("tab.close", () => CloseCommandPaletteTab(fromPalette: true));
        Action("tab.close-others", () => { if (tab is not null) CloseOtherSessionTabs(tab.SessionId); });
        Action("composer.focus", () => { if (_shellComposer.Active) ShellComposer.Focus(FocusState.Programmatic); else Composer.Focus(FocusState.Programmatic); });
        Action("composer.model", () => ComposerModelButton_Click(BlankModelButton, new RoutedEventArgs()));
        Action("composer.variant", () => ComposerEffortButton_Click(BlankStrengthButton, new RoutedEventArgs()));
        Action("composer.agent", () => ComposerAgentButton_Click(BlankAgentButton, new RoutedEventArgs()));
        Action("composer.shell", () => { if (_shellComposer.Active) ExitShellComposer(focus: true); else EnterShellComposer(); });
        handlers.Add("composer.attach", () => _composerController is { } controller
            ? PickComposerFilesAsync(controller.Snapshot.Token) : Task.CompletedTask);
        Action("view.sidebar", () => SessionInsightsButton_Click(SessionInsightsButton, new RoutedEventArgs()));
        Action("view.pty", () => _persistentPtyInventoryView.ToggleOverlay());
        Action("view.browser", ToggleCommandPaletteBrowser);
        Action("view.connection", () =>
        {
            if (_homeActive || _newSessionDraftActive) ConnectionFlyout.ShowAt(ConnectionStatusButton);
            else OpenRightPanelConnectionDetails();
        });
        Action("view.insights", () =>
        {
            OpenContextDetails();
            OpenBillionSettingsPane(); // Makes the same usage/context surface visible on narrow layouts.
        });
        Action("automation.open", ShowAutomationsTab);
        handlers.Add("automation.create", async () =>
        {
            var sessionId = session ? tab?.SessionId : null;
            var directory = session ? _messageBinding?.Directory : _newSessionDraftActive ? _blankPreferences?.Directory : _homeView.SelectedProject?.Directory ?? _homeDefaultDirectory;
            ShowAutomationsTab();
            await CreateAutomationAsync(sessionId, directory);
        });
        Action("app.settings", () => ((Application.Current as App)?.OpenCodeOwnerWindow as MainWindow)?.OpenSettingsPage());
        handlers.Add("app.refresh", RefreshSessionsAsync);
        return OpenCodeCommandPalette.CreateCatalog(c, handlers);
    }

    private void OpenCommandPaletteHome()
    {
        RevealSessionSurface();
        ShowHomePage();
        if (_homeActive) DispatcherQueue.TryEnqueue(() => { if (_homeActive && !IsSettingsTabSelected) _homeView.FocusSearch(); });
    }

    internal void CycleCommandPaletteTab(int direction, bool fromPalette = false)
    {
        if (!_pageActive || _commandPalettePending && !fromPalette || SessionTabs.TabItems.Count < 2) return;
        var index = OpenCodeCommandPalette.CycleIndex(SessionTabs.TabItems.Count,
            SessionTabs.TabItems.IndexOf(SessionTabs.SelectedItem), direction);
        SessionTabs.SelectedItem = SessionTabs.TabItems[index]; // Existing selection reconciliation owns all navigation guards.
    }

    internal void CloseCommandPaletteTab(bool fromPalette = false)
    {
        if (!_pageActive || _commandPalettePending && !fromPalette
            || SessionTabs.SelectedItem is not TabViewItem tab || !tab.IsClosable || ReferenceEquals(tab, HomeTab)) return;
        if (ReferenceEquals(tab, _settingsTab)) CloseSettingsTab();
        else if (ReferenceEquals(tab, _automationsTab)) CloseAutomationsTab();
        else if (TryGetRetiredDraftTab(tab, out _)) CloseRetiredDraftTab(tab);
        else if (TryGetBlankTab(tab, out _)) CloseNewSessionTab(tab);
        else if (tab.Tag is string id && _sessionTabs.TryGetValue(id, out var entry) && ReferenceEquals(entry.Item, tab))
            CloseSessionTabActor(entry);
    }

    private Task DeleteSessionFromPaletteAsync(SessionTabEntry? tab)
    {
        if (tab is null || SessionTabRenameUnavailableReason(tab) is not null || !TryGetSessionInfo(tab.SessionId, out var info))
            return Task.CompletedTask;
        return RunHomeSessionActionAsync(_homeRevision, new(new(_homeRuntimeSource, info.Location!.Directory!), info),
            OpenCodeHomeSessionAction.Delete, tab); // Existing confirmation + coordinator; never a direct DELETE.
    }

    private OpenCodeMessage[] CommandPaletteForkMessages()
        => ProjectMessageHistory(MergeMessageHistory())
            .Where(m => OpenCodeConversationView.IsUserBubble(m) && OpenCodeConversationView.IsForkMessageId(m.Id))
            .Reverse().ToArray();

    private async Task ForkFromPaletteMessageAsync()
    {
        if (_selectedSessionId is not { } session || XamlRoot is not { } root) return;
        var generation = _sessionGeneration;
        var messages = CommandPaletteForkMessages();
        var rows = messages.Select(m => new OpenCodeCommandPaletteItem(m.Id!, MessagePreview(m.Text), "会话", "\uE8A7",
            new[] { m.Id! }, () => Task.CompletedTask, Detail: m.Id)).ToArray();
        if (rows.Length == 0) return;
        var chosen = await OpenCodeCommandPaletteDialog.ShowAsync(root, rows, "从指定消息分叉");
        if (chosen is null || _selectedSessionId != session || _sessionGeneration != generation) return;
        var message = CommandPaletteForkMessages().FirstOrDefault(m => m.Id == chosen.Id);
        if (message is not null) await ForkCurrentSessionAsync(beforeMessageId: message.Id, seedDraftText: message.Text);
    }

    private static string MessagePreview(string? text)
    {
        var preview = string.Join(" ", (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return preview.Length == 0 ? "（仅附件消息）" : preview.Length > 100 ? preview[..100] + "…" : preview;
    }

    private void ToggleCommandPaletteBrowser()
    {
        RefreshBrowserPanel();
        if (_browserPanelWorkspace is not { } workspace) return;
        if (BrowserPanelGroups().All(group => group.Workspace.Pages.Count == 0)) OpenBrowserPanelPage();
        else { _browserPanelStates[workspace].Toggle(); RenderBrowserPanel(); }
    }
}
