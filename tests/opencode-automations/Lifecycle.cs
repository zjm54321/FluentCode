using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;

namespace Microsoft.UI.Xaml
{
    internal enum Visibility { Visible, Collapsed }
    internal sealed class Surface { internal Visibility Visibility = Visibility.Visible; }
}

internal sealed partial class Lifecycle
{
    private sealed class Tabs { internal object? SelectedItem; }
    private sealed class Timer
    {
        internal bool Running;
        internal void Start() => Running = true;
        internal void Stop() => Running = false;
    }
    private readonly Tabs SessionTabs = new();
    private readonly object HomeTab = new(), SessionTab = new(), OtherTab = new();
    private readonly object _settingsTab = new(), _automationsTab = new();
    private bool _settingsSurfaceShown, _automationsSurfaceShown, _utilitySurfaceShown;
    private bool _settingsClosing => false;
    private bool _automationsClosing => false;
    private object? _settingsUnderItem, _automationsUnderItem;
    private Visibility _utilityHomeVisibility, _utilityLayoutVisibility, _utilityBrowserVisibility, _utilityPtyVisibility;
    private readonly Surface SettingsTabHost = new(), AutomationsTabHost = new(), SessionPane = new(),
        HomePageHost = new(), SessionLayoutRoot = new(), BrowserOverlayHost = new(), PersistentPtyOverlayHost = new();
    private readonly Timer _automationTimer = new();
    private bool _pageActive = true, _hostWindowVisible = true, SourceReady = true;
    private bool IsSettingsTabSelected => ReferenceEquals(SessionTabs.SelectedItem, _settingsTab);
    private bool IsAutomationsTabSelected => ReferenceEquals(SessionTabs.SelectedItem, _automationsTab);
    private bool HostAttentionVisible => true;
    private string CurrentSessionTitle => "session";
    private Action<string?>? SessionTitleChanged => null;
    private int Reads, MetadataRefreshes;
    private bool Acknowledgement;
    private void UpdateViewAcknowledgementVisibility(bool visible) => Acknowledgement = visible;
    private void RefreshRightPanelMetadata() => MetadataRefreshes++;
    private void DismissSidebarDrawers() { }
    private bool CanRefreshRightAutomations() => false;
    private Task RefreshAutomationsAsync() { if (CanRefreshAutomations()) Reads++; return Task.CompletedTask; }
    private void EnsureHomeSurfaceVisible()
    {
        if (IsSettingsTabSelected || IsAutomationsTabSelected) { ApplyUtilitySurfaces(); return; }
        HomePageHost.Visibility = Visibility.Visible;
    }
    private Lifecycle(bool home = false)
    {
        SessionTabs.SelectedItem = home ? HomeTab : SessionTab;
        HomePageHost.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        SessionLayoutRoot.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
        SettingsTabHost.Visibility = AutomationsTabHost.Visibility = Visibility.Collapsed;
    }
    private bool Select(object target)
    {
        var previous = SessionTabs.SelectedItem;
        SessionTabs.SelectedItem = target;
        var underlying = ReferenceEquals(previous, _settingsTab) ? _settingsUnderItem
            : ReferenceEquals(previous, _automationsTab) ? _automationsUnderItem : previous;
        var settings = SyncSettingsSurface(underlying);
        var automations = SyncAutomationsSurface(underlying);
        return settings || automations;
    }
    private static int assertions;
    private static void Check(bool value, string message)
    { assertions++; if (!value) throw new Exception(message); }
    private void Exclusive(string utility)
    {
        Check(SettingsTabHost.Visibility == (utility == "settings" ? Visibility.Visible : Visibility.Collapsed), "settings exclusive");
        Check(AutomationsTabHost.Visibility == (utility == "automations" ? Visibility.Visible : Visibility.Collapsed), "automations exclusive");
        Check(HomePageHost.Visibility == Visibility.Collapsed && SessionLayoutRoot.Visibility == Visibility.Collapsed &&
            SessionPane.Visibility == Visibility.Collapsed, "base surfaces synchronously hidden");
        Check(BrowserOverlayHost.Visibility == Visibility.Collapsed && PersistentPtyOverlayHost.Visibility == Visibility.Collapsed, "native overlays hidden");
        Check(!Acknowledgement, "covered session cannot acknowledge");
    }
    internal static void Main()
    {
        var p = new Lifecycle();
        Check(p.Select(p._automationsTab), "open handled");
        p.Exclusive("automations");
        Check(p._automationTimer.Running && p.Reads == 1 && ReferenceEquals(p._automationsUnderItem, p.SessionTab), "open refresh and under owner");
        Check(p.SyncAutomationsSurface(null) && p.Reads == 1, "repeat selection does not duplicate open read");
        Check(p.Select(p.SessionTab), "same session return handled without activation");
        Check(p.SessionLayoutRoot.Visibility == Visibility.Visible && p.HomePageHost.Visibility == Visibility.Collapsed &&
            p.SessionPane.Visibility == Visibility.Visible, "session layout preserved");
        Check(p.BrowserOverlayHost.Visibility == Visibility.Visible && p.PersistentPtyOverlayHost.Visibility == Visibility.Visible &&
            !p._automationTimer.Running && p.Acknowledgement && p.MetadataRefreshes == 1, "overlays and sidebar restored, timer stopped");

        p = new Lifecycle(home: true);
        p.Select(p._automationsTab); p.Exclusive("automations");
        Check(!p.Select(p.HomeTab), "Home return continues through catalog repair");
        Check(p.HomePageHost.Visibility == Visibility.Visible && p.SessionLayoutRoot.Visibility == Visibility.Collapsed, "Home visibility preserved");

        p = new Lifecycle();
        p.Select(p._settingsTab); p.Exclusive("settings");
        Check(!p._automationTimer.Running && p.Reads == 0, "settings does not poll automation workbench");
        p.Select(p._automationsTab); p.Exclusive("automations");
        Check(p.MetadataRefreshes == 0 && ReferenceEquals(p._automationsUnderItem, p.SessionTab), "utility transition never restores/fetches intermediate base");
        p.Select(p._settingsTab); p.Exclusive("settings");
        Check(p.MetadataRefreshes == 0 && ReferenceEquals(p._settingsUnderItem, p.SessionTab), "utility backpointer is flattened, not cyclic");
        p.Select(p._automationsTab); p.Exclusive("automations");
        Check(p.Reads == 2 && p.MetadataRefreshes == 0, "reopen refreshes once without sidebar I/O");
        Check(p.Select(p.SessionTab) && p.MetadataRefreshes == 1, "utility closure returns original session once");

        p = new Lifecycle();
        p.Select(p._automationsTab);
        p._hostWindowVisible = false; p.UpdateAutomationVisibility();
        Check(!p._automationTimer.Running && !p.CanRefreshAutomations(), "hidden host stops polling");
        p._hostWindowVisible = true; p.UpdateAutomationVisibility();
        Check(p._automationTimer.Running && p.CanRefreshAutomations(), "visible host resumes polling");
        p.SourceReady = false; p.UpdateAutomationVisibility();
        Check(!p._automationTimer.Running && !p.CanRefreshAutomations(), "disconnected stops polling");
        p.SourceReady = true; p._pageActive = false; p.UpdateAutomationVisibility();
        Check(!p._automationTimer.Running, "unloaded stops polling");

        p = new Lifecycle(home: true);
        p.Select(p._automationsTab);
        Check(p.KeepAutomationsSelected(p.OtherTab) && ReferenceEquals(p.SessionTabs.SelectedItem, p._automationsTab), "silent accepted target does not replace workbench");
        // The production Motion callback stores the new covered layout before re-applying the surface.
        p._utilityHomeVisibility = Visibility.Collapsed; p._utilityLayoutVisibility = Visibility.Visible;
        p.ApplyUtilitySurfaces(); p.Exclusive("automations");
        Check(p.Select(p.OtherTab) && p.SessionLayoutRoot.Visibility == Visibility.Visible &&
            p.HomePageHost.Visibility == Visibility.Collapsed, "latest accepted covered layout survives utility return");
        Check(!p.KeepAutomationsSelected(p.SessionTab), "non-utility selection is not intercepted");
        Console.WriteLine($"PASS automation tab lifecycle: {assertions} assertions; actual utility visibility/selection/timer methods, inert WinUI only.");
    }
}
