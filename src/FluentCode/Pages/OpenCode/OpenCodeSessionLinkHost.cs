using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentCode.Services.OpenCode;

namespace FluentCode.Pages.OpenCode;

/// <summary>
/// What a session chip asks its page: the session's title, whether this server has it, and to open it.
/// A title comes from what the page already knows. Otherwise the server is asked by id: only for a chip that is on
/// screen, each id once, two requests at a time. The answers are kept here and nowhere else, so the page's session
/// list and its paging never see them. One instance per page; nothing here is static and nothing here holds a view.
/// </summary>
internal sealed class OpenCodeSessionLinkHost
{
    /// <summary>Segoe Fluent "chat bubbles": the glyph Home and the session tools already use for a session.</summary>
    internal const string Glyph = "\uE8F2";
    internal const string MissingText = "当前服务器上没有这个会话";
    internal const int MaxRunning = 2, MaxWaiting = 64, MaxAnswers = 256, MaxParents = 8;
    /// <summary>How long "no such session" and a failed request are believed before a chip may ask again.</summary>
    internal static readonly TimeSpan NoTitleKept = TimeSpan.FromMinutes(5);

    private readonly Func<object?> _connection;
    private readonly Func<string, string?> _known;
    private readonly Func<string, Task<string?>> _read;
    private readonly Action<string> _open;
    private readonly Func<DateTimeOffset> _now;
    private readonly Dictionary<string, (string? Title, bool Missing, DateTimeOffset? Until)> _answers = new(StringComparer.Ordinal);
    private readonly Queue<string> _answerOrder = new();
    private readonly Queue<string> _waiting = new();
    private readonly HashSet<string> _asked = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<WeakReference<Action>>> _listeners = new(StringComparer.Ordinal);
    private object? _owner, _heldFor;
    private string? _held;
    private int _running, _generation;

    /// <param name="connection">The page's connection while it may be asked; null while there is none.</param>
    /// <param name="known">The title the page already has ("" for an untitled session); null when it has none.</param>
    /// <param name="read">Asks the server: the title, "" when untitled, null when it has no such session. Throws when
    /// there is no answer; <see cref="OperationCanceledException"/> when the page or the connection went away.</param>
    /// <param name="open">Opens the session in the page.</param>
    internal OpenCodeSessionLinkHost(Func<object?> connection, Func<string, string?> known, Func<string, Task<string?>> read,
        Action<string> open, Func<DateTimeOffset>? now = null)
    {
        _connection = connection;
        _known = known;
        _read = read;
        _open = open;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    internal void Open(string sessionId) => _open(sessionId);

    /// <summary>
    /// A link opened through Windows waits here until the page has its connection. One link: a newer one takes its
    /// place. It is for the connection there was when it came, or, when there was none, for the first one that comes.
    /// </summary>
    internal void Hold(string sessionId) => (_held, _heldFor) = (sessionId, _connection());

    /// <summary>The waiting link, once, when the page is connected; null while it is not, or when the connection is another one.</summary>
    internal string? TakeHeld()
    {
        if (_held is not { } sessionId || _connection() is not { } connection) return null;
        var mine = _heldFor is null || ReferenceEquals(_heldFor, connection);
        (_held, _heldFor) = (null, null);
        return mine ? sessionId : null;
    }

    /// <summary>The session's title when the page or an earlier answer has one, and whether this server lacks the session.</summary>
    internal (string? Title, bool Missing) Info(string sessionId)
    {
        Connected();
        if (_known(sessionId) is { } known) return (known, false);
        return Kept(sessionId, out var answer) ? (answer.Title, answer.Missing) : (null, false);
    }

    /// <summary>What stands for the session where there is one line for it: its title, or the short form of its id.</summary>
    internal string Label(string sessionId) => Label(sessionId, Info(sessionId).Title);

    /// <summary>The tooltip of a session chip: the title above the full id, the id alone, or that the server lacks it.</summary>
    internal string Describe(string sessionId)
    {
        var (title, missing) = Info(sessionId);
        return missing ? MissingText : string.IsNullOrWhiteSpace(title) ? sessionId : Label(sessionId, title) + "\n" + sessionId;
    }

    internal static string Label(string sessionId, string? title)
    {
        // A title is one line on a chip, whatever blanks and line breaks it was saved with.
        var line = title is null ? string.Empty : string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length == 0 ? OpenCodeSessionLink.ShortId(sessionId) : line;
    }

    /// <summary>
    /// The root session above a subagent's session: its parents are read one by one until a session without a parent
    /// answers. Null when that cannot be said for certain: a parent the server does not have, an answer about another
    /// session, a chain that returns to itself or is longer than <see cref="MaxParents"/>.
    /// </summary>
    internal static async Task<string?> RootOfAsync(OpenCodeSessionInfo session, Func<string, Task<OpenCodeSessionInfo?>> read)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var current = session;
        for (var step = 0; step <= MaxParents; step++)
        {
            if (current.Id is not { Length: > 0 } id || !OpenCodeSessionLink.IsId(id) || !seen.Add(id)) return null;
            if (current.ParentId is null) return id;
            if (step == MaxParents || !OpenCodeSessionLink.IsId(current.ParentId) || seen.Contains(current.ParentId)) return null;
            var parent = await read(current.ParentId);
            if (parent is null || !string.Equals(parent.Id, current.ParentId, StringComparison.Ordinal)) return null;
            current = parent;
        }
        return null;
    }

    /// <summary>
    /// A chip that came on screen asks for its session's title. Nothing is asked when the page knows the session, an
    /// answer is kept, the question is already under way, or there is no connection. <paramref name="answered"/> is
    /// held weakly (the chip keeps it alive) and is called once, when the answer is there.
    /// </summary>
    internal void Ask(string sessionId, Action answered)
    {
        if (!Connected() || _known(sessionId) is not null || Kept(sessionId, out _)) return;
        if (!_listeners.TryGetValue(sessionId, out var listeners)) _listeners[sessionId] = listeners = new();
        listeners.RemoveAll(listener => !listener.TryGetTarget(out var alive) || ReferenceEquals(alive, answered));
        listeners.Add(new(answered));
        if (!_asked.Add(sessionId)) return;
        _waiting.Enqueue(sessionId);
        // A full list drops its oldest question: by now that chip is the one furthest from what is on screen.
        if (_waiting.Count > MaxWaiting && _waiting.Dequeue() is { } dropped) { _asked.Remove(dropped); _listeners.Remove(dropped); }
        Pump();
    }

    /// <summary>
    /// The session a renderer keeps as text for now: the one named at the very end of text that may still be growing,
    /// where the next character could make it part of something longer. None when the host knows the text is
    /// <paramref name="complete"/>, or when exactly this text already sat idle (<paramref name="settled"/>).
    /// </summary>
    internal static string? PendingTail(string? source, bool complete, string? settled)
    {
        if (complete || string.IsNullOrEmpty(source) || string.Equals(settled, source, StringComparison.Ordinal)) return null;
        var named = OpenCodeSessionLink.Find(source);
        return named.Count > 0 && named[^1].End == source.Length ? named[^1].SessionId : null;
    }

    /// <summary>Answers belong to one connection: when another one is there, they and the questions under way are dropped.</summary>
    private bool Connected()
    {
        var owner = _connection();
        if (owner is null || ReferenceEquals(owner, _owner)) return owner is not null;
        _owner = owner;
        _generation++;
        _running = 0;
        _answers.Clear();
        _answerOrder.Clear();
        _waiting.Clear();
        _asked.Clear();
        _listeners.Clear();
        return true;
    }

    private bool Kept(string sessionId, out (string? Title, bool Missing, DateTimeOffset? Until) answer)
        => _answers.TryGetValue(sessionId, out answer) && !(answer.Until <= _now());

    private void Pump()
    {
        while (_running < MaxRunning && _waiting.TryDequeue(out var sessionId)) _ = AskServerAsync(sessionId, _generation);
    }

    private async Task AskServerAsync(string sessionId, int generation)
    {
        _running++;
        (string? Title, bool Missing, DateTimeOffset? Until)? answer;
        try
        {
            var title = await _read(sessionId);
            answer = title is null ? (null, true, _now() + NoTitleKept) : (title, false, null);
        }
        catch (OperationCanceledException) { answer = null; } // The page or the connection went away: no answer, nothing kept.
        catch (Exception) { answer = (null, false, _now() + NoTitleKept); } // Silent: the chip keeps its short id.
        if (generation != _generation) return; // Asked of a connection that is gone.
        _running--;
        _asked.Remove(sessionId);
        _listeners.Remove(sessionId, out var listeners);
        if (answer is { } kept)
        {
            if (!_answers.ContainsKey(sessionId))
            {
                _answerOrder.Enqueue(sessionId);
                if (_answerOrder.Count > MaxAnswers) _answers.Remove(_answerOrder.Dequeue());
            }
            _answers[sessionId] = kept;
        }
        Pump();
        if (answer is null || listeners is null) return;
        foreach (var listener in listeners)
        {
            if (!listener.TryGetTarget(out var answered)) continue;
            try { answered(); }
            catch (Exception) { /* A chip that is gone has nothing to show. */ }
        }
    }
}
