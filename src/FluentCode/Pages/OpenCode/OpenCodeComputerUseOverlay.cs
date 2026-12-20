using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.Appearance;
using FluentCode.Services.OpenCode.ComputerUse;
using Microsoft.UI.Dispatching;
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
        var dialog = ThemeResources.CreateDialog(root);
        dialog.Title = "允许此会话操控 Windows 应用？";
        dialog.Content = new TextBlock
            {
                Text = $"应用：{app.DisplayName}\nAUMID：{app.Aumid ?? "—"}\n可执行文件：{app.ExecutablePath ?? "—"}\n会话：{sessionId}\n\n允许后可读取应用内容、截取窗口及执行已获 OpenCode 许可的操作。",
                TextWrapping = TextWrapping.Wrap,
            };
        dialog.PrimaryButtonText = "仅本次会话允许";
        dialog.SecondaryButtonText = "记住并允许";
        dialog.CloseButtonText = "拒绝";
        dialog.DefaultButton = ContentDialogButton.Close;
        // The consent deadline can cancel on a worker; only the queue crosses that boundary.
        var dispatcher = DispatcherQueue.GetForCurrentThread() ?? root.Content?.DispatcherQueue;
        var closed = false;
        void HideIfOpen()
        {
            if (closed) return;
            try { dialog.Hide(); } catch (Exception) { /* The dialog may no longer be present. */ }
        }
        dialog.Closed += (_, _) => closed = true;
        dialog.Opened += (_, _) => { if (ct.IsCancellationRequested) HideIfOpen(); };
        using var cancel = ct.Register(() => dispatcher?.TryEnqueue(HideIfOpen));
        ContentDialogResult choice;
        try
        {
            ct.ThrowIfCancellationRequested();
            choice = await dialog.ShowAsync();
        }
        catch (COMException) { return OpenCodeCuaGrantDecision.Deny; }
        finally { closed = true; }
        ct.ThrowIfCancellationRequested();
        return choice switch
        {
            ContentDialogResult.Primary => OpenCodeCuaGrantDecision.AllowSession,
            ContentDialogResult.Secondary => OpenCodeCuaGrantDecision.AllowAlways,
            _ => OpenCodeCuaGrantDecision.Deny,
        };
    }
}
