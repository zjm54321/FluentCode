using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;

namespace FluentCode.Pages;

/// <summary>Session chips in the input box, and the menus that name a session.</summary>
public sealed partial class OpenCodePage
{
    private void InitializeSessionLinkMenus()
    {
        if (_composerView is { } view) view.SessionLinks = _sessionLinks;
    }

    /// <summary>
    /// The rows above the edit commands when the chip at the caret is a session's; null for any other chip. The same
    /// rows a session chip has in the conversation, then the two a link chip has here: back to text, delete.
    /// </summary>
    private OpenCodeContextCommand?[]? ComposerSessionItems(OpenCodeComposerLinkSpan? link, OpenCodeComposerView? view)
    {
        if (link is null || view is null || OpenCodeSessionLink.SessionId(link.Url) is not { } session) return null;
        return new OpenCodeContextCommand?[]
        {
            new("打开会话", "\uE8A7", () => _sessionLinks?.Open(session)) { Accelerator = "Ctrl+单击" },
            new("复制会话链接", "\uE71B", () => { OpenCodeLinkChipView.Copy(OpenCodeSessionLink.Write(session) ?? session); Motion.ActionFeedback.Announce(Composer, "已复制会话链接"); }),
            new("复制会话 ID", "\uE8C8", () => { OpenCodeLinkChipView.Copy(session); Motion.ActionFeedback.Announce(Composer, "已复制会话 ID"); }),
            new("转回文字", "\uE8E9", () => view.ConvertLinkToText(link)) { Enabled = !Composer.IsReadOnly && !_isComposing },
            new("删除", "\uE74D", () => view.DeleteLink(link)) { Enabled = !Composer.IsReadOnly && !_isComposing },
            null,
        };
    }
}
