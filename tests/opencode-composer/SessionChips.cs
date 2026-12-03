using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;

internal static partial class Program
{
    /// <summary>The server as a session chip's host sees it: every question is recorded and answered by hand.</summary>
    private sealed class SessionTitleServer
    {
        internal readonly List<string> Asked = new();
        internal readonly Dictionary<string, TaskCompletionSource<string?>> Open = new();
        internal readonly Dictionary<string, string> Known = new();
        internal readonly List<string> Opened = new();
        internal object? Connection = new();
        internal DateTimeOffset Now = new(2026, 11, 17, 8, 0, 0, TimeSpan.Zero);
        internal int Running => Open.Count;

        internal OpenCodeSessionLinkHost Host() => new(() => Connection, id => Known.GetValueOrDefault(id), Read, Opened.Add, () => Now);

        private Task<string?> Read(string id)
        {
            Asked.Add(id);
            return (Open[id] = new TaskCompletionSource<string?>()).Task;
        }

        internal void Answer(string id, string? title) { Open.Remove(id, out var question); question!.SetResult(title); }
        internal void Fail(string id, Exception error) { Open.Remove(id, out var question); question!.SetException(error); }
    }

    private static string Ses(int n) => "ses_" + n.ToString("D26");

    private static void SessionLinkTitles()
    {
        // ---- what the page knows comes first and costs nothing
        var server = new SessionTitleServer();
        var host = server.Host();
        server.Known[SesA] = "修复登录";
        var calls = 0;
        Action counted = () => calls++;
        host.Ask(SesA, counted);
        Check(host.Info(SesA) == ("修复登录", false) && host.Label(SesA) == "修复登录" && server.Asked.Count == 0 && calls == 0,
            "a session the page knows shows its title and the server is not asked");
        server.Known[SesB] = "";
        Check(host.Info(SesB) == ("", false) && host.Label(SesB) == "ses_0123…EFGHIJ" && OpenCodeSessionLinkHost.Label(SesB, null) == "ses_0123…EFGHIJ",
            "an untitled or unknown session shows the short form of its id");
        Check(OpenCodeSessionLinkHost.Label(SesA, "  多行\n标题\t 结尾 ") == "多行 标题 结尾" && OpenCodeSessionLinkHost.Label(SesA, " \n ") == "ses_e1bc…9OqQ2m",
            "a title is one line on a chip; a blank title is no title");

        // ---- each id once, two requests at a time, in the order the chips came on screen
        server = new SessionTitleServer();
        host = server.Host();
        var answered = new List<int>();
        var listeners = Enumerable.Range(0, 6).Select(n => (Action)(() => answered.Add(n))).ToArray();
        for (var n = 0; n < 6; n++) host.Ask(Ses(n), listeners[n]);
        Check(server.Asked.SequenceEqual(new[] { Ses(0), Ses(1) }) && server.Running == 2, "six chips on screen: two requests are under way, four wait");
        host.Ask(Ses(0), listeners[0]);
        host.Ask(Ses(3), listeners[3]);
        Check(server.Asked.Count == 2, "a chip that comes on screen again does not ask again while its question is open");
        Check(host.Info(Ses(0)) == (null, false) && host.Label(Ses(0)) == OpenCodeSessionLink.ShortId(Ses(0)), "until the answer is there the chip keeps the short id");
        server.Answer(Ses(0), "第一个");
        Check(answered.SequenceEqual(new[] { 0 }) && host.Info(Ses(0)) == ("第一个", false) && server.Asked.SequenceEqual(new[] { Ses(0), Ses(1), Ses(2) }) && server.Running == 2,
            "an answer updates its chip and lets the next question start");
        server.Answer(Ses(1), null);
        Check(host.Info(Ses(1)) == (null, true) && answered.SequenceEqual(new[] { 0, 1 }) && server.Running == 2, "a session the server does not have is marked as missing");
        server.Answer(Ses(2), "");
        server.Fail(Ses(3), new InvalidOperationException("no answer"));
        Check(host.Info(Ses(2)) == ("", false) && host.Info(Ses(3)) == (null, false) && answered.SequenceEqual(new[] { 0, 1, 2, 3 }),
            "an untitled session and a failed request both leave the short id; a failure is silent and does not call the session missing");
        server.Fail(Ses(4), new OperationCanceledException());
        Check(answered.SequenceEqual(new[] { 0, 1, 2, 3 }) && host.Info(Ses(4)) == (null, false), "a request cancelled with the page keeps no answer and tells no chip");
        server.Answer(Ses(5), "第六个");
        Check(server.Running == 0 && server.Asked.Count == 6 && server.Asked.Distinct().Count() == 6, "six ids, six requests, none twice");

        // ---- scrolling back does not ask again; "not there" and a failure are believed for five minutes only
        for (var n = 0; n < 6; n++) if (n != 4) host.Ask(Ses(n), listeners[n]);
        Check(server.Asked.Count == 6, "chips that come on screen again are served from the kept answers");
        host.Ask(Ses(4), listeners[4]);
        Check(server.Asked.Count == 7 && server.Asked[^1] == Ses(4), "only the cancelled question is asked again");
        server.Answer(Ses(4), "第五个");
        server.Now += OpenCodeSessionLinkHost.NoTitleKept - TimeSpan.FromSeconds(1);
        host.Ask(Ses(1), listeners[1]);
        host.Ask(Ses(3), listeners[3]);
        Check(server.Asked.Count == 7 && host.Info(Ses(1)).Missing, "within five minutes a missing session and a failure are not asked again");
        server.Now += TimeSpan.FromSeconds(2);
        Check(!host.Info(Ses(1)).Missing, "after five minutes 'missing' is no longer believed");
        host.Ask(Ses(1), listeners[1]);
        host.Ask(Ses(3), listeners[3]);
        host.Ask(Ses(0), listeners[0]);
        Check(server.Asked.Skip(7).SequenceEqual(new[] { Ses(1), Ses(3) }), "then both are asked once more; a title that was found is kept");
        server.Answer(Ses(1), "回来了");
        server.Answer(Ses(3), "也回来了");
        Check(host.Info(Ses(1)) == ("回来了", false) && host.Info(Ses(3)) == ("也回来了", false), "a later answer replaces the old one");

        // ---- a chip that is gone is not kept alive by its question
        server = new SessionTitleServer();
        host = server.Host();
        var weak = AskAndDrop(host, Ses(1));
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Check(!weak.TryGetTarget(out _), "the host holds a chip's callback weakly: a chip that left the tree can be collected while its question is open");
        server.Answer(Ses(1), "晚到");
        Check(host.Info(Ses(1)) == ("晚到", false), "the late answer is still kept for the next chip of that session");

        // ---- no connection: nothing is asked; another connection: nothing of the old one is believed
        server = new SessionTitleServer { Connection = null };
        host = server.Host();
        host.Ask(SesA, counted);
        Check(server.Asked.Count == 0 && host.Info(SesA) == (null, false), "while disconnected no request is made");
        server.Connection = new object();
        host.Ask(SesA, counted);
        host.Ask(SesB, counted);
        server.Answer(SesA, "旧服务器上的标题");
        Check(host.Info(SesA) == ("旧服务器上的标题", false) && server.Running == 1, "connected: asked and answered");
        var before = calls;
        server.Connection = new object();
        Check(host.Info(SesA) == (null, false), "answers belong to one connection: after another one is there they are gone");
        server.Answer(SesB, "迟到的旧答案");
        Check(host.Info(SesB) == (null, false) && calls == before, "an answer from the earlier connection is dropped and tells no chip");
        host.Ask(SesA, counted);
        host.Ask(SesB, counted);
        Check(server.Asked.Count == 4 && server.Running == 2, "the new connection is asked afresh, again two at a time");

        // ---- bounds: a long conversation full of ids neither queues without end nor keeps answers without end
        server = new SessionTitleServer();
        host = server.Host();
        var keep = new List<Action>();
        for (var n = 0; n < 200; n++) { Action none = () => { }; keep.Add(none); host.Ask(Ses(n), none); }
        Check(server.Asked.Count == OpenCodeSessionLinkHost.MaxRunning, "two hundred chips at once: still two requests");
        var most = 0;
        for (var guard = 0; guard < 1000 && server.Running > 0; guard++)
        {
            most = Math.Max(most, server.Running);
            server.Answer(server.Open.Keys.First(), "t");
        }
        Check(most == OpenCodeSessionLinkHost.MaxRunning && server.Asked.Count == OpenCodeSessionLinkHost.MaxRunning + OpenCodeSessionLinkHost.MaxWaiting
            && server.Asked.Distinct().Count() == server.Asked.Count,
            "never more than two at a time; the waiting list holds 64, the questions that fell out of it were never sent: " + server.Asked.Count);
        for (var n = 1000; n < 1000 + OpenCodeSessionLinkHost.MaxAnswers + 40; n++)
        {
            host.Ask(Ses(n), keep[0]);
            server.Answer(Ses(n), "t" + n);
        }
        Check(host.Info(Ses(1000)).Title is null && host.Info(Ses(1039)).Title is null && host.Info(Ses(1040)).Title == "t1040"
            && host.Info(Ses(1000 + OpenCodeSessionLinkHost.MaxAnswers + 39)).Title is not null, "at most 256 answers are kept; the oldest go first");
        GC.KeepAlive(keep);
        GC.KeepAlive(listeners);

        // ---- opening goes to the page, with the id and nothing else
        host.Open(SesA);
        Check(server.Opened.SequenceEqual(new[] { SesA }), "a chip's click hands the session's id to the page");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference<Action> AskAndDrop(OpenCodeSessionLinkHost host, string id)
    {
        var box = new object();
        Action callback = () => GC.KeepAlive(box);
        host.Ask(id, callback);
        return new WeakReference<Action>(callback);
    }

    private static async Task SessionLinkRoots()
    {
        static OpenCodeSessionInfo Info(string id, string? parent) => new() { Id = id, ParentId = parent };
        var sessions = new Dictionary<string, OpenCodeSessionInfo?>();
        var reads = new List<string>();
        Task<OpenCodeSessionInfo?> Read(string id) { reads.Add(id); return Task.FromResult(sessions.GetValueOrDefault(id)); }
        async Task<string?> Root(OpenCodeSessionInfo from) { reads.Clear(); return await OpenCodeSessionLinkHost.RootOfAsync(from, Read); }

        Check(await Root(Info(Ses(0), null)) == Ses(0) && reads.Count == 0, "a session without a parent is its own root; nothing is read");
        sessions[Ses(0)] = Info(Ses(0), null);
        sessions[Ses(1)] = Info(Ses(1), Ses(0));
        Check(await Root(Info(Ses(1), Ses(0))) == Ses(0) && reads.SequenceEqual(new[] { Ses(0) }), "a subagent's session: its parent is read and is the root");
        Check(await Root(Info(Ses(2), Ses(1))) == Ses(0) && reads.SequenceEqual(new[] { Ses(1), Ses(0) }), "a subagent of a subagent: parents are read up to the root");
        Check(await Root(Info(Ses(3), Ses(9))) is null, "a parent the server does not have: the root is not known");
        sessions[Ses(9)] = Info(Ses(8), null);
        Check(await Root(Info(Ses(3), Ses(9))) is null, "an answer about another session is not believed");
        sessions[Ses(4)] = Info(Ses(4), Ses(5));
        sessions[Ses(5)] = Info(Ses(5), Ses(4));
        Check(await Root(Info(Ses(4), Ses(5))) is null && reads.Count == 1, "a chain that returns to itself ends before any session is read twice");
        Check(await Root(Info(Ses(6), Ses(6))) is null && reads.Count == 0, "a session that names itself as its parent has no root");
        Check(await Root(Info(Ses(6), "")) is null && await Root(Info(Ses(6), "../x")) is null && await Root(Info("", null)) is null && reads.Count == 0,
            "a parent or a session that is not an id is never asked for");
        for (var n = 20; n < 40; n++) sessions[Ses(n)] = Info(Ses(n), n == 39 ? null : Ses(n + 1));
        Check(await Root(Info(Ses(39 - OpenCodeSessionLinkHost.MaxParents), Ses(40 - OpenCodeSessionLinkHost.MaxParents))) == Ses(39)
            && reads.Count == OpenCodeSessionLinkHost.MaxParents, "eight parents above the session are followed");
        Check(await Root(Info(Ses(38 - OpenCodeSessionLinkHost.MaxParents), Ses(39 - OpenCodeSessionLinkHost.MaxParents))) is null
            && reads.Count == OpenCodeSessionLinkHost.MaxParents, "a ninth is not: the walk is bounded");
    }

    private static void SessionLinkPreview()
    {
        var link = "opencode://session/" + SesA;
        static string Title(string id) => id == SesA ? "修复登录" : OpenCodeSessionLink.ShortId(id);
        const string pull = "https://github.com/sst/opencode/pull/4821";
        var pullLabel = OpenCodeLinkChipParser.Parse(pull)!.Label;
        foreach (var (text, expected, note) in new[]
        {
            (SesA, "修复登录", "an id alone"),
            ("从" + SesA + "恢复", "从 修复登录 恢复", "an id glued to Chinese on both sides"),
            ("看 " + link + " 谢谢", "看 修复登录 谢谢", "a link with spaces around it"),
            ("看" + link + "?message=msg_1。", "看 修复登录。", "a link with a query: the query is not shown"),
            (SesA + "，" + SesB, "修复登录，ses_0123…EFGHIJ", "two sessions, the second without a title"),
            ("读 `" + SesA + "` 再说", "读 修复登录 再说", "an inline code span that is exactly one id"),
            ("读 `" + link + "` 再说", "读 修复登录 再说", "an inline code span that is exactly one link"),
            ("读 `id=" + SesA + "` 再说", "读 `id=" + SesA + "` 再说", "any other inline code stays code"),
            ("```\n" + SesA + "\n```", "```\n" + SesA + "\n```", "a fenced block stays code"),
            ("读[这个会话](" + SesA + ")再说", "读 这个会话 再说", "a Markdown link to an id reads as its own words"),
            ("读 [这个会话](/" + SesA + ")", "读 这个会话", "the same with one leading slash"),
            ("读 [这个会话](" + link + ")", "读 这个会话", "a Markdown link to a session link"),
            ("读 [" + SesA + "](" + SesA + ")", "读 修复登录", "a Markdown link whose words are the id itself reads as the session's label"),
            ("读 [](" + SesA + ")", "读 修复登录", "a Markdown link without words"),
            ("![图](" + SesA + ")", "![图](修复登录)", "an image is not a link to a session; the id in it is still an id"),
            ("读 [文档](https://example.com/s?session=" + SesA + ")", "读 文档 (example.com/s)", "an id inside a web address belongs to the address"),
            ("对比" + pull + "和" + SesA, "对比 " + pullLabel + " 和 修复登录", "a web link and a session side by side"),
            ("/tmp/" + SesA + ".json", "/tmp/" + SesA + ".json", "a path stays a path"),
            ("没有会话", "没有会话", "nothing to replace"),
        })
        {
            var shown = OpenCodeLinkChipParser.PreviewText(text, Title);
            Check(shown == expected, "preview, " + note + ": [" + shown + "], expected [" + expected + "]");
        }
        // Without the function (every place that does not show session chips) nothing changes.
        foreach (var text in new[] { SesA, "从" + SesA + "恢复", "看 " + link, "读 `" + SesA + "`", "读 [这个会话](" + SesA + ")", "对比" + pull + "和" + SesA })
            Check(OpenCodeLinkChipParser.PreviewText(text) == OpenCodeLinkChipParser.PreviewText(text.Replace(SesA, "ses_x")).Replace("ses_x", SesA),
                "without a session label the preview treats an id as any other word: " + text);

        // ---- the tail of text that may still grow
        static string? Tail(string? source, bool complete = false, string? settled = null) => OpenCodeSessionLinkHost.PendingTail(source, complete, settled);
        Check(Tail("看 " + SesA) == SesA && Tail("看 " + link) == SesA, "a session named at the very end of streaming text waits: one more character could make it something longer");
        Check(Tail("看 " + SesA + " ") is null && Tail("看 " + SesA + "。") is null && Tail(SesA + " 然后") is null && Tail("没有") is null && Tail(null) is null && Tail("") is null,
            "a session followed by anything, or no session, does not wait");
        Check(Tail("看 " + SesA, complete: true) is null && Tail("看 " + SesA, settled: "看 " + SesA) is null && Tail("看 " + SesA, settled: "看 ") == SesA,
            "finished text, and text that sat idle unchanged, have nothing waiting");
    }

    private static void SessionChipSources()
    {
        var repo = Environment.GetEnvironmentVariable("FC_SPLASH_REPO")!;
        string Src(string relative) => File.ReadAllText(Path.Combine(repo, "src/FluentCode", relative));
        static string Squeeze(string code) => Regex.Replace(code, @"\s+", " ");
        var links = Src("Pages/OpenCode/OpenCodeLinkChipView.cs");
        var chip = Src("Pages/OpenCode/OpenCodeLinkChipView.Session.cs");

        // ---- one family: the session chip's box is the link chip's, number for number
        static string Between(string code, string from, string to) { var start = code.IndexOf(from, StringComparison.Ordinal); return Squeeze(code[start..code.IndexOf(to, start, StringComparison.Ordinal)]); }
        var linkButton = Between(links[links.IndexOf("internal static Button CreateTranscriptChip", StringComparison.Ordinal)..], "var button = new Button", "void Paint(bool forDark)");
        var sessionButton = Between(chip, "var button = new Button", "void Paint(bool forDark)");
        Check(linkButton == sessionButton && linkButton.Contains("Padding = new Thickness(4, 0, 6, 0)") && linkButton.Contains("CornerRadius = new CornerRadius(4)"),
            "the session chip's button has the link chip's padding, corner, border and alignment: " + sessionButton);
        foreach (var same in new[]
        {
            "VerticalAlignment = VerticalAlignment.Center, TextLineBounds = TextLineBounds.Full };",
            "var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, -1, 0, -1) };",
            "AlignInline(button, label, icon);",
            "var (fill, stroke, _) = Colors(forDark);",
            "[\"ButtonBackgroundPointerOver\"] = new SolidColorBrush(hover), [\"ButtonBackgroundPressed\"] = new SolidColorBrush(hover),",
            "button.Background = ThemeBrush(\"SystemColorWindowColorBrush\", Windows.UI.Color.FromArgb(255, 0, 0, 0));",
            "button.BorderBrush = ThemeBrush(\"SystemColorWindowTextColorBrush\", Windows.UI.Color.FromArgb(255, 255, 255, 255));",
        })
            Check(links.Contains(same) && chip.Contains(same), "both chips are built with: " + same);
        Check(chip.Contains("FontSize = 14, Width = 14, Height = 14") && links.Contains("FontSize = 14, Width = 14, Height = 14, Foreground = foreground"),
            "the session glyph is drawn at the link icon's size");
        Check(Regex.Matches(chip, @"\bFollowTheme\(button, look, Paint\)").Count == 1 && !chip.Contains("NeutralIconBrush") && !chip.Contains("Foreground"),
            "the session chip follows its element's theme; its glyph and label take the text colour by themselves");

        // ---- what it says and does
        Check(OpenCodeSessionLinkHost.Glyph == "\uE8F2" && OpenCodeSessionLinkHost.MissingText == "当前服务器上没有这个会话", "the session glyph and the wording for a session this server lacks");
        Check(chip.Contains("button.Click += (_, _) => host.Open(sessionId);") && !chip.Contains("OpenAsync(") && !chip.Contains("Launcher"),
            "a click opens the session in the page; a session chip never reaches the browser or the shell");
        var menu = Regex.Matches(chip, "menu\\.Items\\.Add\\(Item\\(\"([^\"]+)\"").Select(match => match.Groups[1].Value).ToArray();
        Check(menu.SequenceEqual(new[] { "打开会话", "复制会话链接", "复制会话 ID" }) && chip.Contains("Copy(OpenCodeSessionLink.Write(sessionId) ?? sessionId)") && chip.Contains("() => Copy(sessionId)"),
            "the chip's menu: " + string.Join(" / ", menu));
        Check(chip.Contains("(titled ? \"会话：\" : \"会话 \") + label.Text") && chip.Contains("content.Opacity = missing && !hc ? 0.6 : 1;")
            && chip.Contains("ToolTipService.SetToolTip(button, host.Describe(sessionId));")
            && chip.Contains("AutomationProperties.SetAutomationId(button, \"OpenCodeSessionChip\");"),
            "screen-reader name, the quieter look and the tooltip of a missing session, the automation id");
        Check(chip.Contains("button.Loaded += (_, _) => { show(); host.Ask(sessionId, show); };") && !chip.Contains("EffectiveViewportChanged") && !Regex.IsMatch(chip, @"\bstatic\s+(readonly\s+)?[A-Z]\w*<"),
            "the title is asked for when the chip enters the tree, and the file holds nothing static");

        // ---- where session chips are switched on, and nowhere else
        var presenter = Src("Pages/OpenCode/OpenCodeRichTextPresenter.cs");
        var conversation = Src("Pages/OpenCode/OpenCodeConversationView.cs");
        var queue = Src("Pages/OpenCode/OpenCodeQueuedPromptsView.cs");
        Check(presenter.Contains("internal OpenCodeSessionLinkHost? SessionLinks { get; set; }")
            && presenter.Contains("var pendingSession = _nativeUiSandbox || SessionLinks is null ? null")
            && presenter.Contains("if (context.Sessions is { } sessions)") && presenter.Contains("var links = _chips?.Sessions is null ? null : new List<IElement>();")
            && presenter.Contains("case \"a\" when !inCode && _chips is { Sessions: { } host } rendering")
            && presenter.Contains("if (!inCode && _chips is { Sessions: { } named } chips && OpenCodeSessionLink.SessionId(element.TextContent) is { } session)"),
            "a presenter without a host renders exactly as before: every session branch asks for the host first");
        var setters = Directory.EnumerateFiles(Path.Combine(repo, "src/FluentCode"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !path.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
            .SelectMany(path => Regex.Matches(File.ReadAllText(path), @"\bSessionLinks = (\w+)").Select(match => Path.GetFileName(path) + ":" + match.Groups[1].Value))
            .OrderBy(entry => entry, StringComparer.Ordinal).ToArray();
        Check(setters.SequenceEqual(new[]
            {
                "OpenCodeConversationView.cs:SessionLinks", "OpenCodeConversationView.cs:SessionLinks", "OpenCodeConversationView.cs:SessionLinks",
                "OpenCodePage.ConversationViews.cs:_sessionLinks",
                "OpenCodePage.SessionLinkMenus.cs:_sessionLinks", "OpenCodePage.SessionLinks.cs:_sessionLinks", "OpenCodePage.SessionLinks.cs:_sessionLinks",
                "OpenCodeQueuedPromptsView.cs:SessionLinks",
            }),
            "session chips are on for a user's bubble, a pending bubble, an assistant's text, a queued row and the page's input box, and for nothing else: " + string.Join(", ", setters));
        Check(conversation.Contains("TextIsComplete = true, SessionLinks = SessionLinks };") && conversation.Contains("row.Presenter.SessionLinks = SessionLinks;")
            && conversation.Contains("var presenter = new OpenCodeRichTextPresenter { SessionLinks = SessionLinks };\n                presenter.Render(part.Text, OpenCodeRichTextStyle.Body);".Replace("\n", conversation.Contains("\r\n") ? "\r\n" : "\n"))
            && queue.Contains("TextIsComplete = true, SessionLinks = SessionLinks };") && queue.Contains("OpenCodeLinkChipParser.PreviewText(rows[0].Text,"),
            "the three conversation presenters and the queue row take the host before they render; the queue header shows labels");

        // ---- the page: answers never enter the session list, and one function opens
        var page = Src("Pages/OpenCodePage.SessionLinks.cs");
        Check(!Regex.IsMatch(page, @"_sessionItems\s*\[[^\]]*\]\s*=") && !Regex.IsMatch(page, @"_sessionItems\.(Add|TryAdd|Remove|Clear)\b") && !page.Contains("InsertSessionItemFirst")
            && !page.Contains("_sessionCatalog") && !page.Contains("EnterSessionCatalogReadAsync") && !page.Contains("_sessionTitles") && !page.Contains("_tabRestore"),
            "nothing a chip learns is written to the session list, its paging, the title table or the saved tabs");
        Check(Regex.Matches(page, @"client\.\w+\(").Select(match => match.Value).SequenceEqual(new[] { "client.GetSessionInfoAsync(" }),
            "the only request a session link makes by itself is GET api/session/{id}");
        Check(page.Contains("KnownSessionTitle, ReadSessionTitleAsync, id => _ = OpenSessionLinkAsync(id));")
            && page.Contains("source.RevocationToken, _pageCts?.Token ?? CancellationToken.None") && page.Contains("() => _pageActive && _source is { IsRevoked: false } ? _client : null"),
            "chips ask and open through the page; a lookup ends with the page or the connection");
        Check(page.Contains("var lookup = await LookupTabSessionAsync(root);") && Regex.Matches(page, @"\bSwitchToSessionAsync\(").Count == 1
            && page.Contains("await SwitchToSessionAsync(sessionId, child is null ? null : CreateVerifiedParentTarget(child, sessionId), MirrorRootTab);")
            && page.Contains("MirrorSessionSelection(root, userInitiated: true);")
            && !page.Contains("NavigateToSessionAsync") && !page.Contains("CreateSession") && !page.Contains("Composer") && !page.Contains("Draft(") && !page.Contains("SendAsync"),
            "opening is one switch through the existing entry points: the root's tab, the child's way back; it creates nothing and writes no text");
        Check(page.Contains("OpenCodeSessionLinkHost.MissingText") && page.Contains("if (info is null)") && page.Contains("OpenCodeSessionLinkHost.RootOfAsync(info, ReadLinkedSessionAsync)"),
            "a session the server lacks opens nothing and says so; a subagent's root is found by reading its parents");
        var main = Src("Pages/OpenCodePage.xaml.cs");
        Check(Regex.Matches(main, @"\bInitializeSessionLinks\(\);").Count == 1 && !main.Contains("_sessionLinks") && !main.Contains("OpenSessionLinkAsync"),
            "the page's main file gains one call line");
    }
}
