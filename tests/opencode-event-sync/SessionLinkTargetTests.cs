using System;
using System.Linq;
using System.Runtime.CompilerServices;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using FluentCode.Pages.OpenCode;

/// <summary>
/// A Markdown link whose target names a session, through the real Markdown conversion and the real sanitizer: which
/// shown links are given a session, and that no other target is ever read.
/// </summary>
internal static class SessionLinkTargetTests
{
    private const string SesA = "ses_e1bc90e51ffe7jwd31wg9OqQ2m", SesB = "ses_0123456789abcdefABCDEFGHIJ";

    [ModuleInitializer]
    internal static void Run()
    {
        var checks = 0;
        void Check(bool value, string name) { if (!value) throw new Exception("session link targets: " + name); checks++; }
        // "text=session" of every link the message shows; "-" for a link that names no session.
        static string Named(string markdown)
        {
            var (html, safe) = OpenCodeMarkdownTextPlan.Build(markdown);
            var parser = new HtmlParser();
            var shown = parser.ParseDocument("<!doctype html><html><body>" + safe + "</body></html>").QuerySelectorAll("a").ToList();
            if (shown.Any(link => link.Attributes.Length != 0)) throw new Exception("a shown link kept an attribute: " + markdown);
            var named = OpenCodeMarkdownTextPlan.SessionTargets(shown, parser.ParseDocument(html).QuerySelectorAll("a").ToList());
            return string.Join(" ", shown.Select((link, i) => link.TextContent + "=" + (named[i] ?? "-")));
        }
        foreach (var (markdown, expected, note) in new[]
        {
            ("[读这个会话](" + SesA + ")", "读这个会话=" + SesA, "a bare id as the target"),
            ("[读这个会话](/" + SesA + ")", "读这个会话=" + SesA, "a bare id after one slash"),
            ("[读这个会话](opencode://session/" + SesA + ")", "读这个会话=" + SesA, "a session link as the target"),
            ("[读这个会话](OPENCODE://SESSION/" + SesA + "?message=msg_1)", "读这个会话=" + SesA, "upper case and a query, which is ignored"),
            ("[读这个会话](opencode://session/" + SesA + " \"标题\")", "读这个会话=" + SesA, "a link with a title"),
            ("[**粗体**会话](" + SesA + ")", "粗体会话=" + SesA, "emphasis inside the link's words"),
            ("先看[甲](" + SesA + ")，再看[乙](opencode://session/" + SesB + ")。", "甲=" + SesA + " 乙=" + SesB, "two session links in one paragraph"),
            ("- [甲](" + SesA + ")\n- [文档](https://example.com/)\n- [乙](" + SesB + ")", "甲=" + SesA + " 文档=- 乙=" + SesB, "session links and a web link in a list: each keeps its own place"),
            ("| a |\n|---|\n| [甲](" + SesA + ") |", "甲=" + SesA, "inside a table cell"),
            ("[文档](https://example.com/s?session=" + SesA + ")", "文档=-", "a web address that carries an id names no session"),
            ("[文件](./logs/" + SesA + ".json)", "文件=-", "a relative path names no session"),
            ("[文件](//" + SesA + ")", "文件=-", "two slashes are an address, not an id"),
            ("[会话](" + SesA + "/messages)", "会话=-", "an id with a second segment"),
            ("[会话](opencode://session/" + SesA + "/)", "会话=-", "a session link with a trailing slash"),
            ("[会话](opencode://user@session/" + SesA + ")", "会话=-", "a session link with a user name"),
            ("[控制台](opencode://console/authorized?window=1)", "控制台=-", "another opencode link"),
            ("[会话](openchamber://session/" + SesA + ")", "会话=-", "another client's scheme"),
            ("[脚本](javascript:alert(1))", "脚本=-", "a script target"),
            ("[短](ses_ABC)", "短=-", "a short id is read only inside a link, never bare"),
            ("[短](opencode://session/ses_ABC)", "短=ses_ABC", "the same short id in a session link"),
            ("没有链接 " + SesA, "", "no Markdown link: nothing to name (the bare id is the text scanner's)"),
            ("`[代码](" + SesA + ")`", "", "inside inline code there is no link"),
            ("```\n[代码](" + SesA + ")\n```", "", "inside a fenced block there is no link"),
            ("<a href=\"" + SesA + "\">原始</a>", "原始=" + SesA, "a raw HTML link with such a target is the same reference, and still only navigates"),
        })
            Check(Named(markdown) == expected, note + ": [" + Named(markdown) + "], expected [" + expected + "]");

        // One for one, or not at all: a different number of links, or a link whose words changed, recovers nothing.
        static IElement Link(string html) => new HtmlParser().ParseDocument("<body>" + html + "</body>").QuerySelector("a")!;
        var shownLinks = new[] { Link("<a>甲</a>"), Link("<a>乙</a>") };
        Check(OpenCodeMarkdownTextPlan.SessionTargets(shownLinks, new[] { Link("<a href=\"" + SesA + "\">甲</a>") }).All(id => id is null),
            "fewer generated links than shown links: nothing is recovered");
        Check(OpenCodeMarkdownTextPlan.SessionTargets(shownLinks, new[] { Link("<a href=\"" + SesA + "\">甲</a>"), Link("<a href=\"" + SesB + "\">乙</a>"), Link("<a href=\"" + SesB + "\">丙</a>") }).All(id => id is null),
            "more generated links than shown links: nothing is recovered");
        Check(OpenCodeMarkdownTextPlan.SessionTargets(shownLinks, new[] { Link("<a href=\"" + SesA + "\">丙</a>"), Link("<a href=\"" + SesB + "\">乙</a>") }).SequenceEqual(new string?[] { null, SesB }),
            "a link whose words differ gets nothing; the one beside it keeps its own");
        Check(OpenCodeMarkdownTextPlan.SessionTargets(Array.Empty<IElement>(), Array.Empty<IElement>()).Count == 0, "no links, no answers");
        Console.WriteLine($"PASS session link targets: {checks} checks (real Markdown and sanitizer; bare id, slash id, session link, refusals, code, lists, tables, raw HTML, mismatches).");
    }
}
