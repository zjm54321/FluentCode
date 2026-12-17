namespace FluentCode.Services.Background;

internal enum WindowCloseAction { Hide, Shutdown, Ignore }
internal enum StartupWindowAction { Show, HideToTray }

/// <summary>UI-thread close policy. Explicit exit cannot be intercepted by close-to-tray.</summary>
internal sealed class BackgroundWindowLifetime
{
    internal bool ExitRequested { get; private set; }
    internal bool ShutdownStarted { get; private set; }

    internal static StartupWindowAction DecideStartup(bool isStartupTaskActivation, bool startInTrayOnAutoStart, bool trayAvailable) =>
        isStartupTaskActivation && startInTrayOnAutoStart && trayAvailable ? StartupWindowAction.HideToTray : StartupWindowAction.Show;

    internal static bool ShouldExitAfterBackgroundSettingChange(bool wasRunInBackground, bool runInBackground, bool isHiddenToTray) =>
        wasRunInBackground && !runInBackground && isHiddenToTray;

    internal void RequestExit() => ExitRequested = true;

    internal WindowCloseAction DecideClose(bool runInBackground, bool trayAvailable) =>
        ShutdownStarted ? WindowCloseAction.Ignore :
        runInBackground && trayAvailable && !ExitRequested ? WindowCloseAction.Hide : WindowCloseAction.Shutdown;

    internal bool TryBeginShutdown()
    {
        if (ShutdownStarted) return false;
        ShutdownStarted = true;
        return true;
    }
}
