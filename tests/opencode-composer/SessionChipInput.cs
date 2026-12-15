using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;

internal static partial class Program
{
    /// <summary>Session chips in the input box: which paste becomes one, what is sent, and what stays out of typing.</summary>
    private static void SessionChipInput()
    {
        // ---- the paste rule: the whole clipboard is one session id or one session link
        var link = "opencode://session/" + SesA;
        Check(OpenCodeComposerChips.SingleSession(SesA) == (SesA, SesA) && OpenCodeComposerChips.SingleSession("  " + SesA + " \n") == (SesA, SesA),
            "a pasted session id, with or without blanks around it, names its session");
        Check(OpenCodeComposerChips.SingleSession(link) == (link, SesA) && OpenCodeComposerChips.SingleSession("\t" + link + "?from=chat#top\r\n") == (link + "?from=chat#top", SesA)
            && OpenCodeComposerChips.SingleSession("OpenCode://Session/" + SesB) == ("OpenCode://Session/" + SesB, SesB),
            "a pasted session link names its session and keeps every character it was pasted with");
        foreach (var plain in new[] { null, "", "  ", "看 " + SesA, SesA + " 好了", SesA + " " + SesB, SesA + "\n" + SesB, "/" + SesA, "`" + SesA + "`", SesA + "x", "ses_short",
            "https://example.com/" + SesA, "opencode://project/" + SesA, "opencode://session/" + SesA + "/x", "[会话](" + SesA + ")" })
            Check(OpenCodeComposerChips.SingleSession(plain) is null, "a paste that is more or other than one session stays text: " + plain);
        Check(OpenCodeComposerChips.SingleLink(SesA) is null && OpenCodeComposerChips.SingleLink(link) is null && OpenCodeLinkChipParser.Parse(link) is null
            && OpenCodeComposerChips.SingleSession("https://example.com/a") is null, "a web link and a session are never both: each paste has one reading");

        // ---- what is sent is what was pasted
        foreach (var pasted in new[] { SesA, link, link + "?from=chat" })
        {
            var chip = new OpenCodeComposerInlineToken(Guid.NewGuid(), OpenCodeComposerInlineKind.Link, pasted, "修复登录");
            var document = OpenCodeComposerDocument.Text("看这个 。").InsertToken(4, 0, chip);
            var sent = document.Serialize();
            Check(sent.Text == "看这个 " + pasted + "。" && sent.Contexts.Length == 0 && OpenCodeComposerDocument.Raw(chip) == pasted,
                "a session chip is sent as the text that was pasted, with nothing attached: " + pasted);
            Check(document.Replace(4, 1, pasted).Serialize().Text == sent.Text && document.Replace(4, 1, pasted).Objects.Count == 0,
                "turning the chip back into text leaves the same message");
        }

        // ---- the tooltip a chip shows in either place
        var server = new SessionTitleServer();
        var host = server.Host();
        server.Known[SesA] = " 修复\n登录 ";
        Check(host.Describe(SesA) == "修复 登录\n" + SesA && host.Describe(SesB) == SesB, "the tooltip is the title above the full id, or the id alone");
        Action none = () => { };
        host.Ask(SesB, none);
        server.Answer(SesB, null);
        Check(host.Describe(SesB) == OpenCodeSessionLinkHost.MissingText && server.Opened.Count == 0, "a session the server lacks says so; describing opens nothing");
        GC.KeepAlive(none);

        // ---- production wiring (source checks; the input box itself is not run here)
        var repo = Environment.GetEnvironmentVariable("FC_SPLASH_REPO")!;
        string Src(string relative) => File.ReadAllText(Path.Combine(repo, "src/FluentCode", relative));
        var editor = Src("Pages/OpenCode/OpenCodeComposerEditor.cs");
        var paste = editor[editor.IndexOf("private async Task PastePlainAsync(", StringComparison.Ordinal)..editor.IndexOf("internal bool ReplaceSelection(", StringComparison.Ordinal)];
        Check(paste.Contains("if (label is null && OpenCodeComposerChips.SingleSession(text) is { } named && SessionLabel?.Invoke(named.SessionId) is { } title)")
            && paste.Contains("(raw, label) = (named.Raw, OpenCodeLinkChipParser.Ellipsize(title));")
            && paste.Contains("new OpenCodeComposerInlineToken(Guid.NewGuid(), OpenCodeComposerInlineKind.Link, raw, label)")
            && paste.Contains("else ReplaceSelection(text);") && Regex.Matches(paste, @"\bStageDocument\(").Count == 1,
            "a pasted session takes the link chip's own paste transaction: one staged document, plain text when there is no chip");
        Check(Regex.Matches(editor, @"\bSessionLabel\b").Count == 2 && Regex.Matches(editor, @"\bSingleSession\b").Count == 1 && !editor.Contains("OpenCodeSessionLink"),
            "the editor reads a session only in its paste handler");
        var typing = new[] { "OpenCodeComposerEditor.Pointer.cs", "OpenCodeComposerEditor.ChipOverlay.cs", "OpenCodeComposerEditorSync.cs", "OpenCodeComposerDocument.cs",
            "OpenCodeComposerController.cs", "OpenCodeComposerController.Chips.cs", "OpenCodeComposerController.Slots.cs", "OpenCodeComposerNativeGeometry.cs",
            "OpenCodeComposerComposition.cs", "OpenCodeComposerCharTriggers.cs", "OpenCodeComposerInputPolicy.cs" };
        Check(typing.All(name => !Regex.IsMatch(Src("Pages/OpenCode/" + name), @"SessionLink|SingleSession|SessionLabel")),
            "typing, the caret, selection, composition, undo and the guarded writes know nothing of sessions: typed ids stay text");
        var view = Src("Pages/OpenCode/OpenCodeComposerView.cs");
        var chips = Src("Pages/OpenCode/OpenCodeComposerView.LinkChips.cs");
        Check(view.Contains("editor.SessionLabel = id => SessionLinks?.Label(id);") && view.Contains("previous.SessionLabel = null;")
            && chips.Contains("internal OpenCodeSessionLinkHost? SessionLinks { get; set; }"),
            "an input box without a page that opens sessions makes no session chip");
        var released = chips[chips.IndexOf("private void OnChipPointerReleased(", StringComparison.Ordinal)..chips.IndexOf("private void OnChipPointerMoved(", StringComparison.Ordinal)];
        Check(released.Contains("if (_editor is not { } editor || _composing || !IsControlDown()) return;")
            && released.Contains("if (OpenCodeSessionLink.SessionId(token.Value) is { } session) SessionLinks?.Open(session);")
            && released.Contains("else _ = OpenCodeLinkChipView.OpenAsync(token.Value);"),
            "Ctrl+click opens the session through the host; a plain click still places the caret; nothing of a session reaches the browser");
        Check(chips.Contains("content = SessionLinks?.Describe(session) ?? session;") && Regex.Matches(chips, @"SessionLinks\?\.\w+").Select(match => match.Value)
            .OrderBy(call => call, StringComparer.Ordinal).SequenceEqual(new[] { "SessionLinks?.Describe", "SessionLinks?.Open" }),
            "the input box asks the host for a tooltip and to open, and never for a request to the server");
        var bitmap = Src("Pages/OpenCode/OpenCodeComposerBitmapCache.cs");
        Check(bitmap.Contains("internal const string SessionGlyph = \"\\u" + ((int)OpenCodeSessionLinkHost.Glyph[0]).ToString("X4") + "\";") && OpenCodeSessionLinkHost.Glyph.Length == 1
            && bitmap.Contains("else if (token.Kind == OpenCodeComposerInlineKind.Link && OpenCodeSessionLink.SessionId(token.Value) is { } session)")
            && bitmap.Contains("alt = (token.Label == OpenCodeSessionLink.ShortId(session) ? \"会话 \" : \"会话：\") + token.Label;")
            && bitmap.Contains("icon = new FontIcon { Glyph = SessionGlyph, FontSize = 14, Foreground = foreground,"),
            "the chip in the input box has the conversation chip's glyph in the text's colour, and the same spoken name");
        var menu = Src("Pages/OpenCodePage.ComposerContextMenu.cs");
        var menus = Src("Pages/OpenCodePage.SessionLinkMenus.cs");
        Check(menu.Contains("var linkItems = ComposerSessionItems(link, view) ?? (link is null || chip is null || view is null ?")
            && Regex.Matches(menus[menus.IndexOf("ComposerSessionItems(", StringComparison.Ordinal)..], "new\\(\"([^\"]+)\"").Select(match => match.Groups[1].Value)
                .SequenceEqual(new[] { "打开会话", "复制会话链接", "复制会话 ID", "转回文字", "删除" })
            && menus.Contains("if (link is null || view is null || OpenCodeSessionLink.SessionId(link.Url) is not { } session) return null;")
            && menus.Contains("() => _sessionLinks?.Open(session)) { Accelerator = \"Ctrl+单击\" }")
            && menus.Contains("OpenCodeLinkChipView.Copy(OpenCodeSessionLink.Write(session) ?? session);") && menus.Contains("OpenCodeLinkChipView.Copy(session);"),
            "the menu of a session chip in the input box: open, copy link, copy id, back to text, delete");
        Check(menus.Contains("if (_composerView is { } view) view.SessionLinks = _sessionLinks;") && !menus.Contains("SwitchToSessionAsync") && !Regex.IsMatch(menus, @"client\.\w+\(")
            && !menus.Contains("_sessionItems"), "the menus open and copy through what exists; they switch nothing and ask nothing by themselves");
    }

    /// <summary>Every place that copies a session's id also copies its link, and names the link first.</summary>
    private static void SessionLinkCopies()
    {
        RightPanelAccessibility();
        var repo = Environment.GetEnvironmentVariable("FC_SPLASH_REPO")!;
        string Src(string relative) => File.ReadAllText(Path.Combine(repo, "src/FluentCode", relative));
        Check(OpenCodeSessionLink.Write(SesA) == "opencode://session/" + SesA && OpenCodeSessionLink.Read(OpenCodeSessionLink.Write(SesA), out var back) == OpenCodeSessionLinkKind.Session
            && back == SesA && OpenCodeSessionLink.Write("ses target") is null && OpenCodeSessionLink.Write(null) is null,
            "the copied link is opencode://session/<id>, reads back as the same session, and is not written for anything that is not an id");

        // ---- Home: the row's menu
        var home = Src("Pages/OpenCode/OpenCodeHomeView.cs");
        var menu = home[home.IndexOf("return new OpenCodeContextCommand?[]", home.IndexOf("private FlyoutBase CreateSessionMenu(", StringComparison.Ordinal), StringComparison.Ordinal)..];
        menu = menu[..menu.IndexOf("};", StringComparison.Ordinal)];
        var entries = Regex.Matches(menu, @"Command\(OpenCodeHomeSessionAction\.(\w+), ""([^""]+)""[^\n]*").Select(match => match.Groups[2].Value + (match.Value.Contains("Row = true") ? " (row)" : "")).ToArray();
        Check(entries.SequenceEqual(new[] { "复制会话链接", "重命名 (row)", "复制 ID (row)", "删除 (row)", "取消归档", "归档此会话" })
            && menu.Contains("target?.Info.IsArchived == true"),
            "Home row menu: 复制会话链接 leads the list, 复制 ID stays in the bottom row: " + string.Join(" / ", entries));
        var homePage = Src("Pages/OpenCodePage.Home.cs") + Src("Pages/OpenCodePage.HomeActions.cs");
        Check(home.Contains("ProjectItem(ArchivedViewTag, \"已归档\", null, \"\\uE7B8\")")
            && home.Contains("OpenCodeHomeArchivedChip") && home.Contains("public bool IsArchivedSelected")
            && !home.Contains("_sessions.Footer") && !home.Contains("_archivedSessions") && !home.Contains("Expander"),
            "Home archive entrance is a native top-level project item/chip, never a footer or nested archived list");
        Check(homePage.Contains("_homeView.ArchivedSelected += async (_, e) => await SelectHomeArchivedAsync(e.Revision, e.Project);")
            && !homePage.Contains("_homeView.Search +=")
            && home.Contains("SessionRequested?.Invoke(this, new(_snapshot.Revision, row.Session))"),
            "only explicit archive selection lazily reads archive; archived center rows retain the normal session-open route");
        Check(homePage.Contains("var link = action == OpenCodeHomeSessionAction.CopyLink ? OpenCodeSessionLink.Write(sessionId) : null;")
            && homePage.Contains("data.SetText(link ?? sessionId!);") && homePage.Contains("link is null ? \"已复制会话 ID\" : \"已复制会话链接\"")
            && Regex.Matches(homePage, @"action is OpenCodeHomeSessionAction\.CopyId or OpenCodeHomeSessionAction\.CopyLink").Count == 2,
            "both Home copies take the same route and the same checks; neither waits for a busy session");

        // ---- the right panel: the id row and the link button beside it
        var panel = Src("Pages/OpenCode/OpenCodeRightPanelView.cs");
        Check(panel.Contains("AutomationProperties.SetAutomationId(CopyButton, \"OpenCodeRightPanelCopySessionId\");") && panel.Contains("AutomationProperties.SetName(CopyButton, \"复制会话 ID\");")
            && panel.Contains("AutomationProperties.SetAutomationId(LinkButton, \"OpenCodeRightPanelCopySessionLink\");") && panel.Contains("AutomationProperties.SetName(LinkButton, \"复制会话链接\");")
            && panel.Contains("ToolTipService.SetToolTip(LinkButton, \"复制会话链接\");") && panel.Contains("LinkButton.IsEnabled = OpenCodeSessionLink.IsId(session?.SessionId);")
            && panel.Contains("Children = { CopyButton, LinkButton },") && panel.Contains("Grid.SetColumn(LinkButton, 1);"),
            "the id row keeps its name, id and place; the link button stands beside it and is off without a session");
        var menus = Src("Pages/OpenCodePage.SessionLinkMenus.cs");
        var wired = menus[..menus.IndexOf("ComposerSessionItems(", StringComparison.Ordinal)];
        Check(Regex.Matches(wired, "new\\(\"([^\"]+)\"").Select(match => match.Groups[1].Value).SequenceEqual(new[] { "复制会话链接", "复制会话 ID" })
            && wired.Contains("panel.LinkButton.Click += OnRightPanelLinkClick;") && wired.Contains("new(\"复制会话 ID\", \"\\uE8C8\", CopyRightPanelSessionId),")
            && wired.Contains("|| _sessionMissing || _rightPanelMetadata is not { } view || OpenCodeSessionLink.Write(owner.SessionId) is not { } link) return;")
            && wired.Contains("if (_rightPanelDisplayedOwner is not { } owner || !IsCurrentInsightsBinding(owner) || _homeActive || _newSessionDraftActive"),
            "right panel: right-click on the id row offers the link first, then the id; the link is copied under the conditions the id is");
        var metadata = Src("Pages/OpenCodePage.RightPanelMetadata.cs");
        Check(metadata.Contains("data.SetText(owner.SessionId);") && metadata.Contains("\"已复制会话 ID\"") && !metadata.Contains("SessionLink"),
            "a click on the id row copies the id it shows, as before");
    }
}
