using System;
using FluentCode.Services.Background;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FluentCode.Pages.Settings;

public sealed partial class SettingsView
{
    private ToggleSwitch _automationWakeToggle = null!;
    private NumberBox _automationShortMinutes = null!, _automationPreWakeSeconds = null!;
    private TextBlock _automationWakeNote = null!;
    private App? _automationWakeApp;
    private WindowsWakeTimerPolicy _acWakeTimerPolicy;

    private void BuildAutomationWakeControls()
    {
        _automationWakeToggle = new ToggleSwitch { OnContent = "开", OffContent = "关" };
        AutomationProperties.SetAutomationId(_automationWakeToggle, "SettingsAutomationWakeFromSleep");
        AutomationProperties.SetName(_automationWakeToggle, "自动化定时自动唤醒（S3 唤醒定时器）");
        _automationWakeToggle.Toggled += OnAutomationWakeToggled;
        _automationShortMinutes = WakeNumberBox("SettingsAutomationShortMinutes", "短定时保持唤醒阈值（分钟）", 0, 30, 3);
        _automationPreWakeSeconds = WakeNumberBox("SettingsAutomationPreWakeSeconds", "提前唤醒缓冲（秒）", 15, 180, 45);
        _automationShortMinutes.ValueChanged += OnAutomationWakeNumberChanged;
        _automationPreWakeSeconds.ValueChanged += OnAutomationWakeNumberChanged;
        _automationWakeNote = SettingsCards.Styled(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        }, "CaptionTextBlockStyle");
        AutomationProperties.SetAutomationId(_automationWakeNote, "SettingsAutomationWakeStatus");
    }

    private static NumberBox WakeNumberBox(string id, string name, int minimum, int maximum, int value)
    {
        var box = new NumberBox { Minimum = minimum, Maximum = maximum, Value = value, SmallChange = 1,
            Width = 128, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        AutomationProperties.SetAutomationId(box, id);
        AutomationProperties.SetName(box, name);
        return box;
    }

    private void SubscribeAutomationWake()
    {
        _automationWakeApp = Application.Current as App;
        if (_automationWakeApp is { } app)
        {
            app.AutomationWakeStatusChanged += OnLiveAutomationWakeChanged;
            app.OpenCodeSourceChanged += OnLiveAutomationWakeChanged;
        }
        _acWakeTimerPolicy = WindowsPowerPolicyProbe.ReadAcWakeTimersEnabled();
        RefreshAutomationWakeNote();
    }

    private void UnsubscribeAutomationWake()
    {
        if (_automationWakeApp is { } app)
        {
            app.AutomationWakeStatusChanged -= OnLiveAutomationWakeChanged;
            app.OpenCodeSourceChanged -= OnLiveAutomationWakeChanged;
        }
        _automationWakeApp = null;
    }

    private void OnLiveAutomationWakeChanged(object? sender, EventArgs args)
        => RunOnUi(() => { if (!_unloaded) RefreshAutomationWakeNote(); });

    private void ApplyAutomationWakeToUi()
    {
        bool suppressed = _suppressUiEvents;
        _suppressUiEvents = true;
        try
        {
            _automationWakeToggle.IsOn = _settings.AutomationWakeFromSleepEnabled;
            _automationWakeToggle.IsEnabled = _settings.PreventSleepWhileOpenCodeWorks;
            _automationShortMinutes.Value = _settings.AutomationShortKeepAwakeMinutes;
            _automationPreWakeSeconds.Value = _settings.AutomationPreWakeSeconds;
            _automationShortMinutes.IsEnabled = _automationPreWakeSeconds.IsEnabled =
                _settings.PreventSleepWhileOpenCodeWorks && _settings.AutomationWakeFromSleepEnabled;
            RefreshAutomationWakeNote();
        }
        finally { _suppressUiEvents = suppressed; }
    }

    private void RefreshAutomationWakeNote()
    {
        var status = _automationWakeApp?.AutomationWakeStatus ?? new(AutomationWakeMode.Unavailable);
        var mode = !_settings.PreventSleepWhileOpenCodeWorks || !_settings.AutomationWakeFromSleepEnabled ? "已关闭" : status.Mode switch
        {
            AutomationWakeMode.Idle => "暂无定时任务",
            AutomationWakeMode.ActiveWork => "任务正在执行，保持唤醒",
            AutomationWakeMode.ShortKeepAwake => "短定时，保持唤醒",
            AutomationWakeMode.WakeTimerArmed => "已设置 S3 唤醒定时器",
            AutomationWakeMode.WakeGrace => "已唤醒，等待任务启动（最多 120 秒）",
            AutomationWakeMode.WakeTimerFailed => $"唤醒定时器设置失败（Win32 {status.Win32Error}）",
            AutomationWakeMode.Disabled => "已关闭",
            _ => "未连接或服务不支持自动化，仍监测会话工作",
        };
        var next = status.NextDueAt is { } due ? $"\n下次执行：{due.ToLocalTime():yyyy-MM-dd HH:mm:ss}" : "";
        var wake = status.WakeAt is { } at ? $"；提前唤醒：{at.ToLocalTime():yyyy-MM-dd HH:mm:ss}" : "";
        var policy = _acWakeTimerPolicy switch
        {
            WindowsWakeTimerPolicy.Enabled => "本机交流电源唤醒定时器：已启用",
            WindowsWakeTimerPolicy.Disabled => "本机交流电源唤醒定时器：已禁用。请在电源选项 → 高级设置 → 睡眠 → 允许使用唤醒定时器中启用。",
            WindowsWakeTimerPolicy.ImportantOnly => "本机交流电源唤醒定时器：仅限重要。FluentCode 定时器可能无法唤醒；请在电源高级设置中改为「启用」。",
            _ => "本机交流电源唤醒定时器：状态未知，请检查 Windows 电源高级设置。",
        };
        _automationWakeNote.Text = $"自动化唤醒：{mode}{next}{wake}\n{policy}\n需要硬件支持 S3，FluentCode 须在后台运行；不会主动让电脑睡眠，电池供电遵循 Windows 电源策略。";
    }

    private async void OnAutomationWakeToggled(object sender, RoutedEventArgs args)
    {
        if (_suppressUiEvents || _unloaded || _automationWakeToggle.IsOn == _settings.AutomationWakeFromSleepEnabled) return;
        bool enabled = _automationWakeToggle.IsOn;
        _automationWakeToggle.IsEnabled = false;
        try { await SaveAsync(settings => settings with { AutomationWakeFromSleepEnabled = enabled }); }
        finally { if (!_unloaded) ApplyAutomationWakeToUi(); }
    }

    private async void OnAutomationWakeNumberChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_suppressUiEvents || _unloaded || !double.IsFinite(args.NewValue)) return;
        int value = (int)Math.Round(args.NewValue);
        bool shortThreshold = ReferenceEquals(sender, _automationShortMinutes);
        if (value == (shortThreshold ? _settings.AutomationShortKeepAwakeMinutes : _settings.AutomationPreWakeSeconds)) return;
        sender.IsEnabled = false;
        try
        {
            await SaveAsync(settings => shortThreshold ? settings with { AutomationShortKeepAwakeMinutes = value }
                : settings with { AutomationPreWakeSeconds = value });
        }
        finally { if (!_unloaded) ApplyAutomationWakeToUi(); }
    }
}
