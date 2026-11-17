using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode;

/// <summary>opencode: links opened through Windows: a session link goes to the OpenCode page, any other says so.</summary>
public sealed partial class MainWindow
{
    // Until the OpenCode page is loaded. One link: a newer one takes its place.
    private string? _heldSessionLink;

    internal void OpenLinkFromWindows(OpenCodeSessionLinkKind kind, string? sessionId)
    {
        if (_shellClosing) return;
        if (kind != OpenCodeSessionLinkKind.Session || sessionId is null)
        {
            ShowShellNotice(InfoBarSeverity.Informational, "未打开链接", OpenCodeSessionLink.Notice(kind) ?? string.Empty);
            return;
        }
        _heldSessionLink = sessionId;
        EnsureOpenCodePage();
        DeliverHeldSessionLink();
    }

    private void DeliverHeldSessionLink()
    {
        if (_shellClosing || !_openCodePageLoaded || _heldSessionLink is not { } sessionId
            || ContentFrame.Content is not Pages.OpenCodePage page) return;
        _heldSessionLink = null;
        page.RevealSessionSurface(); // The settings tab stays open; the session area comes to the front.
        page.OpenSessionLinkFromWindows(sessionId);
    }
}
