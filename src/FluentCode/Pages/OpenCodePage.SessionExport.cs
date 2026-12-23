using System;
using System.Threading.Tasks;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace FluentCode.Pages;

public sealed partial class OpenCodePage
{
    private bool _sessionExportPending;

    private async Task ExportSessionAsync(SessionTabEntry entry, bool markdown)
    {
        if (_sessionExportPending || !_pageActive || !SourceReady || _source is not { } source
            || _client is not { } client || !IsSessionExportTabCurrent(entry)
            || (Application.Current as App)?.OpenCodeOwnerWindow is not { } owner) return;
        _sessionExportPending = true;
        var revision = _sourceRevision;
        var generation = _sourceGeneration;
        using var operation = CreateOperationToken(source);
        var ct = operation.Token;
        bool Current() => !ct.IsCancellationRequested && _pageActive && !source.IsRevoked
            && ReferenceEquals(_source, source) && ReferenceEquals(_client, client)
            && revision == _sourceRevision && generation == _sourceGeneration && IsSessionExportTabCurrent(entry);
        try
        {
            // The picker and HWND initialization execute on the page's UI thread.
            var picker = new FileSavePicker
            {
                SuggestedFileName = OpenCodeSessionExportFormatter.SuggestedFileName(entry.LastTitle, entry.SessionId, markdown),
            };
            picker.FileTypeChoices.Add(markdown ? "Markdown" : "JSON", new[] { markdown ? ".md" : ".json" });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(owner));
            var file = await picker.PickSaveFileAsync();
            if (file is null || !Current()) return;
            Task<string>? pending = null;
            source.TryExecute(ct, () => { if (Current()) pending = client.ExportSessionAsync(entry.SessionId, ct: ct); });
            if (pending is null) return;
            var transfer = await pending;
            if (!Current()) return;
            var text = markdown ? OpenCodeSessionExportFormatter.Markdown(transfer) : OpenCodeSessionExportFormatter.Json(transfer);
            await FileIO.WriteTextAsync(file, text);
            if (Current()) Motion.ActionFeedback.Announce(entry.Item, markdown ? "已导出会话 Markdown" : "已导出会话 JSON");
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            // Never display HTTP response bodies, exception messages, credentials or transfer contents.
            if (Current()) ShowMessage(InfoBarSeverity.Error, "会话导出失败", "请检查连接与保存位置后重试。");
        }
        finally { _sessionExportPending = false; }
    }

    private bool IsSessionExportTabCurrent(SessionTabEntry entry)
        => _sessionTabs.TryGetValue(entry.SessionId, out var current) && ReferenceEquals(current, entry);
}
