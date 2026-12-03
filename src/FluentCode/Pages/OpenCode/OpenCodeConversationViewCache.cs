using System;
using System.Collections.Generic;

namespace FluentCode.Pages.OpenCode;

// Only inactive views live here. The page owns the one active view separately.
internal sealed class OpenCodeConversationViewCache<TKey, TValue>(int capacity, Action<TValue> evict)
    where TKey : notnull
{
    private readonly List<(TKey Key, TValue Value)> _lru = new();
    internal int Count => _lru.Count;

    internal bool TryTake(TKey key, out TValue value)
    {
        var index = _lru.FindIndex(slot => EqualityComparer<TKey>.Default.Equals(slot.Key, key));
        if (index < 0) { value = default!; return false; }
        value = _lru[index].Value;
        _lru.RemoveAt(index);
        return true;
    }

    internal void Retain(TKey key, TValue value)
    {
        RemoveWhere(candidate => EqualityComparer<TKey>.Default.Equals(candidate, key));
        _lru.Add((key, value));
        while (_lru.Count > capacity) RemoveAt(0);
    }

    internal void RemoveWhere(Predicate<TKey> predicate)
    {
        for (var i = _lru.Count - 1; i >= 0; i--)
            if (predicate(_lru[i].Key)) RemoveAt(i);
    }

    internal void Clear() => RemoveWhere(_ => true);

    private void RemoveAt(int index)
    {
        var value = _lru[index].Value;
        _lru.RemoveAt(index); // Eviction callbacks cannot see the retired slot.
        evict(value);
    }
}
