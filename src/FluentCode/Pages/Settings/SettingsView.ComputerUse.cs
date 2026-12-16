using System;
using System.Threading.Tasks;
using FluentCode.Services.OpenCode.ComputerUse;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode.Pages.Settings;

public sealed partial class SettingsView
{
    private readonly ToggleSwitch _cuaEnabled = new();
    private readonly ToggleSwitch _cuaSystemInput = new();
    private readonly StackPanel _cuaRemembered = new() { Spacing = SettingsCards.RowSpacing };
    private readonly Button _cuaRevokeAll = new() { Content = "全部撤销" };
    private bool _cuaSaving;

    private UIElement BuildComputerUseSection()
    {
        AutomationProperties.SetName(_cuaEnabled, "启用 Windows 桌面操控（CUA）");
        AutomationProperties.SetName(_cuaSystemInput, "允许前景系统键鼠输入");
        AutomationProperties.SetAutomationId(_cuaEnabled, "SettingsCuaEnabled");
        AutomationProperties.SetAutomationId(_cuaSystemInput, "SettingsCuaSystemInput");
        _cuaEnabled.Toggled += (_, _) => _ = SaveComputerUseAsync();
        _cuaSystemInput.Toggled += (_, _) => _ = SaveComputerUseAsync();
        _cuaRevokeAll.Click += (_, _) => RevokeComputerUseGrant(null);
        RefreshComputerUseGrants();
        return new StackPanel
        {
            Spacing = SettingsCards.GroupSpacing,
            Children =
            {
                SettingsCards.Group("Windows 桌面操控",
                    SettingsCards.Card("\uE7F4", "启用 Windows 桌面操控（CUA）",
                        "仅开放给已打开的根会话。操作仍须通过 OpenCode 权限及本机应用授权。", _cuaEnabled),
                    SettingsCards.Card("\uE765", "允许前景系统键鼠输入",
                        "允许 activate / show / launchApp / pressKey / sendKeyEvent / typeText / paste / scroll 及 useSystemInput: true。默认关闭，防止窗口被激活或抢占焦点。", _cuaSystemInput)),
                SettingsCards.Group("已记住的应用授权",
                    SettingsCards.Card("\uE74D", "撤销所有已记住的应用授权", "再次访问时须重新确认。", _cuaRevokeAll),
                    _cuaRemembered),
            },
        };
    }

    private void ApplyComputerUseToUi()
    {
        _cuaEnabled.IsOn = _settings.OpenCodeCuaEnabled;
        _cuaSystemInput.IsOn = _settings.OpenCodeCuaAllowSystemInput;
        _cuaEnabled.IsEnabled = !_cuaSaving;
        _cuaSystemInput.IsEnabled = !_cuaSaving && _cuaEnabled.IsOn;
    }

    private async Task SaveComputerUseAsync()
    {
        if (_suppressUiEvents || _cuaSaving) return;
        var enabled = _cuaEnabled.IsOn;
        var input = _cuaSystemInput.IsOn;
        _cuaSaving = true;
        _cuaEnabled.IsEnabled = _cuaSystemInput.IsEnabled = false;
        try { await SaveAsync(settings => settings with { OpenCodeCuaEnabled = enabled, OpenCodeCuaAllowSystemInput = input }); }
        finally
        {
            _cuaSaving = false;
            ApplySettingsToUi();
        }
    }

    private void OnComputerUseGrantsChanged(object? sender, EventArgs args)
        => RunOnUi(() => { if (!_unloaded) RefreshComputerUseGrants(); });

    private void RefreshComputerUseGrants()
    {
        _cuaRemembered.Children.Clear();
        try
        {
            var grants = OpenCodeCuaAppGrantStore.Shared.Remembered();
            _cuaRevokeAll.IsEnabled = grants.Count > 0;
            if (grants.Count == 0) _cuaRemembered.Children.Add(new TextBlock { Text = "没有已记住的应用授权。" });
            foreach (var app in grants)
            {
                var revoke = new Button { Content = "撤销" };
                AutomationProperties.SetName(revoke, "撤销 " + app.DisplayName);
                revoke.Click += (_, _) => RevokeComputerUseGrant(app);
                _cuaRemembered.Children.Add(SettingsCards.Card("\uE71B", app.DisplayName,
                    $"AUMID：{app.Aumid ?? "—"}\n可执行文件：{app.ExecutablePath ?? "—"}", revoke));
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            _cuaRevokeAll.IsEnabled = true;
            _cuaRemembered.Children.Add(new TextBlock { Text = "无法读取应用授权。可以撤销全部授权后重新授权。", TextWrapping = TextWrapping.Wrap });
        }
    }

    private void RevokeComputerUseGrant(OpenCodeCuaAppIdentity? app)
    {
        try
        {
            if (app is null) OpenCodeCuaAppGrantStore.Shared.RevokeAll();
            else OpenCodeCuaAppGrantStore.Shared.Revoke(app);
        }
        catch (Exception ex) when (ex is System.IO.IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        { ShowStatus(InfoBarSeverity.Error, "未能撤销应用授权", "无法写入本机应用授权文件。"); }
    }
}
