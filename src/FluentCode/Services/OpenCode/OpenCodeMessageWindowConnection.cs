using System;
using System.Collections.Generic;

namespace FluentCode.Services.OpenCode;

/// <summary>Whether a refreshed newest page continues the history already loaded for the same session.</summary>
internal static class OpenCodeMessageWindowConnection
{
    /// <summary>
    /// <paramref name="history"/> is the loaded history in display order (older block, then newest page);
    /// <paramref name="window"/> is the refreshed newest page, oldest first. The page connects when
    /// (i) its first id is in the history, the history from that position equals the head of the page id by id,
    /// and every further id is new; or (ii) the whole history is one run inside the page, in order.
    /// Only ids and their order are compared; timestamps and id values are never interpreted.
    /// </summary>
    /// <param name="above">Number of page ids in front of the history (case ii); 0 otherwise.</param>
    /// <returns>false for disjoint or reordered ids, a missing or inserted id inside the overlap, a shorter
    /// tail, an id that is empty, repeated or holds whitespace or control characters, and loaded history
    /// answered by an empty page.</returns>
    public static bool Connects(IReadOnlyList<string?> history, IReadOnlyList<string?> window, out int above)
    {
        above = 0;
        if (!TryIndex(window, out var windowIndex) || !TryIndex(history, out var historyIndex)) return false;
        if (history.Count == 0) return true;
        if (window.Count == 0) return false;

        if (historyIndex.TryGetValue(window[0]!, out var start))
        {
            var overlap = history.Count - start;
            if (window.Count < overlap) return false;
            for (var i = 0; i < window.Count; i++)
            {
                if (i < overlap ? !string.Equals(history[start + i], window[i], StringComparison.Ordinal) : historyIndex.ContainsKey(window[i]!))
                    return false;
            }

            return true;
        }

        // The page has no repeated id, so the ids around a complete run of the history are new by construction.
        if (!windowIndex.TryGetValue(history[0]!, out var run) || window.Count - run < history.Count) return false;
        for (var i = 0; i < history.Count; i++)
        {
            if (!string.Equals(window[run + i], history[i], StringComparison.Ordinal)) return false;
        }

        above = run;
        return true;
    }

    private static bool TryIndex(IReadOnlyList<string?> ids, out Dictionary<string, int> index)
    {
        index = new Dictionary<string, int>(ids.Count, StringComparer.Ordinal);
        for (var i = 0; i < ids.Count; i++)
        {
            var id = ids[i];
            if (string.IsNullOrWhiteSpace(id) || !index.TryAdd(id, i)) return false;
            foreach (var character in id)
            {
                if (char.IsWhiteSpace(character) || char.IsControl(character)) return false;
            }
        }

        return true;
    }
}
