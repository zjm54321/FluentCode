using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

internal static class ConversationPerformanceTests
{
    private static int _checks;
    private static void Check(bool value, string name)
    { if (!value) throw new Exception("r33: " + name); _checks++; }

    [ModuleInitializer]
    internal static void Run()
    {
        var messages = Enumerable.Range(0, 200).Select(i => new OpenCodeMessage
        { Id = "r33_" + i, Type = "user", Text = "question", Time = new() { Created = i + 1 } }).ToList();
        foreach (var measured in new[] { false, true })
        {
            var view = new OpenCodeConversationView { IsLoaded = true, TestTop = 0 };
            var viewport = Viewport(view);
            view.BeginSessionSwitchLayout();
            if (measured) view.RestoreMeasuredHeights(messages.ToDictionary(message => message.Id!, _ => 160d));
            view.PrepareFollowToBottom(viewport, () => true);
            view.ApplyMessages(messages);
            Check(Realized(view).All(index => index >= 180) && Realized(view).Contains(199),
                "cold/warm first selection realizes bottom only, with or without retained heights");
            Check(Math.Abs(viewport.VerticalOffset - viewport.ScrollableHeight) < .5, "first apply settles directly at bottom");
            var heights = view.CaptureMeasuredHeights();
            var window = new OpenCodeConversationWindow();
            window.RestoreHeights(heights);
            window.SetKeys(messages.Select(message => message.Id!).ToArray());
            Check(heights.All(pair => window.Height(pair.Key) == pair.Value), "height snapshot restored before key selection");
            window.SetKeys(new[] { "r33_199" });
            Check(window.CaptureHeights().Count <= 1, "height retention prunes removed source rows");
            view.EndSessionSwitchLayout();

            viewport.ScrollForTest(12_000, intermediate: true);
            var layouts = view.UpdateLayoutCount;
            var before = Realized(view).ToHashSet();
            CompositionTarget.Frame();
            var added = Realized(view).Except(before).Count();
            Check(added > 0 && added <= OpenCodeConversationView.ScrollingRealizationBudget,
                "inertia crossing realization boundary has bounded additions");
            Check(view.UpdateLayoutCount == layouts, "inertia replacements never force layout");
            before = Realized(view).ToHashSet();
            CompositionTarget.Frame();
            Check(Realized(view).Except(before).Count() <= OpenCodeConversationView.ScrollingRealizationBudget,
                "pending additions stay bounded on next frame");
            Check(view.UpdateLayoutCount == layouts, "queued inertia pass never forces layout");

            viewport.ScrollForTest(viewport.VerticalOffset, intermediate: false);
            // Supply WinUI's natural measurement pass as well as the rendering clock. The
            // newly measured rows can shift the buffer range; settle those queued corrections.
            for (var frame = 0; frame < 3; frame++)
            {
                viewport.LayoutForTest!();
                view.RefreshViewport(viewport);
                CompositionTarget.Frame();
            }
            var model = Window(view);
            var range = model.Select(Math.Max(0, viewport.VerticalOffset - view.Padding.Top), viewport.ViewportHeight,
                Math.Clamp(viewport.ViewportHeight * 0.75, 400, 700));
            Check(Enumerable.Range(range.Start, range.End - range.Start).All(Realized(view).Contains),
                $"settled pass realizes entire needed window without the inertia batch limit (range={range.Start}..{range.End}, realized={string.Join(',', Realized(view))})");
            var offset = viewport.VerticalOffset;
            view.RefreshViewport(viewport);
            Check(Math.Abs(viewport.VerticalOffset - offset) < .5, "settled reading anchor does not drift");
            view.DetachViewport();
            var windows = view.UpdateWindowCount;
            view.RaiseLayoutUpdatedForTest();
            viewport.ScrollForTest(0, intermediate: true);
            CompositionTarget.Frame();
            Check(view.UpdateWindowCount == windows, "parked view cancels frames and ignores viewport/layout");
            view.ActivateViewport(viewport);
            view.BeginSessionSwitchLayout(); // The page rebases the switch budget for an activated tree.
            view.PrepareFollowToBottom(viewport, () => true);
            var applies = view.FullApplyCount;
            view.RefreshViewport(viewport);
            Check(view.FullApplyCount == applies && Math.Abs(viewport.VerticalOffset - viewport.ScrollableHeight) < .5,
                $"visual-tree return opens newest without rebuilding (applies={applies}/{view.FullApplyCount}, offset={viewport.VerticalOffset}/{viewport.ScrollableHeight})");
            view.DetachViewport();
            view.ClearMessages();
        }
        Cache();
        LayoutConstraints();
        FenwickMatchesLinear();
        PrependKeepsExactAnchor();
        Console.WriteLine($"PASS r33 conversation performance: {_checks} assertions (bottom-first, heights, inertia budget/layout, detached lifecycle, LRU).");
    }

    private static void LayoutConstraints()
    {
        var window = new OpenCodeConversationWindow();
        window.SetKeys(new[] { "visible", "unrealized", "hidden" });
        Check(window.UpdateLayoutConstraints(760, 1.25), "first finite layout establishes height-cache ownership");
        window.Measure("visible", 160);
        window.Measure("unrealized", 240);
        window.Measure("hidden", 0);
        Check(!window.UpdateLayoutConstraints(758, 1.25) && window.Height("unrealized") == 240,
            "two-DIP rounding preserves measured row heights");
        Check(!window.UpdateLayoutConstraints(0, 1) && window.Height("unrealized") == 240,
            "transient zero viewport does not replace valid layout ownership");
        Check(window.UpdateLayoutConstraints(260, 1.25) && window.Height("unrealized") == 80 && window.Height("hidden") == 0,
            "width change drops stale measured heights without unhiding logical rows");
        window.Measure("unrealized", 320);
        Check(window.UpdateLayoutConstraints(260, 1) && window.Height("unrealized") == 80,
            "125-to-100-percent DPI change invalidates at identical DIP width");
        Check(window.UpdateLayoutConstraints(760, 1) && window.Extent == 160,
            "widen restores estimates and recalculates extent");
        window.Measure("visible", 160);
        Check(window.UpdateLayoutConstraints(760, 1.25) && window.Height("visible") == 80,
            "100-to-125-percent DPI return also invalidates");

        var view = new OpenCodeConversationView { IsLoaded = true };
        view.RaiseLoadedForTest();
        var root = view.XamlRoot!;
        var invalidations = view.MeasureInvalidations;
        root.RasterizationScale = 1.25;
        root.RaiseChangedForTest();
        Check(view.MeasureInvalidations > invalidations, "loaded conversation remeasures after DPI change");
        view.DetachViewport();
        invalidations = view.MeasureInvalidations;
        root.RasterizationScale = 1;
        root.RaiseChangedForTest();
        Check(view.MeasureInvalidations == invalidations, "parked conversation defers DPI reflow until restoration");
        view.RefreshLayoutConstraints(260);
        Check(view.MeasureInvalidations > invalidations, "explicit parked restoration uses current host width and scale");
        view.IsLoaded = false;
        view.RaiseUnloadedForTest();
        invalidations = view.MeasureInvalidations;
        root.RasterizationScale = 1.25;
        root.RaiseChangedForTest();
        Check(view.MeasureInvalidations == invalidations, "unloaded conversation unsubscribes DPI observer");
    }

    private static ScrollView Viewport(OpenCodeConversationView view)
    {
        var viewport = new ScrollView { Content = view, ViewportHeight = 480 };
        viewport.LayoutForTest = () =>
        {
            foreach (var element in view.Children.OfType<FrameworkElement>())
                if (element.Height <= 0) element.ActualHeight = Math.Max(0, 160 - element.Margin.Top - element.Margin.Bottom);
            var top = view.Padding.Top;
            foreach (var element in view.Children.OfType<FrameworkElement>())
            {
                element.TestTop = top + element.Margin.Top;
                top += (element.Height > 0 ? element.Height : element.ActualHeight) + element.Margin.Top + element.Margin.Bottom;
            }
            viewport.ScrollableHeight = Math.Max(0, top + view.Padding.Bottom - viewport.ViewportHeight);
            view.RaiseLayoutUpdatedForTest();
        };
        return viewport;
    }

    private static void FenwickMatchesLinear()
    {
        var model = new OpenCodeConversationWindow();
        var keys = Enumerable.Range(0, 70).Select(i => "row_" + i).ToList();
        var measured = new Dictionary<string, double>(StringComparer.Ordinal);
        var estimates = new Dictionary<string, double>(StringComparer.Ordinal);
        var estimate = 80d;
        void StructureChanged()
        {
            foreach (var stale in measured.Keys.Where(key => !keys.Contains(key)).ToArray()) measured.Remove(stale);
            foreach (var stale in estimates.Keys.Where(key => !keys.Contains(key)).ToArray()) estimates.Remove(stale);
            estimate = measured.Values.Any(height => height > 0) ? Math.Clamp(measured.Values.Where(value => value > 0).Average(), 64, 320) : 80;
            foreach (var key in keys) estimates.TryAdd(key, estimate);
            model.SetKeys(keys.ToArray());
            Check(model.EstimatedHeight == estimate, "structural edit uses clamped measured mean");
        }
        void Measure(int index, double height)
        {
            model.Measure(keys[index], height);
            measured[keys[index]] = height;
        }
        void Compare()
        {
            var heights = keys.Select(key => measured.GetValueOrDefault(key, estimates[key])).ToArray();
            var extent = heights.Sum();
            Check(Math.Abs(model.Extent - extent) < 1e-6, "indexed extent equals simple sum");
            var offsets = Enumerable.Range(0, 37).Select(i => i * 173d + 0.125)
                .Concat(new[] { -20d, 0, extent, extent + 1 });
            foreach (var offset in offsets)
            {
                var low = Math.Max(0, offset - 115);
                var high = offset + 413;
                var start = 0; var before = 0d;
                while (start < heights.Length && before + heights[start] <= low) before += heights[start++];
                var end = start; var top = before;
                while (end < heights.Length && top < high) top += heights[end++];
                var actual = model.Select(offset, 298, 115);
                Check(actual.Start == start && actual.End == end && Math.Abs(actual.Before - before) < 1e-6
                    && Math.Abs(actual.After - (extent - top)) < 1e-6, "indexed range and both spacers match linear scan");
                var anchorIndex = 0; top = 0;
                while (anchorIndex < heights.Length && (heights[anchorIndex] == 0 || top + heights[anchorIndex] <= offset))
                    top += heights[anchorIndex++];
                if (anchorIndex == heights.Length) { anchorIndex--; top -= heights[anchorIndex]; }
                var anchor = model.Capture(offset);
                Check(anchor is { } value && value.Key == keys[anchorIndex] && Math.Abs(value.Offset - (offset - top)) < 1e-6,
                    "indexed anchor matches linear scan, including hidden rows and out-of-range fallback");
                Check(Math.Abs(model.Restore(anchor, -1) - offset) < 1e-6, "indexed prefix restores intra-row offset");
            }
        }
        StructureChanged(); Compare();
        for (var i = 0; i < keys.Count; i += 2) Measure(i, i % 4 == 0 ? 0 : 390);
        Compare();
        var saved = model.Capture(484);
        keys.InsertRange(0, new[] { "prepend_a", "prepend_b" });
        StructureChanged(); Compare();
        Check(model.Height("prepend_a") == 320 && model.Height("row_1") == 80
            && model.Capture(model.Restore(saved, -1))?.Key == saved?.Key, "prepend estimates new rows only, keeps existing spacers, and restores the original key");
        Measure(0, 25);
        keys.Insert(29, "insert");
        StructureChanged(); Compare();
        Check(model.UpdateLayoutConstraints(500, 1), "width invalidation accepted");
        foreach (var key in measured.Where(pair => pair.Value > 0).Select(pair => pair.Key).ToArray()) measured.Remove(key);
        foreach (var key in keys) estimates[key] = 80;
        Compare();
        for (var i = 0; i < keys.Count; i++) Measure(i, 0);
        Compare();
        Check(model.Select(0, 0, 0) == new OpenCodeConversationWindow.Range(keys.Count, keys.Count, 0, 0),
            "all-hidden exact boundary skips all zero-height rows");
        Check(model.Restore(new("absent", 3), 17) == 17, "missing anchor retains fallback");

        // Kind-specific compact estimates prevent thousand-DIP overshoots when prepending collapsed pages.
        var compact = new OpenCodeConversationWindow();
        compact.SetKeys(new[] { "cur_0", "cur_1" });
        compact.Measure("cur_0", 240);
        compact.Measure("cur_1", 240);
        var anchorBefore = compact.Capture(12);
        var prepended = Enumerable.Range(0, 100).Select(i => "old_" + i).Concat(new[] { "cur_0", "cur_1" }).ToArray();
        compact.SetKeys(prepended);
        for (var i = 0; i < 70; i++) compact.Measure("old_" + i, 0);
        for (var i = 70; i < 95; i++) compact.Estimate("old_" + i, 30);
        for (var i = 95; i < 100; i++) compact.Estimate("old_" + i, 68);
        var expectedBefore = 25 * 30.0 + 5 * 68.0;
        Check(Math.Abs(compact.Restore(anchorBefore, -1) - (expectedBefore + 12)) < 1e-6,
            "100-row collapsed prepend uses exact 0/30/compact prefix instead of flat prose mean");
        var beforeMeasure = compact.Restore(anchorBefore, -1);
        for (var i = 70; i < 95; i++) compact.Measure("old_" + i, 30);
        Check(Math.Abs(compact.Restore(anchorBefore, -1) - beforeMeasure) < 1e-6,
            "realizing 25 collapsed 30-DIP rows above the anchor produces zero scroll jump");
        Check(!compact.Estimate("cur_0", 30) && compact.Height("cur_0") == 240,
            "kind estimate never overwrites a real positive measurement");
    }

    internal static OpenCodeConversationWindow Window(OpenCodeConversationView view)
        => (OpenCodeConversationWindow)typeof(OpenCodeConversationView).GetField("_window", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(view)!;

    private static void PrependKeepsExactAnchor()
    {
        var messages = Enumerable.Range(40, 80).Select(i => new OpenCodeMessage
        { Id = "r33_" + i, Type = "user", Text = "question", Time = new() { Created = i + 1 } }).ToList();
        var view = new OpenCodeConversationView { IsLoaded = true, TestTop = 0 };
        var viewport = Viewport(view);
        view.ActivateViewport(viewport);
        view.ApplyMessages(messages);
        viewport.ScrollForTest(view.Padding.Top + 37, intermediate: false);
        CompositionTarget.Frame();
        viewport.LayoutForTest!();
        var previous = viewport.VerticalOffset;
        var scrolls = viewport.ScrollCalls;
        view.PreserveReadingAnchor(viewport, () => true);
        messages.InsertRange(0, Enumerable.Range(0, 40).Select(i => new OpenCodeMessage
        { Id = "r33_" + i, Type = "user", Text = "older", Time = new() { Created = i + 1 } }));
        view.ApplyMessages(messages);
        var prefix = Window(view).Restore(new("r33_40", 0), -1);
        Check(Math.Abs(viewport.VerticalOffset - (previous + 40 * 160)) < .5 && Realized(view).Contains(40),
            $"prepend keeps the realized anchor at the same intra-row offset (previous={previous}, current={viewport.VerticalOffset}, "
            + $"estimate={Window(view).EstimatedHeight}, prefix={prefix}, "
            + $"realized={string.Join(',', Realized(view))})");
        viewport.LayoutForTest!();
        CompositionTarget.Frame();
        Check(viewport.ScrollCalls == scrolls + 1 && viewport.LastScrollAnimation == ScrollingAnimationMode.Disabled,
            "exact prepend issues one non-animated offset adjustment");
        view.DetachViewport();
        view.ClearMessages();
    }

    private static List<int> Realized(OpenCodeConversationView view)
        => ((IEnumerable)typeof(OpenCodeConversationView).GetField("_entries", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(view)!).Cast<object>().Where(entry => (bool)entry.GetType()
                .GetProperty("Realized", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(entry)!)
            .Select(entry => int.Parse(((string)entry.GetType().GetProperty("Key")!.GetValue(entry)!)[4..])).ToList();

    private static void Cache()
    {
        var evicted = new List<string>();
        var cache = new OpenCodeConversationViewCache<(int Generation, string Session), string>(4, evicted.Add);
        Check(!cache.TryTake((1, "A"), out _), "view cache miss");
        foreach (var id in new[] { "A", "B", "C", "D" }) cache.Retain((1, id), id);
        Check(cache.TryTake((1, "A"), out var a) && a == "A", "view cache hit takes tree without eviction");
        cache.Retain((1, "A"), a);
        cache.Retain((1, "E"), "E");
        Check(cache.Count == 4 && evicted.SequenceEqual(new[] { "B" }), "one active + four inactive and strict LRU eviction");
        cache.RemoveWhere(key => key.Session == "C");
        Check(evicted.Contains("C") && !cache.TryTake((1, "C"), out _), "tab close evicts");
        Check(!cache.TryTake((2, "A"), out _), "source/generation cannot hit prior binding");
        cache.RemoveWhere(key => key.Generation != 2);
        Check(cache.Count == 0 && evicted.Contains("A"), "source/generation invalidation tears down cached views");
        cache.Retain((2, "A"), "new A");
        cache.Clear();
        Check(cache.Count == 0 && evicted.Contains("new A"), "unload/disconnect clears every retained slot");
    }
}
