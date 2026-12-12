using System;
using System.Collections.Generic;

namespace FluentCode.Pages.OpenCode;

// No XAML objects: the retained history and measured extent outlive recycled row visuals.
internal sealed class OpenCodeConversationWindow
{
    internal readonly record struct Anchor(string Key, double Offset);
    internal readonly record struct Range(int Start, int End, double Before, double After);
    private const double DefaultEstimatedHeight = 80;
    private readonly Dictionary<string, double> _heights = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _estimates = new(StringComparer.Ordinal);
    private Dictionary<string, int> _indexes = new(StringComparer.Ordinal);
    private IReadOnlyList<string> _keys = Array.Empty<string>();
    private double[] _fenwick = new double[1];
    private double _estimatedHeight = DefaultEstimatedHeight;
    private double _layoutWidth = double.NaN;
    private double _layoutScale = double.NaN;
    internal double EstimatedHeight
    {
        get => _estimatedHeight;
        set
        {
            if (_estimatedHeight == value && _estimates.Count == 0) return;
            _estimatedHeight = value;
            _estimates.Clear();
            Recalculate();
        }
    }
    internal double Extent { get; private set; }

    internal Dictionary<string, double> CaptureHeights() => new(_heights, StringComparer.Ordinal);

    // Restored before SetKeys selects the first window; SetKeys prunes keys no longer in the source.
    internal void RestoreHeights(IReadOnlyDictionary<string, double>? heights)
    {
        _heights.Clear();
        if (heights is not null)
            foreach (var (key, height) in heights)
                if (double.IsFinite(height) && height >= 0) _heights[key] = height;
        RefreshEstimate();
        _estimates.Clear();
        Recalculate();
    }

    internal void Reset()
    {
        _keys = Array.Empty<string>();
        _indexes.Clear();
        _heights.Clear();
        _estimates.Clear();
        _fenwick = new double[1];
        _estimatedHeight = DefaultEstimatedHeight;
        Extent = 0;
        _layoutWidth = _layoutScale = double.NaN;
    }

    // Heights measured at another width/DPI cannot describe unrealized rows. Zero heights
    // are logical hidden rows, not measurements; keep those until visibility changes.
    internal bool UpdateLayoutConstraints(double width, double scale)
    {
        if (!double.IsFinite(width) || width <= 0 || !double.IsFinite(scale) || scale <= 0) return false;
        if (Math.Abs(width - _layoutWidth) <= 2 && scale == _layoutScale) return false;
        _layoutWidth = width;
        _layoutScale = scale;
        var stale = new List<string>();
        foreach (var (key, height) in _heights)
            if (height > 0) stale.Add(key);
        foreach (var key in stale) _heights.Remove(key);
        RefreshEstimate();
        _estimates.Clear();
        Recalculate();
        return true;
    }

    internal void SetKeys(IReadOnlyList<string> keys)
    {
        var isStructuralChange = _keys.Count != keys.Count;
        for (var i = 0; !isStructuralChange && i < keys.Count; i++)
            isStructuralChange = !string.Equals(_keys[i], keys[i], StringComparison.Ordinal);
        if (!isStructuralChange) return;
        var retained = new Dictionary<string, int>(keys.Count, StringComparer.Ordinal);
        for (var i = 0; i < keys.Count; i++) retained.TryAdd(keys[i], i);
        var stale = new List<string>();
        foreach (var key in _heights.Keys) if (!retained.ContainsKey(key)) stale.Add(key);
        foreach (var key in stale) _heights.Remove(key);
        stale.Clear();
        foreach (var key in _estimates.Keys) if (!retained.ContainsKey(key)) stale.Add(key);
        foreach (var key in stale) _estimates.Remove(key);

        var previousEstimate = _estimatedHeight;
        RefreshEstimate();
        // Updating the mean must not resize previously accepted unrealized rows.
        // Only new rows default to the new mean; old spacers therefore keep their
        // contribution to the reading anchor until those rows really measure.
        if (previousEstimate != _estimatedHeight)
            foreach (var key in keys)
                if (_indexes.ContainsKey(key) && !_heights.ContainsKey(key)) _estimates.TryAdd(key, previousEstimate);

        _keys = keys;
        _indexes = retained;
        Recalculate();
    }

    internal double Height(string key) => _heights.TryGetValue(key, out var height) ? height : _estimates.GetValueOrDefault(key, EstimatedHeight);

    /// <summary>
    /// Sets a kind-specific height estimate for an unrealized row without overwriting any real positive
    /// measurement. A previous logical-zero sentinel is replaced when a hidden row becomes visible again.
    /// </summary>
    internal bool Estimate(string key, double height)
    {
        if (!double.IsFinite(height) || height <= 0) return false;
        if (_heights.TryGetValue(key, out var measured) && measured > 0) return false;
        var previous = Height(key);
        if (measured == 0) _heights.Remove(key);
        _estimates[key] = height;
        var delta = height - previous;
        if (delta != 0 && _indexes.TryGetValue(key, out var index))
        {
            for (var i = index + 1; i < _fenwick.Length; i += i & -i) _fenwick[i] += delta;
            Extent = Prefix(_keys.Count);
        }
        return Math.Abs(delta) > 0.01;
    }

    internal bool Measure(string key, double height)
    {
        if (!double.IsFinite(height) || height < 0) return false;
        var previous = Height(key);
        _estimates.Remove(key);
        _heights[key] = height;
        var delta = height - previous;
        if (delta != 0 && _indexes.TryGetValue(key, out var index))
        {
            for (var i = index + 1; i < _fenwick.Length; i += i & -i) _fenwick[i] += delta;
            Extent = Prefix(_keys.Count);
        }
        return Math.Abs(delta) > 0.01;
    }

    internal Anchor? Capture(double offset)
    {
        if (_keys.Count == 0) return null;
        var index = FindPrefix(Math.Max(0, offset), inclusive: true);
        // Below the extent (including an all-hidden history), keep the former last-row fallback.
        if (index == _keys.Count) index--;
        return new(_keys[index], offset - Prefix(index));
    }

    internal double Restore(Anchor? anchor, double fallback)
    {
        return anchor is { } value && _indexes.TryGetValue(value.Key, out var index)
            ? Prefix(index) + value.Offset : fallback;
    }

    internal Range Select(double offset, double viewport, double buffer)
    {
        var low = Math.Max(0, offset - buffer);
        var high = offset + viewport + buffer;
        var start = FindPrefix(low, inclusive: true);
        var before = Prefix(start);
        var end = before >= high ? start : Math.Min(_keys.Count, FindPrefix(high, inclusive: false) + 1);
        return new(start, end, before, Math.Max(0, Extent - Prefix(end)));
    }

    private double Prefix(int count)
    {
        double sum = 0;
        for (var i = count; i > 0; i -= i & -i) sum += _fenwick[i];
        return sum;
    }

    // Binary lift over accumulated row heights, keeping the same strict/inclusive
    // boundaries as the linear walk (notably runs of zero-height hidden rows).
    private int FindPrefix(double offset, bool inclusive)
    {
        var count = 0;
        double height = 0;
        for (var step = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)_keys.Count);
            step > 0; step >>= 1)
        {
            var next = count + step;
            if (next > _keys.Count) continue;
            var candidate = height + _fenwick[next];
            if (!(inclusive ? candidate <= offset : candidate < offset)) continue;
            count = next;
            height = candidate;
        }
        return count;
    }

    private void RefreshEstimate()
    {
        double total = 0;
        var measured = 0;
        foreach (var height in _heights.Values)
            if (height > 0) { total += height; measured++; }
        _estimatedHeight = measured == 0 ? DefaultEstimatedHeight : Math.Clamp(total / measured, 64, 320);
    }

    private void Recalculate()
    {
        _fenwick = new double[_keys.Count + 1];
        for (var i = 1; i < _fenwick.Length; i++)
        {
            _fenwick[i] += Height(_keys[i - 1]);
            var parent = i + (i & -i);
            if (parent < _fenwick.Length) _fenwick[parent] += _fenwick[i];
        }
        Extent = Prefix(_keys.Count);
    }
}
