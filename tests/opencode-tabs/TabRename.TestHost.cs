// Native controls, catalog projection and unrelated page actors are inert boundaries.
// HomeActions, TabRename, tab menu/header publication and coordinator/gate/client execute production source.
#pragma warning disable CS0067, CS0649, CS0414
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;
using FluentCode.Services.Configuration;

namespace Microsoft.UI.Xaml
{
    public class XamlRoot { public object? Content { get; set; } }
    public enum FocusState { Programmatic }
    public enum TextWrapping { Wrap }
    public enum Visibility { Visible, Collapsed }
    public class FrameworkElement
    {
        public XamlRoot? XamlRoot { get; set; }
        public Visibility Visibility { get; set; }
        internal string? AutomationName, HelpText, ItemStatus, ToolTip;
    }
}
namespace FluentCode.Services.Appearance
{
    // Only dialog creation is inert here; lifecycle/theme behavior executes in the presentation runner.
    internal static class ThemeResources
    {
        internal static Microsoft.UI.Xaml.Controls.ContentDialog CreateDialog(Microsoft.UI.Xaml.XamlRoot? owner)
            => new() { XamlRoot = owner };
    }
}
namespace Microsoft.UI.Xaml.Input
{
    public class KeyRoutedEventArgs { public Windows.System.VirtualKey Key; public bool Handled; }
    public static class FocusManager
    {
        public static object? Focused;
        public static object? GetFocusedElement(Microsoft.UI.Xaml.XamlRoot root) => Focused;
    }
}
namespace Windows.System { public enum VirtualKey { F2, Enter } }
namespace Microsoft.UI.Xaml.Controls
{
    using Microsoft.UI.Xaml;
    using Microsoft.UI.Xaml.Input;
    public enum ContentDialogButton { None, Primary }
    public enum ContentDialogResult { None, Primary }
    public enum InfoBarSeverity { Success, Warning, Informational }
    public class TextBlock : FrameworkElement { public string Text { get; set; } = ""; public TextWrapping TextWrapping; }
    public class TextBox : FrameworkElement
    {
        private string _text = "";
        public string Text { get => _text; set { _text = value; TextChanged?.Invoke(this, EventArgs.Empty); } }
        public bool AcceptsReturn, SelectedAll, Focused;
        public event EventHandler? TextChanged;
        public bool Focus(FocusState state) { Focused = true; return true; }
        public void SelectAll() => SelectedAll = true;
    }
    public class StackPanel { public double Spacing; public List<object> Children { get; } = new(); }
    public class ContentDialog
    {
        public static Func<ContentDialog, Task<ContentDialogResult>>? Respond;
        public XamlRoot? XamlRoot;
        public string? Title, PrimaryButtonText, CloseButtonText;
        public object? Content, Style;
        public bool IsPrimaryButtonEnabled;
        public ContentDialogButton DefaultButton;
        public event EventHandler? Opened;
        public Task<ContentDialogResult> ShowAsync() { Opened?.Invoke(this, EventArgs.Empty); return Respond!(this); }
    }
    public class TabViewItem : FrameworkElement
    {
        public object? Tag;
        public delegate void KeyEventHandler(object sender, KeyRoutedEventArgs args);
        public event KeyEventHandler? KeyDown;
        internal KeyRoutedEventArgs Press(Windows.System.VirtualKey key)
        {
            var args = new KeyRoutedEventArgs { Key = key };
            KeyDown?.Invoke(this, args);
            return args;
        }
    }
    public static class ToolTipService
    {
        public static void SetToolTip(FrameworkElement element, string value) => element.ToolTip = value;
    }
}
namespace Microsoft.UI.Xaml.Controls.Primitives
{
    using FluentCode.Pages.OpenCode;
    public class FlyoutBase
    {
        internal Func<FlyoutBase, IReadOnlyList<OpenCodeContextCommand?>> Build = null!;
        internal IReadOnlyList<OpenCodeContextCommand?> Open() => Build(this);
    }
}
namespace Microsoft.UI.Xaml.Automation
{
    using Microsoft.UI.Xaml;
    public static class AutomationElementIdentifiers { public static object ItemStatusProperty = new(); }
    public static class AutomationProperties
    {
        public static void SetName(FrameworkElement element, string value) => element.AutomationName = value;
        public static void SetHelpText(FrameworkElement element, string value) => element.HelpText = value;
        public static string? GetItemStatus(FrameworkElement element) => element.ItemStatus;
        public static void SetItemStatus(FrameworkElement element, string value) => element.ItemStatus = value;
    }
}
namespace Microsoft.UI.Xaml.Automation.Peers
{
    public class FrameworkElementAutomationPeer
    {
        public static FrameworkElementAutomationPeer? FromElement(Microsoft.UI.Xaml.FrameworkElement element) => null;
        public void RaisePropertyChangedEvent(object property, object? oldValue, object newValue) { }
    }
}
namespace FluentCode.Pages.OpenCode
{
    using Microsoft.UI.Xaml.Controls.Primitives;
    internal sealed record OpenCodeInsightsBinding(string SessionId);
    internal sealed record OpenCodeDraftSlotKey;
    internal sealed record OpenCodeHomeProjectKey(string SourceId, string Directory);
    internal sealed record OpenCodeHomeSession(OpenCodeHomeProjectKey Project, OpenCodeSessionInfo Info);
    internal enum OpenCodeHomeSessionAction { CopyId, CopyLink, Rename, Delete, Archive, Unarchive, TogglePin }
    internal sealed record OpenCodeContextCommand(string Label, string Glyph, Action Invoke)
    {
        public bool Row { get; init; }
        public bool Enabled { get; init; } = true;
        public string? Accelerator { get; init; }
        public string? Description { get; init; }
    }
    internal static class OpenCodeContextMenu
    {
        internal static FlyoutBase Create(Func<FlyoutBase, IReadOnlyList<OpenCodeContextCommand?>> build) => new() { Build = build };
    }
    internal static class OpenCodeInteractionUi { internal static object? TryStyle(string key) => null; }
    internal sealed class NativeUiAirspace : IDisposable
    {
        internal static int Active, Begins;
        internal static NativeUiAirspace Begin(object? root) { Active++; Begins++; return new(); }
        public void Dispose() => Active--;
    }
    internal enum OpenCodeTabStatusGlyph { Working, Background, Retrying, NeedsYou, Failed, Interrupted, Unread, None }
    internal sealed class OpenCodeTabStatusSlot
    {
        internal bool DesktopControlActive { get; set; }
        internal void Show(OpenCodeTabStatusGlyph glyph, bool unreadOverlay) { }
    }
}
namespace FluentCode.Pages
{
    using Microsoft.UI.Xaml;
    using Microsoft.UI.Xaml.Controls;
    using Microsoft.UI.Xaml.Controls.Primitives;
    using Microsoft.UI.Xaml.Input;
    public sealed partial class OpenCodePage
    {
        private enum SessionIndicatorTone { Working, BackgroundWorking, Retrying, WorkingNeedsAction, NeedsAction, Failed, Interrupted, Unread, None }
        private static SessionIndicatorTone ClassifySessionIndicator(OpenCodeSessionUiState? state) => SessionIndicatorTone.None;
        private bool IsDesktopControlActive(string sessionId) => false; // Native CUA state is outside rename; exercised by TabStatusTests.
        private void RefreshComputerUseSidebar() { }
        private readonly Dictionary<string, SessionTabEntry> _sessionTabs = new(StringComparer.Ordinal);
        private readonly Dictionary<string, FlyoutBase> _menus = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _sessionTitles = new(StringComparer.Ordinal);
        private readonly Dictionary<string, OpenCodeSessionUiState> _sessionTabStates = new(StringComparer.Ordinal);
        private readonly Dictionary<string, OpenCodeSessionInfo> _sessionItems = new(StringComparer.Ordinal);
        private readonly Dictionary<string, OpenCodeSessionInfo> _archivedSessionItems = new(StringComparer.Ordinal);
        private bool TryGetSessionInfo(string id, out OpenCodeSessionInfo info)
            => _sessionItems.TryGetValue(id, out info!) || _archivedSessionItems.TryGetValue(id, out info!);
        private void AcceptArchivedSessionInfo(OpenCodeSessionInfo info)
        {
            if (info.IsArchived) { _sessionItems.Remove(info.Id!); _archivedSessionItems[info.Id!] = info; }
            else { _archivedSessionItems.Remove(info.Id!); _sessionItems[info.Id!] = info; }
        }
        private void ApplySessionArchiveEvent(string id, bool archived)
        {
            if (TryGetSessionInfo(id, out var info)) AcceptArchivedSessionInfo(info with { Time = new() { Archived = archived ? 4 : null } });
            if (_sessionTabs.TryGetValue(id, out var tab)) tab.IsArchived = archived;
        }
        private void UpdateArchivedSessionBanner() { }
        private void ShowHomePage() { _homeActive = true; }
        private readonly HashSet<string> _homeArchivedSessions = new(StringComparer.Ordinal);
        private readonly OpenCodeSessionControlCoordinator _sessionControls;
        private readonly OpenCodePageSource _source;
        private readonly SettingsService _homeSettings = new(Path.Combine(Path.GetTempPath(), "tab-pins-" + Guid.NewGuid().ToString("N")));
        private readonly OpenCodeClient _client;
        private readonly int _sourceRevision = 7, _sourceGeneration = 1;
        private int _pageGeneration = 1;
        private readonly string _homeRuntimeSource = "test-runtime";
        private bool _pageActive = true, _homeActive, _isSending;
        private readonly CancellationTokenSource _homeCancellation = new();
        private ContentDialog? _homeDialog;
        private readonly ImmutableArray<string> _historyUnresolvedChildren = ImmutableArray<string>.Empty;
        private long _homeRevision = 1;
        private string? _homeMessage, _homeSessionsMessage;
        private int _sessionListEpoch;
        private string? _selectedSessionId, _activeTabSessionId;
        private ReturnContext? _sessionReturnContext;
        private sealed record ReturnContext(string TargetSessionId);
        private readonly HomeView _homeView = new();
        private sealed class HomeView { internal int Successes; internal void ShowRenameSuccess(string id) => Successes++; }
        private bool SourceReady => !_source.IsRevoked;
        private bool _sessionExportPending => false;
        private Task ExportSessionAsync(SessionTabEntry entry, bool markdown) => Task.CompletedTask;
        private bool HasPendingNativeAction() => NativePending;
        internal bool NativePending, FailCatalog;
        internal int Projections, Switches, RenamePublications, SavedTitleChanges;
        internal string? WindowTitle;
        internal List<string> Messages { get; } = new();
        internal Func<Task>? Reread;
        internal XamlRoot XamlRoot { get; } = new() { Content = new() };
        internal string? CurrentSessionTitle => !_homeActive && _activeTabSessionId is { } id ? _sessionTitles.GetValueOrDefault(id) : null;
        internal event Action<string?>? SessionTitleChanged;
        internal OpenCodePage(OpenCodePageSource source, OpenCodeClient client, OpenCodeInteractionGate gate, bool home)
        {
            _source = source; _client = client; _sessionControls = new(gate); _homeActive = home;
            SessionTitleChanged += title => { WindowTitle = title; RenamePublications++; };
        }
        internal FlyoutBase AddTab(string id, string? parent = null, string? directory = "/work", bool active = false)
        {
            _sessionItems[id] = new() { Id = id, ParentId = parent, Title = "original", Location = new() { Directory = directory } };
            _sessionTitles[id] = "original";
            var item = new TabViewItem { Tag = id, XamlRoot = XamlRoot };
            var entry = new SessionTabEntry(id, item, new(), new()) { Identity = _source.Identity };
            _sessionTabs[id] = entry;
            if (active) { _activeTabSessionId = id; _selectedSessionId = id; }
            return _menus[id] = CreateSessionTabMenu(entry);
        }
        internal Task Rename(string id) => RunHomeSessionActionAsync(_homeRevision,
            new(new(_homeRuntimeSource, _sessionItems[id].Location?.Directory ?? ""), _sessionItems[id]), OpenCodeHomeSessionAction.Rename, _sessionTabs[id]);
        internal Task HomeRename(string id) => RunHomeSessionActionAsync(_homeRevision,
            new(new(_homeRuntimeSource, _sessionItems[id].Location!.Directory!), _sessionItems[id]), OpenCodeHomeSessionAction.Rename);
        internal Task Destructive(string id, bool archive) => RunHomeSessionActionAsync(_homeRevision,
            new(new(_homeRuntimeSource, _sessionItems[id].Location!.Directory!), _sessionItems[id]),
            archive ? OpenCodeHomeSessionAction.Archive : OpenCodeHomeSessionAction.Delete);
        internal bool HasTab(string id) => _sessionTabs.ContainsKey(id);
        internal bool HasArchived(string id) => _archivedSessionItems.ContainsKey(id);
        internal void AddArchivedTab(string id)
        {
            AddTab(id);
            AcceptArchivedSessionInfo(_sessionItems[id] with { Time = new() { Archived = 4 } });
            ApplySessionTabState(_sessionTabs[id]);
        }
        internal Task ArchiveFromTab(string id) => RunHomeSessionActionAsync(_homeRevision,
            new(new(_homeRuntimeSource, "/work"), _sessionItems[id]), OpenCodeHomeSessionAction.Archive, _sessionTabs[id]);
        internal Task UnarchiveFromTab(string id) => RunHomeSessionActionAsync(_homeRevision,
            new(new(_homeRuntimeSource, "/work"), _archivedSessionItems[id]), OpenCodeHomeSessionAction.Unarchive, _sessionTabs[id]);
        internal TabViewItem Item(string id) => _sessionTabs[id].Item;
        internal FlyoutBase Menu(string id) => _menus[id];
        internal string Title(string id) => _sessionItems[id].Title!;
        internal string Header(string id) => _sessionTabs[id].Title.Text;
        internal string? Selected => _activeTabSessionId;
        internal int HomeSuccesses => _homeView.Successes;
        internal void EditMetadata(string id, string? parent = null, string directory = "/work", string title = "original")
        {
            _sessionItems[id] = _sessionItems[id] with { ParentId = parent, Title = title, Location = new() { Directory = directory } };
            QueueHomeProjection();
        }
        internal void ForgetMetadata(string id) => _sessionItems.Remove(id);
        internal void ArchiveMetadata(string id)
        {
            _sessionItems[id] = _sessionItems[id] with { Time = new() { Archived = 4 } };
            QueueHomeProjection();
        }
        internal void RemoveTarget(string id) { RemoveSessionTab(_sessionTabs[id]); _sessionTabs.Remove(id); }
        internal void PageAba() => _pageGeneration += 2;
        internal void Sending(bool value) => _isSending = value;
        private void CopyHomeSessionId(long revision, OpenCodeHomeProjectKey project, string? id, OpenCodeHomeSessionAction action) { }
        private bool HomeSessionActionTargetCurrent(long revision, OpenCodeHomeProjectKey project, string? id)
            => _pageActive && _homeActive && SourceReady && revision == _homeRevision && id is not null
            && _sessionItems.TryGetValue(id, out var info) && info.ParentId is null && info.Location?.Directory == project.Directory;
        private void QueueHomeProjection() { Projections++; CaptureHomeActionRoots(); }
        private void UpdateComposerButtons() { }
        private void RefreshComposerView() { }
        private void MarkHomeMetadataDirty(string id) { }
        private void OnTabCatalogChanged() => SavedTitleChanges++;
        private void ShowMessage(InfoBarSeverity severity, string title, string body)
        {
            Reread = null; // Real MessageBar.ShowMessage replaces its action button.
            Messages.Add(title + "\n" + body);
        }
        private void ShowOperationRecoveryNotice(string title, string body, Func<Task> reread)
        { ShowMessage(InfoBarSeverity.Warning, title, body); Reread = reread; }
        private void DismissOperationRecoveryNotice() => Reread = null;
        private void RemoveSessionTab(SessionTabEntry entry) { entry.RenameDetached = true; entry.Item.KeyDown -= SessionTab_KeyDown; _sessionTabs.Remove(entry.SessionId); }
        private void CloseSessionTabActor(SessionTabEntry entry) => RemoveTarget(entry.SessionId);
        private void CloseOtherSessionTabs(string id) { }
        private void LocateSessionInPane() => Switches++;
        private bool IsSessionReturnContextCurrent(ReturnContext context) => false;
        private void DeselectSessionForNewTab() { Switches++; _selectedSessionId = null; }
        private void BindComposer() { }
        private readonly TabSelection SessionTabs = new();
        private sealed class TabSelection { internal TabViewItem? SelectedItem; }
        private readonly TabViewItem? _settingsTab = null;
        private bool IsAutomationsTabSelected => false;
        private bool _hostWindowVisible => true;
        private bool _sessionMissing => false;
        private const string SessionReconnectTitle = "正在重新连接 OpenCode";
        private bool _newSessionDraftActive => false;
        private bool _draftRecoveryPending => false;
        private sealed record TabMessageBinding(string SessionId, string? Directory);
        private TabMessageBinding? _messageBinding;
        private string? _reconnectActiveTabSessionId;
        private (SessionTabEntry Tab, int Generation)? _tabLookupInFlight;
        private bool IsSameMessageBinding(string id, string? directory)
            => _messageBinding is { } binding && binding.SessionId == id && binding.Directory == directory && directory is not null;
        private void OnSessionContextSelected(string id) { }
        private bool TryPrepareDraftSlotNavigation() => true;
        private bool SuspendPreparedDraftSlot() => true;
        private void UpdateSessionTabsEmptyState() { }
        private void ExitNewSessionLayout() => _homeActive = false;
        private void MirrorSessionSelection(string id, bool userInitiated)
        { _activeTabSessionId = id; _reconnectActiveTabSessionId = null; }
        private Task SwitchToSessionAsync(string id, Action? onBound = null)
        { _selectedSessionId = id; ReconnectReloads++; onBound?.Invoke(); return Task.CompletedTask; }
        private void SelectSessionTabSilently(string? id)
            => SessionTabs.SelectedItem = id is not null ? _sessionTabs.GetValueOrDefault(id)?.Item : null;
        private void RestoreDraftSlotTabSelection() => SelectSessionTabSilently(_activeTabSessionId);
        private Task<OpenCodeSavedSessionLookup> LookupTabSessionAsync(string id)
            => Task.FromResult(OpenCodeSavedSessionLookup.Unavailable); // Force a timing gap until a fresh catalog is injected.
        private bool ApplyTabLookup(string id, OpenCodeSavedSessionLookup lookup) => false;
        internal int ReconnectReloads;
        internal bool IsHome => _homeActive;
        internal TabViewItem? SelectedItem => SessionTabs.SelectedItem;
        internal void ClickUnavailable(string id)
        { SessionTabs.SelectedItem = _sessionTabs[id].Item; ActivateSessionTab(id); }
        internal void RestoreCatalog(string id)
        { _sessionItems[id] = new() { Id = id, Location = new() { Directory = "/work" } }; TryResumeSessionTab(); }
        internal void RememberAndClearTranscript()
        {
            SelectSessionTabSilently(_activeTabSessionId);
            RememberSessionTabForReconnect();
            _selectedSessionId = null;
            _sessionItems.Clear();
        }
        private readonly Dictionary<string, object> _lastIdleBySession = new();
        private readonly HashSet<string> _workingSessions = new();
        private Task<IDisposable?> EnterSessionCatalogReadAsync(OpenCodeClient client, CancellationToken ct) => Task.FromResult<IDisposable?>(new CatalogLease());
        private sealed class CatalogLease : IDisposable { public void Dispose() { } }
        private int BeginSessionRefresh() => ++_sessionListEpoch;
        private Task<OpenCodeSessionsResponse> ReadLoadedSessionDepthAsync(OpenCodeClient client, CancellationToken ct)
            => FailCatalog ? Task.FromException<OpenCodeSessionsResponse>(new InvalidOperationException("synthetic metadata read failure"))
                : Task.FromResult(new OpenCodeSessionsResponse { Data = _sessionItems.Values.ToList() });
        private string? RebuildSessionList(List<OpenCodeSessionInfo> infos) => null;
        private void AcceptHomeCatalogRefresh() { }
        private void RestartSessionPagination(string? cursor) { }
        private void RefreshSessionStateUi() { }
        private void RequestHomeCatchUp() { }
    }
}
