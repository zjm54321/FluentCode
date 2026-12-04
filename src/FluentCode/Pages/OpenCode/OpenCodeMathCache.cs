using System;
using System.Collections.Generic;

namespace FluentCode.Pages.OpenCode;

internal readonly record struct OpenCodeMathSvgKey(string Tex, bool Display);
internal readonly record struct OpenCodeMathRasterKey(OpenCodeMathSvgKey Svg, uint Argb, int FontSizeTenths, int ScaleHundredths);

/// <summary>STA-owned, bounded by entry count and retained payload weight.</summary>
internal sealed class OpenCodeMathLru<TKey, TValue>(int capacity, long weightLimit, Func<TValue, int> weigh)
    where TKey : notnull
{
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value, int Weight)>> _entries = new();
    private readonly LinkedList<(TKey Key, TValue Value, int Weight)> _order = new();
    private long _weight;

    internal bool TryGet(TKey key, out TValue value)
    {
        if (!_entries.TryGetValue(key, out var node))
        {
            value = default!;
            return false;
        }
        _order.Remove(node);
        _order.AddFirst(node);
        value = node.Value.Value;
        return true;
    }

    internal void Add(TKey key, TValue value)
    {
        if (_entries.Remove(key, out var previous))
        {
            _order.Remove(previous);
            _weight -= previous.Value.Weight;
        }
        var weight = weigh(value);
        if (weight > weightLimit) return;
        _entries.Add(key, _order.AddFirst((key, value, weight)));
        _weight += weight;
        while (_entries.Count > capacity || _weight > weightLimit)
        {
            var last = _order.Last!;
            _entries.Remove(last.Value.Key);
            _weight -= last.Value.Weight;
            _order.RemoveLast();
        }
    }
}
