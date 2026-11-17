using System;
using System.Linq;
using FluentCode.Services.OpenCode;

internal static partial class Program
{
    // The id from the owner's request, and a second one of the same shape.
    private const string SesA = "ses_e1bc90e51ffe7jwd31wg9OqQ2m";
    private const string SesB = "ses_0123456789abcdefABCDEFGHIJ";

    private static void SessionLinkGrammar()
    {
        static string Kind(string? link) => OpenCodeSessionLink.Read(link, out var id) switch
        {
            OpenCodeSessionLinkKind.Session => "session " + id,
            OpenCodeSessionLinkKind.Foreign => "foreign",
            _ => "invalid",
        };
        var link = "opencode://session/" + SesA;

        // ---- written: exactly one form, and only for an id that reads back
        Check(OpenCodeSessionLink.Write(SesA) == link && OpenCodeSessionLink.Write("ses_ABC") == "opencode://session/ses_ABC", "the link of a session is opencode://session/<id>");
        foreach (var id in new[] { SesA, SesB, "ses_a", "ses_a-b_c", "ses_" + new string('z', 64) })
            Check(OpenCodeSessionLink.Read(OpenCodeSessionLink.Write(id), out var back) == OpenCodeSessionLinkKind.Session && back == id, "written link reads back: " + id);
        foreach (var id in new[] { null, "", "ses_", "msg_1", "SES_ABC", "ses_a/b", "ses_a?x", "ses_a b", "ses_a%41", "ses_é", " ses_a", "ses_" + new string('z', 65) })
            Check(OpenCodeSessionLink.Write(id) is null && !OpenCodeSessionLink.IsId(id), "no link is written for: " + (id ?? "<null>"));

        // ---- read: scheme and host in any case, one id segment, query and fragment ignored
        foreach (var (text, expected) in new[]
        {
            (link, "session " + SesA),
            ("OPENCODE://SESSION/ses_ABC", "session ses_ABC"),
            ("Opencode://Session/ses_ABC", "session ses_ABC"),
            ("opencode://session/ses_ABC?message=msg_1", "session ses_ABC"),
            ("opencode://session/ses_ABC?server=https://other.example/&x=1", "session ses_ABC"),
            ("opencode://session/ses_ABC#top", "session ses_ABC"),
            ("opencode://session/ses_ABC?a=1#b/c", "session ses_ABC"),
            ("opencode://session/ses_ABC?", "session ses_ABC"),
            ("opencode://session/ses_ABC?标题=会话", "session ses_ABC"),
            ("opencode://session/ses_a-b_c", "session ses_a-b_c"),
            ("opencode://session/ses_" + new string('z', 64), "session ses_" + new string('z', 64)),
            // refused forms of a session link
            ("opencode://user@session/ses_ABC", "invalid"),
            ("opencode://user:pw@session/ses_ABC", "invalid"),
            ("opencode://@session/ses_ABC", "invalid"),
            ("opencode://session:80/ses_ABC", "invalid"),
            ("opencode://session:/ses_ABC", "invalid"),
            ("opencode://session/ses_ABC/", "invalid"),
            ("opencode://session/ses_ABC/x", "invalid"),
            ("opencode://session//ses_ABC", "invalid"),
            ("opencode://session/ses_%41BC", "invalid"),
            ("opencode://session/ses_AB%43", "invalid"),
            ("opencode://session/SES_ABC", "invalid"),
            ("opencode://session/ses_", "invalid"),
            ("opencode://session/ses_" + new string('z', 65), "invalid"),
            ("opencode://session/ses_ABC.json", "invalid"),
            ("opencode://session/ses_ABC:1", "invalid"),
            ("opencode://session/msg_1", "invalid"),
            ("opencode://session/", "invalid"),
            ("opencode://session", "invalid"),
            ("opencode://session?id=ses_ABC", "invalid"),
            ("opencode://session#ses_ABC", "invalid"),
            // blanks and control characters anywhere, also in the ignored part
            ("opencode://session/ses_ABC\n", "invalid"),
            (" opencode://session/ses_ABC", "invalid"),
            ("opencode://session/ses_A BC", "invalid"),
            ("opencode://session/ses_ABC?a=b c", "invalid"),
            ("opencode://session/ses_ABC?a=\u0000", "invalid"),
            ("opencode://session/ses_ABC#\u007f", "invalid"),
            ("opencode://session/ses_ABC?\u0085", "invalid"),
            ("opencode://console/authorized?window=\t1", "invalid"),
            // another shape of opencode: link is not a session link
            ("opencode://console/authorized?window=1", "foreign"),
            ("opencode://project/ses_ABC", "foreign"),
            ("opencode://sessions/ses_ABC", "foreign"),
            ("opencode://session.example/ses_ABC", "foreign"),
            ("opencode://session:x/ses_ABC", "foreign"),
            // a look-alike letter is not the ASCII letter: long s, dotted capital I, Kelvin sign
            ("opencode://\u017Fession/ses_ABC", "foreign"),
            ("OPENCODE://SESS\u0130ON/ses_ABC", "foreign"),
            ("opencode://se\u017F\u017Fion/ses_ABC", "foreign"),
            ("opencode:///session/ses_ABC", "foreign"),
            ("opencode:/session/ses_ABC", "foreign"),
            ("opencode:session/ses_ABC", "foreign"),
            ("opencode://", "foreign"),
            ("opencode:", "foreign"),
            // no other scheme is read
            ("openchamber://session/ses_ABC", "invalid"),
            ("fluentcode://session/ses_ABC", "invalid"),
            ("https://session/ses_ABC", "invalid"),
            ("xopencode://session/ses_ABC", "invalid"),
            ("opencod\u0435://session/ses_ABC", "invalid"),
            ("opencode", "invalid"),
            ("ses_ABC", "invalid"),
            ("", "invalid"),
        })
            Check(Kind(text) == expected, "read " + text + " => " + Kind(text) + ", expected " + expected);
        Check(Kind(null) == "invalid", "no link at all is invalid");
        var longest = link + "?" + new string('q', OpenCodeSessionLink.MaxLink - link.Length - 1);
        Check(longest.Length == 2048 && Kind(longest) == "session " + SesA && Kind(longest + "q") == "invalid"
            && Kind("opencode://console/" + new string('q', 2048)) == "invalid", "2048 characters are read, one more is not, whatever the link addresses");
        Check(OpenCodeSessionLink.DiagnosticCode(OpenCodeSessionLinkKind.Session) == "protocol-session"
            && OpenCodeSessionLink.DiagnosticCode(OpenCodeSessionLinkKind.Foreign) == "protocol-foreign"
            && OpenCodeSessionLink.DiagnosticCode(OpenCodeSessionLinkKind.Invalid) == "protocol-invalid", "diagnostics keep the kind of a link and nothing of the link");

        // ---- a whole text that names one session (paste, inline code span, Markdown link target)
        foreach (var (text, target, expected) in new (string?, bool, string?)[]
        {
            (SesA, false, SesA), ("  " + SesA + "\r\n", false, SesA), (link, false, SesA), (" " + link + "?message=msg_1 ", false, SesA),
            ("OPENCODE://SESSION/ses_ABC", false, "ses_ABC"),
            ("/" + SesA, false, null), ("/" + SesA, true, SesA), ("//" + SesA, true, null), ("/" + link, true, null), (SesA, true, SesA), (link, true, SesA),
            ("docs/" + SesA, true, null), (SesA + ".md", true, null), (SesA + "/", true, null),
            (SesA + " " + SesB, false, null), ("见 " + SesA, false, null), (SesA + "x", false, null), (SesA[..^1], false, null),
            ("ses_ABC", false, null), ("SES_" + SesA[4..], false, null), ("opencode://console/authorized", false, null), ("", false, null), (null, false, null),
        })
            Check(OpenCodeSessionLink.SessionId(text, target) == expected, "whole text " + (text ?? "<null>") + (target ? " as a link target" : "") + " => " + (expected ?? "<none>"));
        Check(OpenCodeSessionLink.IsBareId(SesA) && OpenCodeSessionLink.IsBareId(SesB) && !OpenCodeSessionLink.IsBareId("ses_ABC")
            && !OpenCodeSessionLink.IsBareId(SesA + "x") && !OpenCodeSessionLink.IsBareId(SesA[..^1] + "_") && !OpenCodeSessionLink.IsBareId(null), "a bare id is ses_ + 26 of 0-9A-Za-z");

        // ---- short form for a chip
        Check(OpenCodeSessionLink.ShortId(SesA) == "ses_e1bc…9OqQ2m" && OpenCodeSessionLink.ShortId("ses_ABC") == "ses_ABC"
            && OpenCodeSessionLink.ShortId("ses_0123456789ab") == "ses_0123456789ab" && OpenCodeSessionLink.ShortId("ses_0123456789abc") == "ses_0123…789abc",
            "a short id keeps the first eight and the last six characters");
    }

    private static void SessionLinkPlacement()
    {
        // What a text shows as session chips: "start:id" of every reference, in order.
        static string Found(string text) => string.Join(" ", OpenCodeSessionLink.Find(text).Select(r => r.Start + ":" + r.SessionId));
        static string One(int start, string id) => start + ":" + id;
        var link = "opencode://session/" + SesA;

        foreach (var (text, expected, note) in new[]
        {
            // ---- a bare id standing on its own
            (SesA, One(0, SesA), "start of text"),
            ("打开 " + SesA, One(3, SesA), "after a space"),
            ("打开" + SesA, One(2, SesA), "glued after Chinese"),
            (SesA + "这个会话", One(0, SesA), "glued before Chinese"),
            ("看" + SesA + "的进度", One(1, SesA), "Chinese on both sides"),
            ("세션" + SesA + "입니다", One(2, SesA), "Hangul on both sides"),
            (SesA + "," + SesB, One(0, SesA) + " " + One(31, SesB), "two ids separated by a comma"),
            (SesA + "，" + SesB, One(0, SesA) + " " + One(31, SesB), "two ids separated by a full-width comma"),
            (SesA + " " + SesB + "\n" + SesA, One(0, SesA) + " " + One(31, SesB) + " " + One(62, SesA), "space and line break"),
            ("(" + SesA + ")", One(1, SesA), "in brackets"),
            ("（" + SesA + "）", One(1, SesA), "in full-width brackets"),
            ("\"" + SesA + "\"", One(1, SesA), "in quotes"),
            ("“" + SesA + "”", One(1, SesA), "in curly quotes"),
            ("[" + SesA + "]", One(1, SesA), "in square brackets"),
            ("ID:" + SesA, One(3, SesA), "after a colon"),
            ("会话：" + SesA + "。", One(3, SesA), "after a full-width colon, before a full stop"),
            ("session=" + SesA, One(8, SesA), "after an equals sign that is not a query"),
            ("是这个吗?" + SesA, One(5, SesA), "after a half-width question mark in Chinese text"),
            (SesA + ".", One(0, SesA), "before the full stop of a sentence"),
            (SesA + ". Next", One(0, SesA), "before a full stop and a space"),
            (SesA + "?", One(0, SesA), "before a question mark"),
            (SesA + ":", One(0, SesA), "before a colon"),
            ("**" + SesA + "**", One(2, SesA), "inside Markdown emphasis marks"),
            // ---- part of something longer: stays text
            ("?session=" + SesA, "", "the value of a query"),
            ("a&id=" + SesA, "", "a later value of a query"),
            ("https://example.com/s?session=" + SesA, "", "inside the query of a web address"),
            ("https://example.com/" + SesA, "", "inside the path of a web address"),
            ("example.com/app#" + SesA, "", "inside the fragment of an address"),
            ("/tmp/" + SesA, "", "inside a path"),
            ("/tmp/session-" + SesA, "", "inside a path, after a hyphen"),
            ("C:\\logs\\" + SesA, "", "inside a Windows path"),
            ("logs/x:" + SesA, "", "glued to a path"),
            (SesA + "/messages", "", "a path segment followed by a slash"),
            (SesA + "\\x", "", "a path segment followed by a backslash"),
            (SesA + ".json", "", "a file name"),
            ("x" + SesA, "", "inside a longer identifier (letter before)"),
            ("my_" + SesA, "", "inside a longer identifier (underscore before)"),
            ("my-" + SesA, "", "inside a longer identifier (hyphen before)"),
            ("my." + SesA, "", "after a dot"),
            ("é" + SesA, "", "after a letter of another alphabet"),
            (SesA + "x", "", "27 characters"),
            (SesA[..^1], "", "25 characters"),
            (SesA[..^1] + " x", "", "25 characters before a space"),
            (SesA + "_1", "", "underscore after"),
            (SesA + "-1", "", "hyphen after"),
            (SesA + "é", "", "a letter of another alphabet after"),
            ("SES_" + SesA[4..], "", "upper-case prefix"),
            ("ses-" + SesA[4..], "", "hyphen instead of underscore"),
            ("ses_ABC", "", "too short to be an id without a link"),
            ("没有会话", "", "no id at all"),
            // ---- a session link
            (link, One(0, SesA), "a link at the start"),
            ("看" + link + "这个", One(1, SesA), "a link glued to Chinese"),
            ("链接:" + link, One(3, SesA), "a link after Chinese and a half-width colon"),
            ("open " + link + ".", One(5, SesA), "a link before a full stop"),
            ("(" + link + ")", One(1, SesA), "a link in brackets"),
            ("<" + link + ">", One(1, SesA), "a link in angle brackets"),
            (link + "，" + SesB, One(0, SesA) + " " + One(link.Length + 1, SesB), "a link, then a bare id"),
            (link + " " + link, One(0, SesA) + " " + One(link.Length + 1, SesA), "the same link twice"),
            ("OPENCODE://SESSION/ses_ABC", One(0, "ses_ABC"), "a link in upper case with a short id"),
            ("x " + link + "?message=msg_1 y", One(2, SesA), "a link with a query"),
            // ---- a link that is part of something longer, or refused: stays text, and so does the id inside it
            ("link:" + link, "", "a link after the name of another scheme"),
            ("x" + link, "", "a link glued to a word"),
            ("https://example.com/?next=" + link, "", "a link inside a web address"),
            (link + "/", "", "a link with a trailing slash"),
            (link + "/messages", "", "a link with a second segment"),
            (link + ".json", "", "a link glued to a file extension"),
            ("opencode://user@session/" + SesA, "", "a link with a user name"),
            ("opencode://session:80/" + SesA, "", "a link with a port"),
            ("opencode://console/" + SesA, "", "another opencode link"),
            ("opencode://\u017Fession/" + SesA, "", "a host with a look-alike letter"),
            ("openchamber://session/" + SesA, "", "another scheme"),
        })
            Check(Found(text) == expected, "placement, " + note + ": " + text + " => [" + Found(text) + "], expected [" + expected + "]");

        // The range of a link covers what is written, query included, and leaves closing punctuation outside.
        var withQuery = OpenCodeSessionLink.Find("x " + link + "?message=msg_1). y").Single();
        Check(withQuery.Start == 2 && withQuery.Length == link.Length + "?message=msg_1".Length && withQuery.End == 2 + withQuery.Length && withQuery.SessionId == SesA,
            "a link's range is the link as written; the query names nothing");
        Check(OpenCodeSessionLink.Find(SesA + "，" + SesB).All(r => r.Length == 30) && OpenCodeSessionLink.Find(null).Count == 0 && OpenCodeSessionLink.Find("").Count == 0,
            "a bare id's range is its 30 characters; no text, no references");
        // Many candidates in one unbroken run: every one is judged, none twice.
        var run = string.Join(",", Enumerable.Repeat(SesA, 400));
        Check(OpenCodeSessionLink.Find(run).Count == 400 && OpenCodeSessionLink.Find(run.Replace(',', '/')).Count == 0, "a long run of ids is read once each; the same run as a path has none");
    }
}
