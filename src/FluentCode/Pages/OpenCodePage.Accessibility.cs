using System;
using FluentCode.Pages.OpenCode;

namespace FluentCode.Pages;

public sealed partial class OpenCodePage
{
    // Separate from SessionTitleChanged: its payload remains the unformatted session title.
    internal event Action? WindowContextChanged;
    internal string CurrentSessionWindowTitle => OpenCodeAccessibilityText.FormatWindowTitle(
        _settingsSurfaceShown ? "设置" : CurrentSessionTitle, CurrentSessionWorkspaceDirectory);

    internal string? CurrentSessionWorkspaceDirectory
    {
        get
        {
            if (_settingsSurfaceShown || _homeActive || _newSessionDraftActive || _sessionMissing
                || _activeTabSessionId is not { } id) return null;
            return IsSameMessageBinding(id, _messageBinding?.Directory)
                ? _messageBinding!.Directory : KnownSessionDirectory(id);
        }
    }
}
