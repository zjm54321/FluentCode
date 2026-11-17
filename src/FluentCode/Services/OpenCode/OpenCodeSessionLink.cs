using System;
using System.Collections.Generic;
using System.Text;

namespace FluentCode.Services.OpenCode;

/// <summary>What a string that claims to be an <c>opencode:</c> link is.</summary>
public enum OpenCodeSessionLinkKind
{
    /// <summary>Not read: another scheme, too long, a blank or control character, or a refused form of a session link.</summary>
    Invalid,
    /// <summary>An <c>opencode:</c> link that does not address a session.</summary>
    Foreign,
    /// <summary><c>opencode://session/&lt;sessionID&gt;</c>.</summary>
    Session,
}

/// <summary>A session named inside a text, by a link or by a bare id: where it stands and which session it is.</summary>
public readonly record struct OpenCodeSessionReference(int Start, int Length, string SessionId)
{
    public int End => Start + Length;
}

/// <summary>
/// The one grammar of session links. Written: <c>opencode://session/&lt;sessionID&gt;</c> and nothing else. Read: scheme
/// and host in any case, exactly one path segment <c>ses_</c> + 1..64 of <c>0-9A-Za-z_-</c>, then an optional query and
/// fragment that are ignored. A link names a session and nothing more: no server, no message, no text.
/// Whatever comes from outside (a message, the clipboard, Windows) is read here and nowhere else.
/// </summary>
public static class OpenCodeSessionLink
{
    public const int MaxLink = 2048;
    private const string Scheme = "opencode:";
    private const string Head = "opencode://session/";
    private const string IdHead = "ses_";
    private const int MaxIdTail = 64;
    private const int BareIdTail = 26;

    /// <summary>The link of a session, or null for an id that would not be read back.</summary>
    public static string? Write(string? sessionId) => IsId(sessionId) ? Head + sessionId : null;

    /// <summary>Reads a whole link. Only <see cref="OpenCodeSessionLinkKind.Session"/> yields an id.</summary>
    public static OpenCodeSessionLinkKind Read(string? link, out string sessionId)
    {
        sessionId = string.Empty;
        if (link is null || link.Length == 0 || link.Length > MaxLink) return OpenCodeSessionLinkKind.Invalid;
        foreach (var c in link)
            if (char.IsControl(c) || char.IsWhiteSpace(c)) return OpenCodeSessionLinkKind.Invalid;
        // Scheme and host are ASCII names: a look-alike letter of another alphabet is never one of theirs.
        if (link.Length < Scheme.Length || !Ascii.EqualsIgnoreCase(link.AsSpan(0, Scheme.Length), Scheme)) return OpenCodeSessionLinkKind.Invalid;
        var hostStart = Scheme.Length + 2;
        if (string.CompareOrdinal(link, Scheme.Length, "//", 0, 2) != 0) return OpenCodeSessionLinkKind.Foreign;
        var hostEnd = link.AsSpan(hostStart).IndexOfAny('/', '?', '#');
        hostEnd = hostEnd < 0 ? link.Length : hostStart + hostEnd;
        var authority = link.AsSpan(hostStart, hostEnd - hostStart);
        // A user name and a port are set aside only to see what the link addresses: a session link has neither.
        var host = authority[(authority.LastIndexOf('@') + 1)..];
        var colon = host.LastIndexOf(':');
        if (colon >= 0 && host[(colon + 1)..].IndexOfAnyExceptInRange('0', '9') < 0) host = host[..colon];
        if (!Ascii.EqualsIgnoreCase(host, "session")) return OpenCodeSessionLinkKind.Foreign;
        if (host.Length != authority.Length || hostEnd == link.Length || link[hostEnd] != '/') return OpenCodeSessionLinkKind.Invalid;
        var idEnd = IdEnd(link, hostEnd + 1);
        if (idEnd < 0 || idEnd < link.Length && link[idEnd] is not ('?' or '#')) return OpenCodeSessionLinkKind.Invalid;
        sessionId = link[(hostEnd + 1)..idEnd];
        return OpenCodeSessionLinkKind.Session;
    }

    /// <summary>
    /// What a link handed over by Windows asks of the app: the session to open, or null with the kind of link that
    /// opens nothing. The link itself goes no further than this call.
    /// </summary>
    public static (OpenCodeSessionLinkKind Kind, string? SessionId) Route(string? link)
    {
        var kind = Read(link, out var sessionId);
        return (kind, kind == OpenCodeSessionLinkKind.Session ? sessionId : null);
    }

    /// <summary>What the window says about a link that opens nothing; null for a session link.</summary>
    public static string? Notice(OpenCodeSessionLinkKind kind) => kind switch
    {
        OpenCodeSessionLinkKind.Session => null,
        OpenCodeSessionLinkKind.Foreign => "这个 opencode 链接不是会话链接，没有可打开的内容。",
        _ => "这个会话链接无法识别。",
    };

    /// <summary>The only thing diagnostics keep about a link Windows handed over: what kind it was.</summary>
    public static string DiagnosticCode(OpenCodeSessionLinkKind kind) => kind switch
    {
        OpenCodeSessionLinkKind.Session => "protocol-session",
        OpenCodeSessionLinkKind.Foreign => "protocol-foreign",
        _ => "protocol-invalid",
    };

    /// <summary>An id a link may carry: <c>ses_</c> + 1..64 of <c>0-9A-Za-z_-</c>.</summary>
    public static bool IsId(string? value) => value is not null && IdEnd(value, 0) == value.Length;

    /// <summary>An id as the server issues it, the only form recognised without a link around it: <c>ses_</c> + 26 of <c>0-9A-Za-z</c>.</summary>
    public static bool IsBareId(string? value)
        => value is not null && value.Length == IdHead.Length + BareIdTail && BareIdAt(value, 0);

    /// <summary>
    /// The session a whole text names: one bare id or one session link with nothing but blanks around it (a paste, an
    /// inline code span). The target of a Markdown link may also be a bare id after one slash.
    /// </summary>
    public static string? SessionId(string? text, bool linkTarget = false)
    {
        var value = text?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        if (IsBareId(value)) return value;
        if (linkTarget && value[0] == '/' && IsBareId(value[1..])) return value[1..];
        return Read(value, out var id) == OpenCodeSessionLinkKind.Session ? id : null;
    }

    /// <summary>
    /// The sessions named in running text, in order. A link counts where no word, scheme, address or path runs into it;
    /// a bare id counts where it stands on its own. CJK text is written without spaces and never runs into either.
    /// Code and Markdown syntax are the caller's to skip.
    /// </summary>
    public static IReadOnlyList<OpenCodeSessionReference> Find(string? text)
    {
        if (string.IsNullOrEmpty(text)) return Array.Empty<OpenCodeSessionReference>();
        List<OpenCodeSessionReference>? found = null;
        // Every reference holds "ses_", so only those places are looked at.
        for (var at = text.IndexOf(IdHead, StringComparison.Ordinal); at >= 0; at = text.IndexOf(IdHead, at, StringComparison.Ordinal))
        {
            var start = at - Head.Length;
            var next = at + IdHead.Length;
            if (start >= 0 && Ascii.EqualsIgnoreCase(text.AsSpan(start, Head.Length), Head))
            {
                var end = at;
                while (end < text.Length && IsRunChar(text[end])) end++;
                // Punctuation that closes the sentence or the bracket around the link is not part of it.
                while (end > at && text[end - 1] is '.' or ',' or ';' or ':' or '!' or '?' or '\'' or '*' or '~' or ')' or ']') end--;
                if (StandsAlone(text, start, link: true)
                    && Read(text[start..end], out var id) == OpenCodeSessionLinkKind.Session)
                {
                    (found ??= new()).Add(new(start, end - start, id));
                    next = end;
                }
            }
            else if (BareIdAt(text, at) && EndsAlone(text, at + IdHead.Length + BareIdTail) && StandsAlone(text, at, link: false))
            {
                next = at + IdHead.Length + BareIdTail;
                (found ??= new()).Add(new(at, next - at, text[at..next]));
            }
            at = next;
        }
        return found is null ? Array.Empty<OpenCodeSessionReference>() : found;
    }

    /// <summary>An id short enough for a chip: its first eight and last six characters around an ellipsis.</summary>
    public static string ShortId(string sessionId)
        => sessionId.Length <= 16 ? sessionId : string.Concat(sessionId.AsSpan(0, 8), "…", sessionId.AsSpan(sessionId.Length - 6));

    /// <summary>The end of the link id that starts at <paramref name="start"/>, or -1.</summary>
    private static int IdEnd(string text, int start)
    {
        if (string.CompareOrdinal(text, start, IdHead, 0, IdHead.Length) != 0) return -1;
        var end = start + IdHead.Length;
        while (end < text.Length && (char.IsAsciiLetterOrDigit(text[end]) || text[end] is '_' or '-')) end++;
        return end - start - IdHead.Length is >= 1 and <= MaxIdTail ? end : -1;
    }

    private static bool BareIdAt(string text, int start)
    {
        if (start + IdHead.Length + BareIdTail > text.Length || string.CompareOrdinal(text, start, IdHead, 0, IdHead.Length) != 0) return false;
        for (var i = start + IdHead.Length; i < start + IdHead.Length + BareIdTail; i++)
            if (!char.IsAsciiLetterOrDigit(text[i])) return false;
        return true;
    }

    /// <summary>Nothing runs into the reference that starts at <paramref name="start"/>.</summary>
    private static bool StandsAlone(string text, int start, bool link)
    {
        if (start == 0) return true;
        var before = text[start - 1];
        if (IsCjk(before) || IsHangul(before)) return true;
        // A longer identifier or a file name.
        if (char.IsLetterOrDigit(before) || before is '_' or '-' or '.') return false;
        // A colon ends the name of another scheme, unless CJK text stands before it (地址:opencode://…).
        if (link && before == ':' && !(start > 1 && (IsCjk(text[start - 2]) || IsHangul(text[start - 2])))) return false;
        if (before == '=')
        {
            // The value of a query: ?session=ses_… or &id=ses_…
            var key = start - 2;
            while (key >= 0 && (char.IsAsciiLetterOrDigit(text[key]) || text[key] is '_' or '-' or '.')) key--;
            if (key >= 0 && text[key] is '?' or '&') return false;
        }
        // A web address or a file path: a slash anywhere in the unbroken run before it.
        for (var i = start - 1; i >= 0 && start - i <= MaxLink; i--)
        {
            if (text[i] is '/' or '\\') return false;
            if (!IsRunChar(text[i])) break;
        }
        return true;
    }

    /// <summary>Nothing follows the bare id that ends at <paramref name="end"/> as part of something longer.</summary>
    private static bool EndsAlone(string text, int end)
    {
        if (end == text.Length) return true;
        var after = text[end];
        if (IsCjk(after) || IsHangul(after)) return true;
        if (char.IsLetterOrDigit(after) || after is '_' or '-' or '/' or '\\') return false;
        // A file name (ses_….json); the full stop of a sentence is not one.
        return !(after == '.' && end + 1 < text.Length && char.IsAsciiLetterOrDigit(text[end + 1]));
    }

    /// <summary>A character that continues an address: not a blank, not a bracket of prose, not CJK text.</summary>
    private static bool IsRunChar(char c)
        => !(char.IsWhiteSpace(c) || char.IsControl(c) || IsCjk(c)
            || c is '<' or '>' or '"' or '`' or '{' or '}' or '|' or '\\' or '^' or '…' or '‘' or '’' or '“' or '”');

    /// <summary>Han, kana and bopomofo with their punctuation, and the half-width / full-width forms.</summary>
    private static bool IsCjk(char c) => c >= 0x2E80 && c <= 0x9FFF || c >= 0xF900 && c <= 0xFAFF || c >= 0xFF00 && c <= 0xFFEF;

    private static bool IsHangul(char c) => c >= 0xAC00 && c <= 0xD7FF || c >= 0x1100 && c <= 0x11FF || c >= 0xA960 && c <= 0xA97F;
}
