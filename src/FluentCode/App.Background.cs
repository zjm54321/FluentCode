using System;
using System.IO;
using FluentCode.Services.Background;
using FluentCode.Services.Configuration;
using FluentCode.Models;

namespace FluentCode;

public partial class App
{
    private readonly BackgroundWindowLifetime _backgroundLifetime = new();
    private TrayIcon? _trayIcon;
    private bool _previousRunInBackground;

    public AutomationWakeStatus AutomationWakeStatus
    {
        get
        {
            lock (_integrationSync)
                return _openCodeWorkMonitor?.AutomationWakeStatus ?? new(AutomationWakeMode.Unavailable);
        }
    }
    public event EventHandler? AutomationWakeStatusChanged;

    private static void ApplyAutomationWakePolicy(OpenCodeWorkMonitor work, AppSettings settings)
        => work.UpdateAutomationWakePolicy(settings.AutomationWakeFromSleepEnabled,
            TimeSpan.FromMinutes(settings.AutomationShortKeepAwakeMinutes),
            TimeSpan.FromSeconds(settings.AutomationPreWakeSeconds));

    private void OnAutomationWakeStatusChanged(object? sender, EventArgs args)
        => PostToApp(() => RaiseAppEvent(AutomationWakeStatusChanged, EventArgs.Empty));

    private void InitializeBackgroundMode(MainWindow window)
    {
        _previousRunInBackground = AppServices.Settings.Current?.RunInBackground ?? true;
        FluentCode.Services.Configuration.AppServices.Settings.Changed += OnBackgroundSettingsChanged;
        try
        {
            _trayIcon = new TrayIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon", "app.ico"),
                () => PostToApp(ShowMainWindow), () => PostToApp(RequestApplicationExit), () => window.IsDarkTheme,
                ex => RecordDiagnostic("tray-callback-failed", error: ex));
            RecordDiagnostic(_trayIcon.IsAvailable ? "tray-initialized" : "tray-unavailable");
        }
        catch (Exception ex) { RecordDiagnostic("tray-unavailable", error: ex); }
    }

    private bool ShouldHideWindowOnClose() => _backgroundLifetime.DecideClose(
        FluentCode.Services.Configuration.AppServices.Settings.Current?.RunInBackground ?? true,
        _trayIcon?.IsAvailable == true) == WindowCloseAction.Hide;

    // Every explicit foreground activation uses this path (tray, singleton launch and toast body).
    // Inline toast replies deliberately remain background-only through the existing routing.
    private void ShowMainWindow()
    {
        if (!_closing && !_backgroundLifetime.ShutdownStarted && _window is MainWindow window)
            window.ShowFromBackground();
    }

    private async void RequestApplicationExit()
    {
        if (_closing) return;
        _backgroundLifetime.RequestExit();
        // Window.Close can bypass AppWindow.Closing; drain explicitly before closing the last XAML window.
        if (_window is MainWindow window) await CloseWindowAfterShutdownAsync(window);
    }

    private void OnBackgroundSettingsChanged(object? sender, AppSettingsChangedEventArgs args) => PostToApp(() =>
    {
        bool runInBackground = AppServices.Settings.Current?.RunInBackground ?? args.Settings.RunInBackground;
        bool shouldExit = BackgroundWindowLifetime.ShouldExitAfterBackgroundSettingChange(
            _previousRunInBackground, runInBackground, _window is MainWindow { IsHiddenToTray: true });
        _previousRunInBackground = runInBackground;
        if (shouldExit) RequestApplicationExit();
    });

    private void ShutdownBackgroundMode()
    {
        FluentCode.Services.Configuration.AppServices.Settings.Changed -= OnBackgroundSettingsChanged;
        _trayIcon?.Dispose();
        _trayIcon = null;
    }
}
