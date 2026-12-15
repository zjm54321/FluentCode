using System;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.OpenCode.ComputerUse;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode.Pages.OpenCode;

/// <summary>Stock controls only: no code-only subclass of a styled WinUI control.</summary>
internal static class OpenCodeComputerUseOverlay
{
    internal static async Task<OpenCodeCuaGrantDecision> ConsentAsync(XamlRoot root, string sessionId,
        OpenCodeCuaAppIdentity app, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var airspace = NativeUiAirspace.Begin(root.Content);
        var dialog = new ContentDialog
        {
            XamlRoot = root, Title = "允许此会话操控 Windows 应用？",
            Content = new TextBlock
            {
                Text = $"应用：{app.DisplayName}\nAUMID：{app.Aumid ?? "—"}\n可执行文件：{app.ExecutablePath ?? "—"}\n会话：{sessionId}\n\n允许后可读取应用内容、截取窗口及执行已获 OpenCode 许可的操作。",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "仅本次会话允许", SecondaryButtonText = "记住并允许", CloseButtonText = "拒绝",
            DefaultButton = ContentDialogButton.Close,
        };
        using var cancel = ct.Register(() => root.Content.DispatcherQueue.TryEnqueue(dialog.Hide));
        var choice = await dialog.ShowAsync();
        ct.ThrowIfCancellationRequested();
        return choice switch
        {
            ContentDialogResult.Primary => OpenCodeCuaGrantDecision.AllowSession,
            ContentDialogResult.Secondary => OpenCodeCuaGrantDecision.AllowAlways,
            _ => OpenCodeCuaGrantDecision.Deny,
        };
    }
}
