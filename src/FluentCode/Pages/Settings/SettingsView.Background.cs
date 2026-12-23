using System.Threading.Tasks;
using FluentCode.Services.Background;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode.Pages.Settings;

public sealed partial class SettingsView
{
    private ToggleSwitch _runInBackgroundToggle = null!;
    private ToggleSwitch _preventSleepToggle = null!;
    private readonly WindowsStartupTaskService _startupTaskService = new();
    private ToggleSwitch _launchAtStartupToggle = null!;
    private ToggleSwitch _startInTrayOnAutoStartToggle = null!;
    private TextBlock _launchAtStartupNote = null!;
    private bool _startupTaskChangeInProgress;
    private int _startupTaskRefreshVersion;
    private const string LaunchAtStartupDescription = "登录 Windows 后自动启动，并自动拉起本地 OpenCode 服务";

    private UIElement BuildGeneralSection()
    {
        const string launchAtStartupTitle = "开机自动启动";
        _launchAtStartupToggle = new ToggleSwitch { OnContent = "开", OffContent = "关", IsEnabled = false };
        AutomationProperties.SetAutomationId(_launchAtStartupToggle, "SettingsLaunchAtStartup");
        AutomationProperties.SetName(_launchAtStartupToggle, launchAtStartupTitle);
        _launchAtStartupToggle.Toggled += OnLaunchAtStartupToggled;
        var launchAtStartupCard = SettingsCards.Card("\uE7E8", launchAtStartupTitle,
            out _launchAtStartupNote, _launchAtStartupToggle);
        SettingsCards.SetNote(_launchAtStartupNote, LaunchAtStartupDescription);
        const string startInTrayTitle = "开机自启时隐藏到系统托盘";
        _startInTrayOnAutoStartToggle = new ToggleSwitch { OnContent = "开", OffContent = "关" };
        AutomationProperties.SetAutomationId(_startInTrayOnAutoStartToggle, "SettingsStartInTrayOnAutoStart");
        AutomationProperties.SetName(_startInTrayOnAutoStartToggle, startInTrayTitle);
        _startInTrayOnAutoStartToggle.Toggled += OnStartInTrayOnAutoStartToggled;
        _runInBackgroundToggle = new ToggleSwitch { OnContent = "开", OffContent = "关" };
        AutomationProperties.SetAutomationId(_runInBackgroundToggle, "SettingsRunInBackground");
        AutomationProperties.SetName(_runInBackgroundToggle, "关闭窗口后在后台运行");
        _runInBackgroundToggle.Toggled += OnRunInBackgroundToggled;
        const string preventSleepTitle = "OpenCode 工作时不让电脑睡眠";
        _preventSleepToggle = new ToggleSwitch { OnContent = "开", OffContent = "关" };
        AutomationProperties.SetAutomationId(_preventSleepToggle, "SettingsPreventSleepWhileOpenCodeWorks");
        AutomationProperties.SetName(_preventSleepToggle, preventSleepTitle);
        _preventSleepToggle.Toggled += OnPreventSleepToggled;
        BuildAutomationWakeControls();
        var panel = new StackPanel { Spacing = 24 };
        panel.Children.Add(SettingsCards.Group(null,
            launchAtStartupCard,
            SettingsCards.Card("\uE7E8", startInTrayTitle,
                "开机自启后不弹出主窗口，仍在后台拉起服务、监听通知并防睡眠", _startInTrayOnAutoStartToggle),
            SettingsCards.Card("\uE7E8", "关闭窗口后在后台运行", "可从通知区域图标重新打开", _runInBackgroundToggle),
            SettingsCards.Card("\uE7E8", preventSleepTitle,
                "有任务在跑时，Windows 不会自动睡眠，屏幕仍可自动关闭。关掉开关立即生效。", _preventSleepToggle),
            SettingsCards.Card("\uE823", "自动化定时自动唤醒（S3 唤醒定时器）",
                "短定时保持不睡，长定时允许系统进入 S3 睡眠并到点自动唤醒（仅作用于定时任务，不涵盖外部事件触发）", _automationWakeToggle),
            SettingsCards.Card("\uE823", "短定时保持唤醒阈值（分钟）",
                "距执行时间不超过此阈值时保持唤醒；默认 3 分钟，0 表示只在到点后保持。", _automationShortMinutes),
            SettingsCards.Card("\uE823", "提前唤醒缓冲（秒）",
                "长定时提前唤醒，为 OpenCode 恢复连接和启动任务预留时间；默认 45 秒。", _automationPreWakeSeconds)));
        panel.Children.Add(_automationWakeNote);
        panel.Children.Add(BuildLinkChipsSection());
        return panel;
    }

    private async Task RefreshStartupTaskStatusAsync()
    {
        if (_unloaded || _startupTaskChangeInProgress) return;
        int version = ++_startupTaskRefreshVersion;
        var lifetime = _lifetimeCts.Token;
        StartupTaskStatus status = await _startupTaskService.GetStatusAsync();
        if (_unloaded || lifetime.IsCancellationRequested || version != _startupTaskRefreshVersion) return;
        ApplyStartupTaskStatus(status);
    }

    private void ApplyStartupTaskStatus(StartupTaskStatus status)
    {
        bool suppressed = _suppressUiEvents;
        _suppressUiEvents = true;
        try
        {
            _launchAtStartupToggle.IsOn = status is StartupTaskStatus.Enabled or StartupTaskStatus.EnabledByPolicy;
            _launchAtStartupToggle.IsEnabled = !_startupTaskChangeInProgress
                && status is StartupTaskStatus.Enabled or StartupTaskStatus.Disabled;
            SettingsCards.SetNote(_launchAtStartupNote, status switch
            {
                StartupTaskStatus.DisabledByUser => "已在 Windows 任务管理器或系统「启动」设置中禁用，请先在系统设置中重新启用",
                StartupTaskStatus.DisabledByPolicy => "已被系统组策略禁用开机自启",
                StartupTaskStatus.EnabledByPolicy => "已由系统组策略强制开启开机自启",
                StartupTaskStatus.Unavailable => "仅在已安装的 MSIX 应用中可用",
                _ => LaunchAtStartupDescription,
            });
        }
        finally { _suppressUiEvents = suppressed; }
    }

    private async void OnLaunchAtStartupToggled(object sender, RoutedEventArgs args)
    {
        if (_suppressUiEvents || _unloaded || _startupTaskChangeInProgress) return;
        bool enabled = _launchAtStartupToggle.IsOn;
        var lifetime = _lifetimeCts.Token;
        _startupTaskChangeInProgress = true;
        ++_startupTaskRefreshVersion; // A pre-click read cannot roll back the Windows result.
        _launchAtStartupToggle.IsEnabled = false;
        try
        {
            StartupTaskStatus status = await _startupTaskService.SetEnabledAsync(enabled);
            if (!_unloaded && !lifetime.IsCancellationRequested) ApplyStartupTaskStatus(status);
        }
        finally
        {
            _startupTaskChangeInProgress = false;
            if (!_unloaded) await RefreshStartupTaskStatusAsync();
        }
    }

    private async void OnStartInTrayOnAutoStartToggled(object sender, RoutedEventArgs args)
    {
        if (_suppressUiEvents || _unloaded || _startInTrayOnAutoStartToggle.IsOn == _settings.StartInTrayOnAutoStart) return;
        bool enabled = _startInTrayOnAutoStartToggle.IsOn;
        _startInTrayOnAutoStartToggle.IsEnabled = false;
        try
        {
            await SaveAsync(settings => settings with { StartInTrayOnAutoStart = enabled });
        }
        finally
        {
            if (!_unloaded)
            {
                bool suppressed = _suppressUiEvents;
                _suppressUiEvents = true;
                try
                {
                    _startInTrayOnAutoStartToggle.IsOn = _settings.StartInTrayOnAutoStart;
                    _startInTrayOnAutoStartToggle.IsEnabled = true;
                }
                finally { _suppressUiEvents = suppressed; }
            }
        }
    }

    private async void OnRunInBackgroundToggled(object sender, RoutedEventArgs args)
    {
        if (_suppressUiEvents || _runInBackgroundToggle.IsOn == _settings.RunInBackground) return;
        bool enabled = _runInBackgroundToggle.IsOn;
        _runInBackgroundToggle.IsEnabled = false;
        try
        {
            await SaveAsync(settings => settings with { RunInBackground = enabled });
        }
        finally
        {
            _runInBackgroundToggle.IsOn = _settings.RunInBackground;
            _runInBackgroundToggle.IsEnabled = true;
        }
    }

    private async void OnPreventSleepToggled(object sender, RoutedEventArgs args)
    {
        if (_suppressUiEvents || _preventSleepToggle.IsOn == _settings.PreventSleepWhileOpenCodeWorks) return;
        bool enabled = _preventSleepToggle.IsOn;
        _preventSleepToggle.IsEnabled = false;
        try
        {
            await SaveAsync(settings => settings with { PreventSleepWhileOpenCodeWorks = enabled });
        }
        finally
        {
            _preventSleepToggle.IsOn = _settings.PreventSleepWhileOpenCodeWorks;
            _preventSleepToggle.IsEnabled = true;
            ApplyAutomationWakeToUi();
        }
    }
}
