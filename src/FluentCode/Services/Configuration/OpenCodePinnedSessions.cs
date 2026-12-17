using System;
using System.Collections.Generic;
using System.Linq;
using FluentCode.Models;

namespace FluentCode.Services.OpenCode;

/// <summary>Local-only endpoint-scoped pins. Newest pin first; IDs and endpoint keys are ordinal.
/// Reads normalize legacy/null collections; writes copy every bucket without mutating the input snapshot.
/// Archiving never removes a pin. This settings helper has no transport dependencies.</summary>
public static class OpenCodePinnedSessions
{
    public const int MaximumPinsPerEndpoint = 200;
    public const int MaximumSessionIdLength = 256;

    public static IReadOnlyList<string> GetPinnedOrder(AppSettings? settings, string? endpoint)
        => !string.IsNullOrWhiteSpace(endpoint) && settings?.PinnedOpenCodeSessions is { } buckets
            && buckets.TryGetValue(endpoint, out var pins) ? Normalize(pins).AsReadOnly() : Array.Empty<string>();

    public static IReadOnlySet<string> GetPinnedSet(AppSettings? settings, string? endpoint)
        => new HashSet<string>(GetPinnedOrder(settings, endpoint), StringComparer.Ordinal);

    public static bool IsPinned(AppSettings? settings, string? endpoint, string? sessionId)
        => ValidSessionId(sessionId) && GetPinnedOrder(settings, endpoint).Contains(sessionId!, StringComparer.Ordinal);

    public static AppSettings Toggle(AppSettings settings, string endpoint, string sessionId)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (string.IsNullOrWhiteSpace(endpoint) || !ValidSessionId(sessionId)) return settings;
        var pins = GetPinnedOrder(settings, endpoint).ToList();
        if (!pins.Remove(sessionId)) pins.Insert(0, sessionId);
        return WithPins(settings, endpoint, pins.Take(MaximumPinsPerEndpoint).ToList());
    }

    public static AppSettings PruneDeleted(AppSettings settings, string endpoint, string sessionId)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (string.IsNullOrWhiteSpace(endpoint) || !ValidSessionId(sessionId)) return settings;
        var pins = GetPinnedOrder(settings, endpoint).Where(id => id != sessionId).ToList();
        return WithPins(settings, endpoint, pins);
    }

    public static bool ValidSessionId(string? id)
        => !string.IsNullOrWhiteSpace(id) && id.Length <= MaximumSessionIdLength
            && !id.Any(character => char.IsWhiteSpace(character) || char.IsControl(character));

    private static List<string> Normalize(IEnumerable<string>? pins)
        => (pins ?? Array.Empty<string>()).Where(ValidSessionId).Distinct(StringComparer.Ordinal)
            .Take(MaximumPinsPerEndpoint).ToList();

    private static AppSettings WithPins(AppSettings settings, string endpoint, List<string> pins)
    {
        var buckets = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (settings.PinnedOpenCodeSessions is { } previous)
            foreach (var (key, values) in previous)
            {
                if (string.IsNullOrWhiteSpace(key)) continue;
                var clean = Normalize(values);
                if (clean.Count > 0) buckets[key] = clean;
            }
        if (pins.Count == 0) buckets.Remove(endpoint);
        else buckets[endpoint] = pins;
        return settings with { PinnedOpenCodeSessions = buckets.Count == 0 ? null : buckets };
    }
}
