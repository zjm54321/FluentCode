using System;
using Microsoft.UI.Xaml;

namespace Microsoft.UI.Xaml
{
    internal enum Visibility { Visible, Collapsed }
    internal sealed class Surface { internal Visibility Visibility = Visibility.Visible; }
    internal sealed class Pane { internal Visibility Visibility = Visibility.Visible; internal bool IsPaneOpen; }
}

internal sealed partial class Lifecycle
{
    private sealed class Tabs { internal object? SelectedItem; }
    private sealed class HomeHost { internal bool IsAutomationsSelected; }
    private sealed class Timer
    {
        internal bool Running;
        internal void Start() => Running = true;
        internal void Stop() => Running = false;
    }
    private readonly Tabs SessionTabs = new();
    private readonly HomeHost _homeView = new();
    private readonly object HomeTab = new(), SessionTab = new();
    private readonly object _settingsTab = new();
    private bool _settingsSurfaceShown, _utilitySurfaceShown;
    private object? _settingsUnderItem;
    private Visibility _utilityHomeVisibility, _utilityLayoutVisibility, _utilityBrowserVisibility, _utilityPtyVisibility;
    private readonly Surface SettingsTabHost = new(), HomePageHost = new(), SessionLayoutRoot = new(),
        BrowserOverlayHost = new(), PersistentPtyOverlayHost = new();
    private readonly Pane SessionPane = new();
    private readonly Timer _automationTimer = new();
    private bool _pageActive = true, _hostWindowVisible = true, SourceReady = true, _homeActive, _newSessionDraftActive;
    private object? _sessionAutomationOwner;
    private bool IsSettingsTabSelected => ReferenceEquals(SessionTabs.SelectedItem, _settingsTab);
    private bool HostAttentionVisible => true;
    private string CurrentSessionTitle => "session";
    private Action<string?>? SessionTitleChanged => null;
    private int MetadataRefreshes;
    private bool Acknowledgement;
    private void UpdateViewAcknowledgementVisibility(bool visible) => Acknowledgement = visible;
    private void RefreshRightPanelMetadata() => MetadataRefreshes++;
    private void DismissSidebarDrawers() { }
    private bool IsCurrentInsightsBinding(object owner) => ReferenceEquals(owner, _sessionAutomationOwner);
    private void EnsureHomeSurfaceVisible()
    {
        if (IsSettingsTabSelected) { ApplyUtilitySurfaces(); return; }
        HomePageHost.Visibility = Visibility.Visible;
    }

    private Lifecycle(bool home = false)
    {
        _homeActive = home;
        SessionTabs.SelectedItem = home ? HomeTab : SessionTab;
        HomePageHost.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        SessionLayoutRoot.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
        SettingsTabHost.Visibility = Visibility.Collapsed;
    }

    private bool Select(object target)
    {
        var previous = SessionTabs.SelectedItem;
        SessionTabs.SelectedItem = target;
        return SyncSettingsSurface(previous);
    }

    private static int assertions;
    private static void Check(bool value, string message)
    { assertions++; if (!value) throw new Exception(message); }

    internal static void Main()
    {
        // 1. Home in-place automations: idle when viewing sessions, polls only when Automations is selected.
        var p = new Lifecycle(home: true);
        p.UpdateAutomationVisibility();
        Check(!p._automationTimer.Running && !p.CanRefreshHomeAutomations(), "Home sessions view never polls automations");
        p._homeView.IsAutomationsSelected = true;
        p.UpdateAutomationVisibility();
        Check(p._automationTimer.Running && p.CanRefreshHomeAutomations(), "Home in-place automations starts visible-only timer");
        p._homeView.IsAutomationsSelected = false;
        p.UpdateAutomationVisibility();
        Check(!p._automationTimer.Running && !p.CanRefreshHomeAutomations(), "leaving Home automations stops timer");

        // 2. Settings overlay pauses Home automations polling and restores cleanly.
        p._homeView.IsAutomationsSelected = true;
        p.UpdateAutomationVisibility();
        Check(p.Select(p._settingsTab), "Settings tab handled");
        Check(p.SettingsTabHost.Visibility == Visibility.Visible && p.HomePageHost.Visibility == Visibility.Collapsed &&
            p.SessionPane.Visibility == Visibility.Collapsed && !p.Acknowledgement, "Settings hides base surfaces");
        Check(!p._automationTimer.Running && !p.CanRefreshHomeAutomations(), "Settings overlay pauses Home automations timer");
        Check(!p.Select(p.HomeTab), "Home return continues through catalog repair");
        Check(p.HomePageHost.Visibility == Visibility.Visible && p._automationTimer.Running && p.CanRefreshHomeAutomations(),
            "closing Settings restores Home automations and resumes timer");

        // 3. Left sidebar session automations: polls only when session active, left pane open, and bound.
        p = new Lifecycle(home: false);
        p._sessionAutomationOwner = new object();
        p.SessionPane.IsPaneOpen = false;
        p.UpdateAutomationVisibility();
        Check(!p._automationTimer.Running && !p.CanRefreshSessionAutomations(), "closed left pane does not poll session automations");
        p.SessionPane.IsPaneOpen = true;
        p.UpdateAutomationVisibility();
        Check(p._automationTimer.Running && p.CanRefreshSessionAutomations(), "open left pane polls bound session automations");
        p._newSessionDraftActive = true;
        p.UpdateAutomationVisibility();
        Check(!p._automationTimer.Running && !p.CanRefreshSessionAutomations(), "blank draft does not poll session automations");
        p._newSessionDraftActive = false;
        p.UpdateAutomationVisibility();
        Check(p._automationTimer.Running, "session resumes polling");

        // 4. Settings overlay over session pauses left-sidebar polling and restores overlays/sidebar on close.
        Check(p.Select(p._settingsTab), "Settings over session handled");
        Check(!p._automationTimer.Running && !p.CanRefreshSessionAutomations(), "Settings pauses left-sidebar polling");
        Check(p.Select(p.SessionTab), "same session return handled without activation");
        Check(p.SessionLayoutRoot.Visibility == Visibility.Visible && p.BrowserOverlayHost.Visibility == Visibility.Visible &&
            p.PersistentPtyOverlayHost.Visibility == Visibility.Visible && p.MetadataRefreshes == 1 && p._automationTimer.Running,
            "session surfaces restored and left-sidebar polling resumed");

        // 5. Host visibility / connection / page lifecycle gates.
        p._hostWindowVisible = false; p.UpdateAutomationVisibility();
        Check(!p._automationTimer.Running && !p.CanRefreshSessionAutomations(), "hidden host stops polling");
        p._hostWindowVisible = true; p.UpdateAutomationVisibility();
        Check(p._automationTimer.Running && p.CanRefreshSessionAutomations(), "visible host resumes polling");
        p.SourceReady = false; p.UpdateAutomationVisibility();
        Check(!p._automationTimer.Running && !p.CanRefreshSessionAutomations(), "disconnected stops polling");
        p.SourceReady = true; p._pageActive = false; p.UpdateAutomationVisibility();
        Check(!p._automationTimer.Running, "unloaded stops polling");

        Console.WriteLine($"PASS automation lifecycle: {assertions} assertions; actual Home in-place, left-sidebar and Settings visibility/timer methods, inert WinUI only.");
    }
}
