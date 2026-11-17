using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace FluentCode.Pages.OpenCode;

/// <summary>Where a link points. Brands match the exact host only (<c>github.com.evil.io</c> is <see cref="Generic"/>).</summary>
internal enum OpenCodeLinkSite { Generic, Local, GitHub, GitLab, Gitee, Codeberg, Npm, Crates, PyPI, Mdn, StackOverflow, Wikipedia, Jira, Linear }

internal enum OpenCodeLinkKind { Page, Home, Owner, Repository, Issue, PullRequest, MergeRequest, Commit, File, Release, Package, Ticket }

/// <summary>
/// One recognised http(s) link. <see cref="Url"/> is the exact original text (what is sent and copied);
/// <see cref="Label"/> is the ≤32-character chip text; <see cref="DisplayUrl"/> is the hover-card address with
/// credentials and secret query values masked. Presentation only — never changes what the model receives.
/// </summary>
internal sealed record OpenCodeLinkChip(string Url, Uri Uri, OpenCodeLinkSite Site, OpenCodeLinkKind Kind, string Label,
    string Host, string DisplayUrl, bool HasCredentials, bool IsConfusable)
{
    internal string? Owner { get; init; }
    internal string? Repository { get; init; }
    internal string? Number { get; init; }
    internal bool IsForge => Site is OpenCodeLinkSite.GitHub or OpenCodeLinkSite.GitLab or OpenCodeLinkSite.Gitee or OpenCodeLinkSite.Codeberg;
    internal bool IsPrivate => Site == OpenCodeLinkSite.Local;

    /// <summary>Narrator name, e.g. “链接，GitHub issue，oh-my-opencode-slim 1591”.</summary>
    internal string AccessibleName => AccessibleNameWith(null);

    /// <summary>Narrator name with a live state, e.g. “链接，GitHub issue，oh-my-opencode-slim 1591，已关闭：Fix the build”.</summary>
    internal string AccessibleNameWith(string? status)
    {
        var site = OpenCodeLinkChipParser.SiteName(Site);
        var kind = Kind switch
        {
            OpenCodeLinkKind.Issue => " issue", OpenCodeLinkKind.PullRequest => " PR", OpenCodeLinkKind.MergeRequest => " MR",
            OpenCodeLinkKind.Commit => " 提交", OpenCodeLinkKind.File => " 文件", OpenCodeLinkKind.Release => " 版本",
            OpenCodeLinkKind.Repository => " 仓库", OpenCodeLinkKind.Owner => " 用户", _ => string.Empty,
        };
        var spoken = Label.Replace(" #", " ", StringComparison.Ordinal).Replace(" !", " ", StringComparison.Ordinal);
        return "链接，" + site + kind + "，" + spoken + (string.IsNullOrEmpty(status) ? string.Empty : "，" + status)
            + (IsConfusable ? "，警告：域名含易混淆字符" : string.Empty) + (HasCredentials ? "，包含用户名或令牌" : string.Empty);
    }
}

/// <summary>A link occurrence in plain text: UTF-16 start/length of the exact URL text.</summary>
internal readonly record struct OpenCodeLinkMatch(int Start, int Length, string Url)
{
    internal int End => Start + Length;
}

/// <summary>
/// Pure link recognition and chip label rules (spec: artifacts/design-rich-chips-20261106T151052Z/spec.md §2, §6).
/// No UI, no network: unit-tested by the composer runner.
/// </summary>
internal static class OpenCodeLinkChipParser
{
    internal const int MaxLabel = 32;
    internal const int MaxUrl = 2048;

    private static readonly HashSet<string> GitHubReserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "about", "features", "pricing", "settings", "login", "logout", "signup", "join", "explore", "marketplace", "topics",
        "notifications", "search", "sponsors", "trending", "new", "organizations", "orgs", "enterprise", "security",
        "site", "contact", "collections", "events", "codespaces", "pulls", "issues", "dashboard", "apps", "account",
    };

    // ------------------------------------------------------------------ recognition

    /// <summary>
    /// Parses one candidate URL. Only absolute http/https with a host, ≤ 2048 characters; anything else (file:, vscode:,
    /// mailto:, malformed) stays plain text and is never clickable.
    /// </summary>
    internal static OpenCodeLinkChip? Parse(string? url)
    {
        if (string.IsNullOrEmpty(url) || url.Length > MaxUrl || url.Any(char.IsWhiteSpace)) return null;
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Host))
            return null;
        string idn;
        try { idn = uri.IdnHost.ToLowerInvariant(); }
        catch (Exception) { return null; }
        var unicodeHost = uri.Host.ToLowerInvariant();
        var confusable = idn.Contains("xn--", StringComparison.Ordinal) || unicodeHost.Any(c => c > 0x7F);
        var host = idn.Trim('[', ']');
        var shown = host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
        var credentials = uri.UserInfo.Length > 0 || HasSecretQuery(uri.Query);
        var display = DisplayUrl(uri, idn);
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Unescape).ToArray();
        var site = SiteOf(host);
        OpenCodeLinkChip Make(OpenCodeLinkSite s, OpenCodeLinkKind k, string label) => new(url, uri, s, k, Ellipsize(label), host, display, credentials, confusable);

        if (site == OpenCodeLinkSite.Local)
        {
            var authority = (uri.HostNameType == UriHostNameType.IPv6 ? "[" + host + "]" : host) + (uri.IsDefaultPort ? "" : ":" + uri.Port.ToString(CultureInfo.InvariantCulture));
            return Make(site, segments.Length == 0 ? OpenCodeLinkKind.Home : OpenCodeLinkKind.Page, GenericLabel(authority, segments));
        }
        if (site is OpenCodeLinkSite.GitHub or OpenCodeLinkSite.GitLab or OpenCodeLinkSite.Gitee or OpenCodeLinkSite.Codeberg)
            return Forge(site, uri, segments, Make) ?? Make(site, segments.Length == 0 ? OpenCodeLinkKind.Home : OpenCodeLinkKind.Page, GenericLabel(shown, segments));
        var known = Known(site, segments, uri);
        if (known is { } k2) return Make(site, k2.Kind, k2.Label);
        return Make(site, segments.Length == 0 ? OpenCodeLinkKind.Home : OpenCodeLinkKind.Page, GenericLabel(shown, segments));
    }

    private static string Unescape(string segment)
    {
        try { return Uri.UnescapeDataString(segment); }
        catch (Exception) { return segment; }
    }

    internal static OpenCodeLinkSite SiteOf(string host)
    {
        host = host.ToLowerInvariant().Trim('[', ']').TrimEnd('.');
        if (IsPrivateHost(host)) return OpenCodeLinkSite.Local;
        if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];
        return host switch
        {
            "github.com" => OpenCodeLinkSite.GitHub,
            "gitlab.com" => OpenCodeLinkSite.GitLab,
            "gitee.com" => OpenCodeLinkSite.Gitee,
            "codeberg.org" => OpenCodeLinkSite.Codeberg,
            "npmjs.com" => OpenCodeLinkSite.Npm,
            "crates.io" => OpenCodeLinkSite.Crates,
            "pypi.org" => OpenCodeLinkSite.PyPI,
            "developer.mozilla.org" => OpenCodeLinkSite.Mdn,
            "stackoverflow.com" => OpenCodeLinkSite.StackOverflow,
            "linear.app" => OpenCodeLinkSite.Linear,
            _ when host.EndsWith(".wikipedia.org", StringComparison.Ordinal) && host.Count(c => c == '.') == 2 => OpenCodeLinkSite.Wikipedia,
            _ when host.EndsWith(".atlassian.net", StringComparison.Ordinal) && host.Count(c => c == '.') == 2 => OpenCodeLinkSite.Jira,
            _ => OpenCodeLinkSite.Generic,
        };
    }

    internal static string SiteName(OpenCodeLinkSite site) => site switch
    {
        OpenCodeLinkSite.GitHub => "GitHub", OpenCodeLinkSite.GitLab => "GitLab", OpenCodeLinkSite.Gitee => "Gitee",
        OpenCodeLinkSite.Codeberg => "Codeberg", OpenCodeLinkSite.Npm => "npm", OpenCodeLinkSite.Crates => "crates.io",
        OpenCodeLinkSite.PyPI => "PyPI", OpenCodeLinkSite.Mdn => "MDN", OpenCodeLinkSite.StackOverflow => "Stack Overflow",
        OpenCodeLinkSite.Wikipedia => "维基百科", OpenCodeLinkSite.Jira => "Jira", OpenCodeLinkSite.Linear => "Linear",
        OpenCodeLinkSite.Local => "本机或内网", _ => "网站",
    };

    private static OpenCodeLinkChip? Forge(OpenCodeLinkSite site, Uri uri, string[] s,
        Func<OpenCodeLinkSite, OpenCodeLinkKind, string, OpenCodeLinkChip> make)
    {
        if (s.Length == 0) return null;
        // GitLab (and nested groups): ".../group/sub/project/-/issues/1". Others: "owner/repo/...".
        string owner, repo;
        string[] rest;
        var dash = Array.IndexOf(s, "-");
        if (dash >= 2)
        {
            owner = string.Join('/', s[..(dash - 1)]);
            repo = s[dash - 1];
            rest = s[(dash + 1)..];
        }
        else if (s.Length == 1)
        {
            if (GitHubReserved.Contains(s[0])) return null;
            return make(site, OpenCodeLinkKind.Owner, s[0]) with { Owner = s[0] };
        }
        else
        {
            if (GitHubReserved.Contains(s[0])) return null;
            owner = s[0];
            repo = s[1];
            rest = s[2..];
        }
        if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) repo = repo[..^4];
        OpenCodeLinkChip With(OpenCodeLinkKind kind, string label, string? number = null)
            => make(site, kind, label) with { Owner = owner, Repository = repo, Number = number };
        if (rest.Length == 0) return With(OpenCodeLinkKind.Repository, repo);
        var verb = rest[0].ToLowerInvariant();
        var arg = rest.Length > 1 ? rest[1] : null;
        switch (verb)
        {
            case "issues" when arg is not null && IsNumber(arg):
                return With(OpenCodeLinkKind.Issue, Combine(repo, " #" + arg), arg);
            case "pull" or "pulls" when arg is not null && IsNumber(arg):
                return With(OpenCodeLinkKind.PullRequest, Combine(repo, " #" + arg), arg);
            case "merge_requests" when arg is not null && IsNumber(arg):
                return With(OpenCodeLinkKind.MergeRequest, Combine(repo, " !" + arg), arg);
            case "commit" or "commits" when arg is not null && IsSha(arg):
                return With(OpenCodeLinkKind.Commit, Combine(repo, "@" + arg[..Math.Min(7, arg.Length)].ToLowerInvariant()), arg);
            case "releases" when rest.Length > 2 && rest[1] == "tag":
                return With(OpenCodeLinkKind.Release, Combine(repo, " " + string.Join('/', rest[2..])));
            case "tags" or "tag" when arg is not null:
                return With(OpenCodeLinkKind.Release, Combine(repo, " " + string.Join('/', rest[1..])));
            case "blob" or "raw" or "src" when rest.Length > 2:
            {
                // Gitea/Codeberg: src/branch/main/path; GitHub/GitLab/Gitee: blob/<ref>/path.
                var path = verb == "src" && rest.Length > 3 && rest[1] is "branch" or "tag" or "commit" ? rest[3..] : rest[2..];
                if (path.Length == 0) return With(OpenCodeLinkKind.Repository, repo);
                return With(OpenCodeLinkKind.File, path[^1] + Lines(uri.Fragment));
            }
            default:
                return With(OpenCodeLinkKind.Repository, repo);
        }
    }

    /// <summary>Keeps the distinguishing suffix whole when the repository name is long (label stays ≤ 32).</summary>
    private static string Combine(string repo, string suffix)
        => repo.Length + suffix.Length <= MaxLabel ? repo + suffix : Ellipsize(repo, Math.Max(4, MaxLabel - suffix.Length)) + suffix;

    private static (OpenCodeLinkKind Kind, string Label)? Known(OpenCodeLinkSite site, string[] s, Uri uri)
    {
        switch (site)
        {
            case OpenCodeLinkSite.Npm when s.Length >= 2 && s[0] == "package":
                return (OpenCodeLinkKind.Package, s.Length >= 3 && s[1].StartsWith('@') ? s[1] + "/" + s[2] : s[1]);
            case OpenCodeLinkSite.Crates when s.Length >= 2 && s[0] == "crates":
                return (OpenCodeLinkKind.Package, s[1]);
            case OpenCodeLinkSite.PyPI when s.Length >= 2 && s[0] == "project":
                return (OpenCodeLinkKind.Package, s[1]);
            case OpenCodeLinkSite.Mdn when s.Length >= 1:
                return (OpenCodeLinkKind.Page, "MDN " + s[^1]);
            case OpenCodeLinkSite.StackOverflow when s.Length >= 2 && s[0] == "questions" && IsNumber(s[1]):
                return (OpenCodeLinkKind.Page, s.Length >= 3 ? s[2] : "#" + s[1]);
            case OpenCodeLinkSite.Wikipedia when s.Length >= 2 && s[0] == "wiki":
                return (OpenCodeLinkKind.Page, s[1].Replace('_', ' '));
            case OpenCodeLinkSite.Jira when s.Length >= 2 && s[0] == "browse":
                return (OpenCodeLinkKind.Ticket, s[1]);
            case OpenCodeLinkSite.Linear when s.Length >= 3 && s[1] == "issue":
                return (OpenCodeLinkKind.Ticket, s[2]);
        }
        _ = uri;
        return null;
    }

    private static bool IsNumber(string s) => s.Length is > 0 and <= 12 && s.All(char.IsAsciiDigit);
    private static bool IsSha(string s) => s.Length is >= 7 and <= 64 && s.All(char.IsAsciiHexDigit);

    /// <summary>"#L1224-L1271" → ":1224-1271"; "#L5" → ":5"; GitLab "#L10-20" → ":10-20".</summary>
    internal static string Lines(string? fragment)
    {
        var m = Regex.Match(fragment ?? string.Empty, @"^#L(\d+)(?:-L?(\d+))?$");
        if (!m.Success) return string.Empty;
        return ":" + m.Groups[1].Value + (m.Groups[2].Success ? "-" + m.Groups[2].Value : string.Empty);
    }

    /// <summary>Generic site: host (no www.) + last path segment; home page shows the host only.</summary>
    internal static string GenericLabel(string host, string[] segments)
    {
        if (segments.Length == 0) return host;
        var last = segments[^1];
        return segments.Length == 1 ? host + "/" + last : host + "/…/" + last;
    }

    /// <summary>Middle ellipsis to at most <paramref name="max"/> characters (head keeps the extra one).</summary>
    internal static string Ellipsize(string text, int max = MaxLabel)
    {
        if (text.Length <= max) return text;
        var keep = max - 1;
        var head = (keep + 1) / 2;
        var tail = keep - head;
        if (char.IsHighSurrogate(text[head - 1])) head--;
        if (tail > 0 && char.IsLowSurrogate(text[text.Length - tail])) tail--;
        return text[..head] + "…" + text[^tail..];
    }

    // ------------------------------------------------------------------ privacy

    private static readonly string[] SecretKeys =
        { "token", "access_token", "id_token", "refresh_token", "api_key", "apikey", "key", "secret", "client_secret",
          "password", "pass", "pwd", "sig", "signature", "auth", "authorization", "session", "sessionid", "x-amz-signature",
          "x-amz-credential", "code" };

    internal static bool HasSecretQuery(string? query)
        => QueryPairs(query).Any(p => IsSecretKey(p.Key));

    private static bool IsSecretKey(string key)
        => SecretKeys.Contains(key, StringComparer.OrdinalIgnoreCase) || key.EndsWith("token", StringComparison.OrdinalIgnoreCase)
            || key.EndsWith("secret", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<(string Key, string Value)> QueryPairs(string? query)
    {
        if (string.IsNullOrEmpty(query)) yield break;
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            yield return eq < 0 ? (pair, string.Empty) : (pair[..eq], pair[(eq + 1)..]);
        }
    }

    /// <summary>Hover-card address: no user info, secret query values replaced by "•••", punycode host.</summary>
    internal static string DisplayUrl(Uri uri, string idnHost)
    {
        var sb = new StringBuilder();
        sb.Append(uri.Scheme).Append("://");
        sb.Append(uri.HostNameType == UriHostNameType.IPv6 && !idnHost.StartsWith('[') ? "[" + idnHost + "]" : idnHost);
        if (!uri.IsDefaultPort) sb.Append(':').Append(uri.Port.ToString(CultureInfo.InvariantCulture));
        sb.Append(uri.AbsolutePath);
        var pairs = QueryPairs(uri.Query).ToArray();
        if (pairs.Length > 0)
            sb.Append('?').Append(string.Join('&', pairs.Select(p => IsSecretKey(p.Key) ? p.Key + "=•••" : p.Value.Length == 0 && !uri.Query.Contains(p.Key + "=", StringComparison.Ordinal) ? p.Key : p.Key + "=" + p.Value)));
        sb.Append(uri.Fragment);
        return sb.ToString();
    }

    /// <summary>
    /// Loopback, private, link-local, CGNAT, ULA, single-label and intranet suffixes. These never fetch anything
    /// (favicon or metadata) and use the computer / network icon.
    /// </summary>
    internal static bool IsPrivateHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return true;
        host = host.Trim().Trim('[', ']').TrimEnd('.').ToLowerInvariant();
        if (IPAddress.TryParse(host, out var ip)) return IsPrivateAddress(ip);
        if (!host.Contains('.')) return true; // localhost, intranet single-label names
        foreach (var suffix in new[] { ".localhost", ".local", ".lan", ".internal", ".intranet", ".corp", ".home", ".home.arpa", ".test", ".invalid", ".example" })
            if (host.EndsWith(suffix, StringComparison.Ordinal)) return true;
        return false;
    }

    internal static bool IsPrivateAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.IPv6None)) return true;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b[0] == 10 || b[0] == 127 || b[0] == 0 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127) || b[0] >= 224;
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = ip.GetAddressBytes();
            return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || (b[0] & 0xFE) == 0xFC;
        }
        return true;
    }

    // ------------------------------------------------------------------ finding links in text

    /// <summary>
    /// http(s) links in <paramref name="text"/>. A scheme that is part of something longer is not a link
    /// (<see cref="IsGlued"/>); CJK text needs no space before one. Trailing English/Chinese sentence punctuation is
    /// excluded, paired brackets inside the URL are kept. With <paramref name="markdown"/>, inline code and fenced code blocks are skipped.
    /// With <paramref name="streaming"/>, a link that runs to the very end of the text is not yet a link (it may still grow).
    /// </summary>
    internal static IReadOnlyList<OpenCodeLinkMatch> Find(string? text, bool markdown = false, bool streaming = false)
    {
        var result = new List<OpenCodeLinkMatch>();
        if (string.IsNullOrEmpty(text)) return result;
        var code = markdown ? CodeRanges(text) : new List<(int Start, int End)>();
        var i = 0;
        while (i < text.Length)
        {
            var at = IndexOfScheme(text, i);
            if (at < 0) break;
            if (IsGlued(text, at))
            {
                i = at + 4;
                continue;
            }
            var end = at;
            while (end < text.Length && IsUrlChar(text[end])) end++;
            end = TrimEnd(text, at, end);
            var inCode = code.Any(r => at >= r.Start && at < r.End);
            var length = end - at;
            var url = text.Substring(at, length);
            if (!inCode && !(streaming && end == text.Length) && Parse(url) is not null)
                result.Add(new(at, length, url));
            i = Math.Max(end, at + 4);
        }
        return result;
    }

    /// <summary>
    /// The link a renderer keeps as text for now: the one that runs to the very end of <paramref name="source"/>
    /// (Markdown; code is skipped), which may still be growing while the text streams in. None when the host knows
    /// the text is <paramref name="complete"/>, or when exactly this text already sat idle (<paramref name="settled"/>).
    /// </summary>
    internal static OpenCodeLinkMatch? PendingTail(string? source, bool complete, string? settled)
    {
        if (complete || string.IsNullOrEmpty(source) || string.Equals(settled, source, StringComparison.Ordinal)) return null;
        var links = Find(source, markdown: true);
        return links.Count > 0 && links[^1].End == source.Length ? links[^1] : null;
    }

    private static int IndexOfScheme(string text, int from)
    {
        var a = text.IndexOf("http://", from, StringComparison.OrdinalIgnoreCase);
        var b = text.IndexOf("https://", from, StringComparison.OrdinalIgnoreCase);
        if (a < 0) return b;
        if (b < 0) return a;
        return Math.Min(a, b);
    }

    /// <summary>
    /// The scheme at <paramref name="at"/> belongs to something longer and stays text: a word (<c>abchttps://…</c>),
    /// a longer address or package reference (<c>proxy/https://…</c>, <c>pkg@https://…</c>), an escaped form
    /// (<c>\https://…</c>) or another scheme (<c>view-source:https://…</c>).
    /// CJK text is written without spaces, so it never glues (<c>看这个https://…</c> is a link), and a half-width colon
    /// right after it is punctuation, not the end of a scheme name (<c>地址:https://…</c>): scheme names are ASCII.
    /// </summary>
    private static bool IsGlued(string text, int at)
    {
        if (at == 0) return false;
        var before = text[at - 1];
        if (IsCjk(before) || IsHangul(before)) return false;
        if (before == ':') return at < 2 || !(IsCjk(text[at - 2]) || IsHangul(text[at - 2]));
        return char.IsLetterOrDigit(before) || before is '/' or '@' or '\\';
    }

    /// <summary>Han, kana and bopomofo with their punctuation and symbols, and the half-width / full-width forms.</summary>
    private static bool IsCjk(char c) => c >= 0x2E80 && c <= 0x9FFF || c >= 0xF900 && c <= 0xFAFF || c >= 0xFF00 && c <= 0xFFEF;

    /// <summary>Hangul syllables and conjoining jamo (the compatibility jamo are inside <see cref="IsCjk"/>).</summary>
    private static bool IsHangul(char c) => c >= 0xAC00 && c <= 0xD7FF || c >= 0x1100 && c <= 0x11FF || c >= 0xA960 && c <= 0xA97F;

    private static bool IsUrlChar(char c)
    {
        if (char.IsWhiteSpace(c) || char.IsControl(c)) return false;
        if (c is '<' or '>' or '"' or '`' or '{' or '}' or '|' or '\\' or '^') return false;
        // CJK text and full-width punctuation directly after a URL are prose, not path. Hangul syllables are not in
        // this set: after a URL they still count as part of it.
        if (IsCjk(c) || c is '…' or '‘' or '’' or '“' or '”') return false;
        return true;
    }

    private static int TrimEnd(string text, int start, int end)
    {
        while (end > start)
        {
            var c = text[end - 1];
            if (c is '.' or ',' or ';' or ':' or '!' or '?' or '\'' or '*' or '_' or '~') { end--; continue; }
            if (c is ')' or ']')
            {
                var open = c == ')' ? '(' : '[';
                var span = text.AsSpan(start, end - start);
                int opens = 0, closes = 0;
                foreach (var ch in span) { if (ch == open) opens++; else if (ch == c) closes++; }
                if (closes > opens) { end--; continue; }
            }
            break;
        }
        return end;
    }

    /// <summary>Fenced blocks (``` / ~~~ at line start) and inline backtick spans, as [start, end) ranges.</summary>
    internal static List<(int Start, int End)> CodeRanges(string text)
    {
        var ranges = new List<(int, int)>();
        var i = 0;
        while (i < text.Length)
        {
            var lineStart = i == 0 || text[i - 1] == '\n';
            if (lineStart)
            {
                var j = i;
                while (j < text.Length && j - i < 4 && text[j] == ' ') j++;
                if (j + 2 < text.Length && (text.AsSpan(j, 3).SequenceEqual("```") || text.AsSpan(j, 3).SequenceEqual("~~~")))
                {
                    var fence = text.Substring(j, 3);
                    var nl = text.IndexOf('\n', j);
                    var close = nl < 0 ? -1 : text.IndexOf("\n" + fence, nl, StringComparison.Ordinal);
                    // An unclosed fence runs to the end (CommonMark).
                    var end = text.Length;
                    if (close >= 0)
                    {
                        var after = text.IndexOf('\n', close + 1);
                        end = after < 0 ? text.Length : after;
                    }
                    ranges.Add((i, end));
                    i = end;
                    continue;
                }
            }
            if (text[i] == '`')
            {
                var n = 0;
                while (i + n < text.Length && text[i + n] == '`') n++;
                var search = i + n;
                var closeAt = -1;
                while (search < text.Length)
                {
                    var k = text.IndexOf('`', search);
                    if (k < 0) break;
                    var m = 0;
                    while (k + m < text.Length && text[k + m] == '`') m++;
                    if (m == n) { closeAt = k; break; }
                    search = k + m;
                }
                if (closeAt >= 0)
                {
                    ranges.Add((i, closeAt + n));
                    i = closeAt + n;
                    continue;
                }
                i += n;
                continue;
            }
            i++;
        }
        return ranges;
    }

    /// <summary>
    /// <c>[text](https://…)</c> outside code becomes something the chip renderer can see (the HTML sanitizer drops
    /// every href): when the text is itself a URL / empty, only the REAL target remains (a misleading text URL is never
    /// shown as a link); otherwise "text (target)". Images (<c>![…](…)</c>) are untouched.
    /// </summary>
    internal static string RewriteMarkdownLinks(string? markdown)
    {
        if (string.IsNullOrEmpty(markdown) || !markdown.Contains("](", StringComparison.Ordinal)) return markdown ?? string.Empty;
        var code = CodeRanges(markdown);
        return MarkdownLink.Replace(markdown, m =>
        {
            if (m.Index > 0 && markdown[m.Index - 1] == '!') return m.Value;
            if (code.Any(r => m.Index >= r.Start && m.Index < r.End)) return m.Value;
            var target = m.Groups["url"].Value;
            if (Parse(target) is null) return m.Value;
            var label = m.Groups["text"].Value.Trim();
            if (label.Length == 0 || label.Equals(target, StringComparison.OrdinalIgnoreCase) || LooksLikeUrl(label)) return target;
            return label + " (" + target + ")";
        });
    }

    private static readonly Regex MarkdownLink = new(@"\[(?<text>[^\[\]\n]{0,500})\]\((?<url>https?://[^\s()<>]+(?:\([^\s()<>]*\)[^\s()<>]*)*)(?:\s+""[^""\n]*"")?\)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>Any Markdown link, whatever it points at: what the target is, is for the caller to read.</summary>
    private static readonly Regex MarkdownTarget = new(@"\[(?<text>[^\[\]\n]{0,500})\]\((?<target>[^\s()<>]{1,2048})\)", RegexOptions.CultureInvariant);

    private static bool LooksLikeUrl(string text)
        => text.Contains("://", StringComparison.Ordinal) || Regex.IsMatch(text, @"^(www\.)?[a-z0-9-]+(\.[a-z0-9-]+)+(/\S*)?$", RegexOptions.IgnoreCase);

    // ------------------------------------------------------------------ plain-text preview

    /// <summary>
    /// Message text for a place that shows plain text only (a one-line header): each link becomes the
    /// <see cref="OpenCodeLinkChip.Label"/> its chip shows, so the preview never spells out an address the message
    /// itself shows as a chip. Same links as the rendered message: Markdown link targets count, code is skipped.
    /// A chip stands apart from the words around it by its outline; as text, the label gets a space on a side where
    /// a word touches it.
    /// With <paramref name="sessionLabel"/>, a session the message names (and shows as a session chip) reads as the
    /// label that function gives for its id: outside code, or as the whole of an inline code span. A Markdown link to
    /// a session reads as its own words, like its chip.
    /// </summary>
    internal static string PreviewText(string? text, Func<string, string>? sessionLabel = null)
    {
        var source = RewriteMarkdownLinks(text);
        var labels = Find(source, markdown: true).Select(link => (link.Start, link.End, Label: Parse(link.Url)!.Label)).ToList();
        if (sessionLabel is not null)
        {
            var code = CodeRanges(source);
            foreach (Match link in MarkdownTarget.Matches(source))
            {
                if (link.Index > 0 && source[link.Index - 1] == '!' || code.Any(range => link.Index >= range.Start && link.Index < range.End)
                    || FluentCode.Services.OpenCode.OpenCodeSessionLink.SessionId(link.Groups["target"].Value, linkTarget: true) is not { } linked) continue;
                var words = link.Groups["text"].Value.Trim();
                labels.Add((link.Index, link.Index + link.Length, words.Length == 0
                    || FluentCode.Services.OpenCode.OpenCodeSessionLink.SessionId(words, linkTarget: true) is not null ? sessionLabel(linked) : Ellipsize(words)));
            }
            foreach (var named in FluentCode.Services.OpenCode.OpenCodeSessionLink.Find(source))
                if (!code.Any(range => named.Start < range.End && range.Start < named.End)
                    && !labels.Any(label => named.Start < label.End && label.Start < named.End))
                    labels.Add((named.Start, named.End, sessionLabel(named.SessionId)));
            foreach (var (start, end) in code)
                if (source[start] == '`' && source[end - 1] == '`' && source.IndexOf('\n', start, end - start) < 0
                    && FluentCode.Services.OpenCode.OpenCodeSessionLink.SessionId(source[start..end].Trim('`')) is { } id)
                    labels.Add((start, end, sessionLabel(id)));
        }
        if (labels.Count == 0) return source;
        var preview = new StringBuilder(source.Length);
        var at = 0;
        foreach (var (start, end, label) in labels.OrderBy(label => label.Start))
        {
            preview.Append(source, at, start - at);
            if (start > 0 && IsWordChar(source[start - 1])) preview.Append(' ');
            preview.Append(label);
            if (end < source.Length && IsWordChar(source[end])) preview.Append(' ');
            at = end;
        }
        return preview.Append(source, at, source.Length - at).ToString();
    }

    /// <summary>A letter or digit of any script, or half of a character outside the BMP (rare Han, emoji).</summary>
    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || char.IsSurrogate(c);

    // ------------------------------------------------------------------ favicon policy

    /// <summary>
    /// Online favicon only for generic public https sites with the user's opt-in; known sites keep bundled icons and
    /// local/intranet hosts never touch the network.
    /// </summary>
    internal static bool ShouldFetchFavicon(OpenCodeLinkChip chip, bool onlineEnabled)
        => onlineEnabled && chip.Site == OpenCodeLinkSite.Generic && chip.Uri.Scheme == "https"
            && !IsPrivateHost(chip.Host) && !chip.IsConfusable;

    /// <summary>
    /// The colour (ARGB) of a chip icon that has no colour of its own, for a chip painted for the dark or the light theme;
    /// null in high contrast, where the system's text colour applies to every element alike. The two values are
    /// TextFillColorPrimary of the two themes. They are fixed here instead of being looked up: a lookup from code answers
    /// for the application's theme, which stays what it was when the process started, while the window follows Windows.
    /// </summary>
    internal static uint? NeutralIconArgb(bool dark, bool highContrast) => highContrast ? null : dark ? 0xFFFFFFFF : 0xE4000000;

    /// <summary>Per-origin cache key ("https://host[:port]"); credentials, path and query never leave this method.</summary>
    internal static string FaviconOrigin(OpenCodeLinkChip chip)
        => "https://" + chip.Host + (chip.Uri.IsDefaultPort ? "" : ":" + chip.Uri.Port.ToString(CultureInfo.InvariantCulture));
}

/// <summary>Read-only RAW send-coordinate projection for link menus; never editor text, token identity or an anchor.</summary>
internal sealed record OpenCodeComposerLinkSpan(int Start, string Display, string Url)
{
    internal int End => Start + Display.Length;
    internal bool Matches(string text) => Start >= 0 && End <= text.Length && text.AsSpan(Start, Display.Length).SequenceEqual(Display.AsSpan());
    internal static OpenCodeComposerLinkSpan? Create(int start, string url)
        => OpenCodeLinkChipParser.Parse(url) is not null ? new(start, url, url) : null;
    public override string ToString() => "OpenCodeComposerLinkSpan { [redacted] }";
}

/// <summary>Read-only raw send-coordinate image reference. The document's one-position token owns identity.</summary>
internal sealed record OpenCodeComposerImageSpan(int Start, int Number, Guid AttachmentId)
{
    internal string Token => OpenCodeComposerChips.ImageToken(Number);
    internal int End => Start + Token.Length;
    internal bool Matches(string text) => Start >= 0 && End <= text.Length && text.AsSpan(Start, Token.Length).SequenceEqual(Token.AsSpan());
}

/// <summary>Plain clipboard URL recognition and wire/transcript attachment-token parsing. No editor span bookkeeping.</summary>
internal static class OpenCodeComposerChips
{
    internal static string ImageToken(int number) => "[Image " + number.ToString(CultureInfo.InvariantCulture) + "]";
    internal static string PdfToken(int number) => "[PDF " + number.ToString(CultureInfo.InvariantCulture) + "]";

    /// <summary>Clipboard text that is exactly one link (surrounding whitespace allowed) → that URL; else null.</summary>
    internal static string? SingleLink(string? clipboard)
    {
        var trimmed = clipboard?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        var found = OpenCodeLinkChipParser.Find(trimmed);
        return found.Count == 1 && found[0].Start == 0 && found[0].Length == trimmed.Length ? trimmed : null;
    }

    /// <summary>
    /// Clipboard text that is exactly one session id or one session link (surrounding whitespace allowed) → that text
    /// and the session it names; else null. Text typed into the input box is never read this way.
    /// </summary>
    internal static (string Raw, string SessionId)? SingleSession(string? clipboard)
    {
        var trimmed = clipboard?.Trim();
        return !string.IsNullOrEmpty(trimmed) && FluentCode.Services.OpenCode.OpenCodeSessionLink.SessionId(trimmed) is { } session ? (trimmed, session) : null;
    }

    /// <summary>
    /// Transcript "[Image N]" / "[PDF N]" tokens backed by an actual file part (N ≤ count of that kind); a typed
    /// "[Image 3]" with no third image stays text.
    /// </summary>
    internal static IReadOnlyList<(int Start, int Length, bool Pdf, int Number)> AttachmentTokens(string? text, int images, int pdfs)
    {
        var result = new List<(int, int, bool, int)>();
        if (string.IsNullOrEmpty(text) || images + pdfs == 0) return result;
        foreach (Match m in AttachmentToken.Matches(text))
        {
            var pdf = m.Groups[1].Value == "PDF";
            if (!int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < 1) continue;
            if (n <= (pdf ? pdfs : images)) result.Add((m.Index, m.Length, pdf, n));
        }
        return result;
    }

    private static readonly Regex AttachmentToken = new(@"\[(Image|PDF) (\d{1,4})\]", RegexOptions.CultureInvariant);
}
