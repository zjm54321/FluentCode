using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

internal static partial class Program
{
    private static OpenCodeMessage WindowSnapshot(OpenCodeConversationView view, int index)
    {
        var entries = (IList)typeof(OpenCodeConversationView).GetField("_entries", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!;
        var entry = entries[index]!;
        return (OpenCodeMessage)entry.GetType().GetProperty("Snapshot", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(entry)!;
    }

    /// <summary>
    /// A synthetic newest page of 100 messages shaped like the measured sizes (median 1,423 KiB of JSON, largest
    /// message 138 KiB; 90th percentile 4,512 KiB and 867 KiB): prompts, reasoning, replies and tool calls whose
    /// state holds JSON input and long output, ASCII mixed with CJK. Serialized as the server would send it.
    /// </summary>
    private static byte[] SyntheticMessagePage(int targetKiB, int largestKiB, int rows = 100)
    {
        string Text(int seed, int length)
        {
            var words = new[] { "build", "测试", "window", "结果", "refresh", "path/to/file.cs", "error:", "完成", "session", "42" };
            var text = new System.Text.StringBuilder(length + 16);
            for (var i = seed; text.Length < length; i++) text.Append(words[i * 7 % words.Length]).Append(i % 9 == 0 ? '\n' : ' ');
            return text.ToString(0, length);
        }
        return SyntheticMessagePage(targetKiB, largestKiB, Text, 1d, rows);
    }

    private static byte[] SyntheticMessagePage(int targetKiB, int largestKiB, Func<int, int, string> Text, double scale, int rows)
    {
        var unit = Math.Max(64, (int)((targetKiB - largestKiB) * 1024 / rows / 12 * scale));
        var messages = Enumerable.Range(0, rows).Select(index => index % 4 == 0
            ? new OpenCodeMessage { Id = "msg_mem_" + index, Type = "user", Time = new() { Created = index + 1 }, Text = Text(index, unit) }
            : new OpenCodeMessage
            {
                Id = "msg_mem_" + index, Type = "assistant", Time = new() { Created = index + 1, Completed = index + 2 },
                Content = new()
                {
                    new() { Id = "part_mem_r" + index, Type = "reasoning", Text = Text(index + 1, 2 * unit) },
                    new() { Id = "part_mem_a" + index, Type = "tool", Name = "bash", State = JsonSerializer.SerializeToElement(new
                        { status = "completed", input = new { command = Text(index + 2, unit / 4), description = "step " + index },
                          output = Text(index + 3, index == rows / 2 ? largestKiB * 1024 * 3 / 4 : 4 * unit), metadata = new { exit = 0, truncated = false } }) },
                    new() { Id = "part_mem_b" + index, Type = "tool", Name = "read", State = JsonSerializer.SerializeToElement(new
                        { status = "completed", input = new { filePath = "src/area/file" + index + ".cs", offset = index, limit = 200 },
                          output = Text(index + 4, 5 * unit), metadata = new { lines = 200 } }) },
                    new() { Id = "part_mem_t" + index, Type = "text", Text = Text(index + 5, 3 * unit) },
                },
            }).Reverse().ToList();
        var json = JsonSerializer.SerializeToUtf8Bytes(new { data = messages, cursor = new { next = "cursor" } }, OpenCodeJson.Options);
        var ratio = targetKiB * 1024d / json.Length;
        return Math.Abs(ratio - 1) < 0.03 ? json : SyntheticMessagePage(targetKiB, largestKiB, Text, scale * ratio, rows);
    }

    /// <summary>
    /// Where the time of accepting a newest page goes, for synthetic pages of the measured sizes (newest 30:
    /// median 531 KiB, 90th percentile 1,956 KiB; newest 100: 1,423 and 4,512 KiB). "parse" runs off the UI
    /// thread in the app; the other columns run on it, in this order: the reducer's snapshot merge (every
    /// message to a JSON node and back to a new object), the size estimate (the first fingerprint of each of
    /// those objects), the page's id bookkeeping (merge and revert projection), and the view's apply. The
    /// apply is the headless one: rows are built, nothing is measured or drawn, and without a viewport every
    /// row is built. Median of six runs after two warm-up runs; each run uses fresh objects.
    /// </summary>
    private static void AcceptanceCost()
    {
        static double Ms(long from) => Stopwatch.GetElapsedTime(from).TotalMilliseconds;
        static FieldInfo Field(object value, string name) => value.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
        static object? Call(object value, string name, params object?[] args)
            => value.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(value, args);
        using var client = new OpenCodeClient(new System.Net.Http.HttpClient(),
            new() { BaseUrl = "https://offline.invalid", AuthenticationMode = OpenCodeAuthenticationMode.None }, true);
        foreach (var (name, rows, targetKiB, largestKiB) in new[] { ("p50/30", 30, 531, 138), ("p90/30", 30, 1956, 867), ("p50/100", 100, 1423, 138), ("p90/100", 100, 4512, 867) })
        {
            var json = SyntheticMessagePage(targetKiB, largestKiB, rows);
            var samples = new System.Collections.Generic.List<double[]>();
            for (var run = 0; run < 8; run++)
            {
                var started = Stopwatch.GetTimestamp();
                System.Collections.Generic.List<OpenCodeMessage> page;
                using (var document = JsonDocument.Parse(json)) page = document.RootElement.Deserialize<OpenCodeSessionMessagesResponse>(OpenCodeJson.Options)!.Data!;
                var parse = Ms(started);
                started = Stopwatch.GetTimestamp();
                page.Reverse();
                var merged = new OpenCodeEventReducer("ses_cost").MergeSnapshot(page, 0);
                var merge = Ms(started);
                Check(merged.Count == rows && !ReferenceEquals(merged[0], page[0]), "accept." + name + ".the-reducer-hands-the-page-new-message-objects");
                var view = new OpenCodeConversationView();
                started = Stopwatch.GetTimestamp();
                long estimate = 0;
                foreach (var message in merged) estimate += view.EstimateMessageBytes(message);
                var fingerprints = Ms(started);
                var host = new FluentCode.Pages.OpenCodePage(new FluentCode.Services.Notifications.OpenCodePageSource("accept-cost", 1, () => client));
                Field(host, "_messageHistoryBoundaryKnown").SetValue(host, true);
                Field(host, "_messageHistoryNeedsState").SetValue(host, false);
                ((System.Collections.Generic.List<OpenCodeMessage>)Field(host, "_latestMessages").GetValue(host)!).AddRange(merged);
                started = Stopwatch.GetTimestamp();
                var projected = Call(host, "ProjectMessageHistory", Call(host, "MergeMessageHistory"));
                var projection = Ms(started);
                started = Stopwatch.GetTimestamp();
                view.ApplyMessages(merged);
                var apply = Ms(started);
                GC.KeepAlive(projected);
                if (run >= 2) samples.Add(new[] { parse, merge, fingerprints, projection, apply });
                Check(estimate > 2L * targetKiB * 1024 * 9 / 10, "accept." + name + ".the-estimate-covers-the-page");
            }
            double Median(int column) { var values = samples.Select(sample => sample[column]).OrderBy(value => value).ToArray(); return (values[2] + values[3]) / 2; }
            Console.WriteLine(FormattableString.Invariant($"ACCEPT {name}: rows={rows} json_kib={json.Length / 1024} parse_ms={Median(0):F1} | ui: merge_ms={Median(1):F1} fingerprints_ms={Median(2):F1} projection_ms={Median(3):F2} apply_ms={Median(4):F1} ui_total_ms={Median(1) + Median(2) + Median(3) + Median(4):F1}"));
            Check(Math.Abs(json.Length / 1024d / targetKiB - 1) < 0.05, "accept." + name + ".synthetic-page-has-the-measured-size");
        }
    }

    /// <summary>
    /// What kept windows really hold in managed memory, against the estimate the page budgets with
    /// (OpenCodeConversationView.EstimateMessageBytes). Each window is deserialized as OpenCodeClient does; the
    /// last stage also renders it once, so its messages carry what a window left by the user carries. Without a
    /// viewport every part is realized here, which is the most a window can hold.
    /// </summary>
    private static void KeptWindowMemory()
    {
        const double MiB = 1024d * 1024d;
        foreach (var (name, targetKiB, largestKiB, count) in new[] { ("p50", 1423, 138, 10), ("p90", 4512, 867, 3) })
        {
            var json = SyntheticMessagePage(targetKiB, largestKiB);
            long estimate = 0, managed = 0;
            foreach (var stage in new[] { "messages", "messages+fingerprint", "messages+fingerprint+rendered-once" })
            {
                var view = new OpenCodeConversationView();
                var windows = new System.Collections.Generic.List<System.Collections.Generic.List<OpenCodeMessage>>();
                estimate = 0;
                var before = GC.GetTotalMemory(true);
                for (var window = 0; window < count; window++)
                {
                    using var document = JsonDocument.Parse(json);
                    var page = document.RootElement.Deserialize<OpenCodeSessionMessagesResponse>(OpenCodeJson.Options)!.Data!;
                    page.Reverse();
                    if (stage != "messages") foreach (var message in page) estimate += view.EstimateMessageBytes(message);
                    if (stage.EndsWith("rendered-once", StringComparison.Ordinal)) { view.ApplyMessages(page); view.ClearMessages(); }
                    windows.Add(page);
                }
                managed = GC.GetTotalMemory(true) - before;
                Console.WriteLine(FormattableString.Invariant($"KEPTMEM {name} {stage}: windows={count} rows=100 json_kib={json.Length / 1024} managed_mib_per_window={managed / count / MiB:F2}"));
                GC.KeepAlive(windows);
            }
            Console.WriteLine(FormattableString.Invariant($"KEPTMEM {name}: estimate_mib_per_window={estimate / count / MiB:F2} managed_per_estimate={(double)managed / estimate:F2} ten_windows_estimate_mib={10 * estimate / count / MiB:F1} ten_windows_managed_mib={10 * managed / count / MiB:F1}"));
            Check(Math.Abs(json.Length / 1024d / targetKiB - 1) < 0.05, "keptmem." + name + ".synthetic-page-has-the-measured-size");
            // 48 MiB of estimate is the total budget; three times that stays under 150 MB of managed memory.
            Check(managed > estimate && managed <= 3.0 * estimate, "keptmem." + name + ".managed-memory-is-between-one-and-three-times-the-estimate");
            Check(name != "p50" || 10 * estimate / count <= 48 * MiB, "keptmem.ten-median-windows-fit-the-total-budget");
            Check(estimate / count <= 12 * MiB, "keptmem." + name + ".one-window-fits-the-window-budget");
        }
    }

    private static async Task LargeNewestTailRetention()
    {
        using var fixture = new Fixture("large-newest-tail");
        await fixture.Page.Switch("ses_root");
        var page = fixture.Page;
        const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
        FieldInfo Field(string name) => page.GetType().GetField(name, Flags)!;
        object? Call(string name, params object?[] args) => page.GetType().GetMethods(Flags)
            .Single(method => method.Name == name && method.GetParameters().Length == args.Length).Invoke(page, args);
        var binding = Field("_messageBinding").GetValue(page)!;
        var directory = (string)binding.GetType().GetProperty("Directory")!.GetValue(binding)!;
        var messages = Enumerable.Range(0, 30).Select(i => new OpenCodeMessage
        { Id = "msg_large_" + i, Type = "user", Text = new string('x', 350000) }).ToList();
        Field("_latestMessages").SetValue(page, messages);
        Field("_olderMessages").SetValue(page, new System.Collections.Generic.List<OpenCodeMessage>());
        Field("_messageWindowAccepted").SetValue(page, true);
        Field("_messageHistoryBoundaryKnown").SetValue(page, true);
        Field("_messageHistoryNeedsState").SetValue(page, false);
        Call("UpdateMessageWindowBudget");
        Call("RetainMessageWindow");
        var kept = (IList)Field("_retainedMessageWindows").GetValue(page)!;
        Check(kept.Count == 1, "large newest 30-row page retains a window rather than rejecting the whole session");
        var slot = kept[0]!;
        object Value(string name) => slot.GetType().GetProperty(name)!.GetValue(slot)!;
        var tail = (System.Collections.Generic.List<OpenCodeMessage>)Value("Latest");
        Check(tail.Count is > 0 and < 30 && tail[^1].Id == messages[^1].Id
            && tail.Select(message => message.Id).SequenceEqual(messages.TakeLast(tail.Count).Select(message => message.Id)),
            "large page retains contiguous newest budget-fitting rows without skipping");
        Check((long)Value("Bytes") <= 12L * 1024 * 1024 && (bool)Value("Tail")
            && ((IList)Value("Older")).Count == 0, "tail stays within original 12MiB budget and drops old cursor chain");
        for (var i = 0; i < 13; i++)
        {
            Call("BeginSessionMessageBinding", "ses_root", directory);
            Check(Field("_messageWindowPreview").GetValue(page) is not null,
                "large-tail repeated return " + i + " hits retained rows");
            Call("RetainMessageWindow");
            kept = (IList)Field("_retainedMessageWindows").GetValue(page)!;
            Check(kept.Count == 1, "large-tail repeated return keeps one bounded window " + i);
        }
        Check(page.MessageWindowSerializationCount == 0, "large tail transfer does not serialize message buffers");
        for (var i = 0; i < 6; i++)
        {
            Call("BeginSessionMessageBinding", "ses_budget_" + i, "/budget/" + i);
            Field("_latestMessages").SetValue(page, messages);
            Field("_messageWindowAccepted").SetValue(page, true);
            Field("_messageHistoryBoundaryKnown").SetValue(page, true);
            Field("_messageHistoryNeedsState").SetValue(page, false);
            Call("UpdateMessageWindowBudget");
            Call("RetainMessageWindow");
        }
        kept = (IList)Field("_retainedMessageWindows").GetValue(page)!;
        var total = kept.Cast<object>().Sum(window => (long)window.GetType().GetProperty("Bytes")!.GetValue(window)!);
        Check(total <= 48L * 1024 * 1024, "multiple large tails respect unchanged 48MiB total and trimming terminates");
    }

    private static void RefreshedWindowProjection()
    {
        var view = new OpenCodeConversationView();
        var messages = new[]
        {
            new OpenCodeMessage { Id = "msg_refresh_user_old", Type = "user", Text = "old turn" },
            new OpenCodeMessage { Id = "msg_refresh_old", Type = "assistant", Content = new() { new() { Id = "part_refresh_old", Type = "text", Text = "old reply" } } },
            new OpenCodeMessage { Id = "msg_refresh_user", Type = "user", Text = "latest turn" },
            new OpenCodeMessage { Id = "msg_refresh_latest", Type = "assistant", Content = new()
                { new() { Id = "part_refresh_text", Type = "text", Text = "reply" }, new() { Id = "part_refresh_reasoning", Type = "reasoning", Text = "thinking" } } },
        };
        view.ApplyMessages(messages);
        var applies = view.FullApplyCount;
        var version = view.RenderVersion;
        var owner = new object();
        view.BindIncrementalSnapshot(owner, 4);
        var equal = messages.Select(message => message with { Content = message.Content?.Select(part => part with { }).ToList() }).ToArray();
        Check(view.TryApplyRefreshedMessages(equal), "refresh.same-authoritative-window-is-accepted");
        Check(view.FullApplyCount == applies && view.RenderVersion == version, "refresh.unchanged-window-does-not-project-or-invalidate-layout");
        Check(!view.TryApplyMessageChanges(new[] { equal[3] }, owner, 4, 5), "refresh.unchanged-REST-retires-reducer-baseline");
        var projections = OpenCodeConversationView.MessageProjectionsComputed;
        view.ClearMessages();
        view.ApplyMessages(equal);
        Check(OpenCodeConversationView.MessageProjectionsComputed == projections, "refresh.equal-GET-versions-reuse-presentations-on-next-cached-return");
        applies = view.FullApplyCount;
        var text = equal.ToArray();
        text[3] = equal[3] with { Content = equal[3].Content!.Select(part => part.Type == "text" ? part with { Text = "reply grew" } : part).ToList() };
        Check(view.TryApplyRefreshedMessages(text) && view.FullApplyCount == applies && view.FastApplyCount == 1,
            "refresh.latest-text-change-uses-sparse-path");
        Check(WindowSnapshot(view, 3).Content![0].Text == "reply grew", "refresh.sparse-text-publishes-accepted-snapshot");
        var reasoning = text.ToArray();
        reasoning[3] = text[3] with { Content = text[3].Content!.Select(part => part.Type == "reasoning" ? part with { Text = "thinking grew" } : part).ToList() };
        Check(view.TryApplyRefreshedMessages(reasoning) && view.FullApplyCount == applies && view.FastApplyCount == 2,
            "refresh.latest-reasoning-change-uses-sparse-path");
        version = view.RenderVersion;
        var historical = reasoning.ToArray();
        historical[1] = historical[1] with { Content = new() { historical[1].Content![0] with { Text = "historical correction" } } };
        Check(!view.TryApplyRefreshedMessages(historical), "refresh.historical-correction-requires-full-path");
        Check(view.RenderVersion == version && WindowSnapshot(view, 1).Content![0].Text == "old reply",
            "refresh.failed-sparse-validation-leaves-visual-snapshot-unchanged");
        var metadata = reasoning.ToArray();
        metadata[3] = metadata[3] with { Metadata = JsonSerializer.SerializeToElement(new { summary = "authoritative correction" }) };
        Check(!view.TryApplyRefreshedMessages(metadata), "refresh.metadata-change-requires-full-path");
        var membership = reasoning.ToArray();
        membership[3] = membership[3] with { Content = membership[3].Content!.Append(new OpenCodeContentPart { Id = "part_added", Type = "text", Text = "new part" }).ToList() };
        Check(!view.TryApplyRefreshedMessages(membership), "refresh.part-membership-change-requires-full-path");
        Check(!view.TryApplyRefreshedMessages(reasoning.Reverse().ToArray()), "refresh.message-order-change-requires-full-path");
        Check(!view.TryApplyRefreshedMessages(reasoning.Take(3).ToArray()), "refresh.message-removal-requires-full-path");
        var instruction = reasoning.ToArray();
        instruction[3] = instruction[3] with { InstructionBody = "new nonserialized instruction body" };
        Check(!view.TryApplyRefreshedMessages(instruction), "refresh.nonserialized-instruction-change-requires-full-path");
        Check(view.RenderVersion == version, "refresh.all-structural-fallbacks-validate-before-visual-mutation");

        var tools = reasoning.ToArray();
        tools[3] = tools[3] with { Content = new() { new() { Id = "part_refresh_tool", Type = "tool", Name = "bash",
            State = JsonSerializer.SerializeToElement(new { status = "running", input = new { command = "echo fixture" } }) } } };
        view.ApplyMessages(tools);
        version = view.RenderVersion;
        var completed = tools.ToArray();
        completed[3] = tools[3] with { Content = new() { tools[3].Content![0] with { State = JsonSerializer.SerializeToElement(new { status = "completed", output = "fixture" }) } } };
        Check(!view.TryApplyRefreshedMessages(completed), "refresh.tool-state-change-requires-full-path");
        Check(view.RenderVersion == version, "refresh.tool-fallback-leaves-running-presentation-intact");
        Check(view.EstimateMessageBytes(new OpenCodeMessage { Id = "msg_instruction_budget", Type = "system", InstructionBody = new string('x', 2 * 1024 * 1024) })
            > 2 * 1024 * 1024, "refresh.cache-byte-budget-includes-JSON-ignored-instruction-body");
        Console.WriteLine("PASS authoritative refresh: equal-version presentation reuse, latest text/reasoning sparse apply, structural/history/tool fallback, instruction-body budget.");
    }

    private static async Task DenseCachedSwitch(string repo)
    {
        using var fixture = new Fixture("endpoint_dense_" + Guid.NewGuid().ToString("N"));
        var page = fixture.Page;
        var history = Enumerable.Range(0, 600).Select(index => new OpenCodeMessage
        {
            Id = "msg_dense_" + index, Type = index % 2 == 0 ? "user" : "assistant",
            Time = new() { Created = index + 1, Completed = index + 2 },
            Text = index % 2 == 0 ? "dense question " + index : null,
            Content = index % 2 == 0 ? null : new()
            {
                new() { Id = "part_dense_" + index, Type = "text", Text = new string('x', 160) },
            },
        }).ToList();
        page.FixtureMessageWindows["ses_dense_A"] = history;
        // The aggregate retained-row budget is 600: an empty B leaves all 600 cached A rows resident.
        page.FixtureMessageWindows["ses_dense_B"] = new();
        var view = page.Conversation;
        view.IsLoaded = true;
        var viewport = new ScrollView { Content = view, ViewportHeight = 480 };
        viewport.LayoutForTest = () =>
        {
            foreach (var element in view.Children.OfType<FrameworkElement>())
                if (element.Height <= 0) element.ActualHeight = 80;
            viewport.ScrollableHeight = Math.Max(0, view.Children.OfType<FrameworkElement>()
                .Sum(element => (element.Height > 0 ? element.Height : element.ActualHeight)
                    + element.Margin.Top + element.Margin.Bottom) - viewport.ViewportHeight);
            view.RaiseLayoutUpdatedForTest();
        };
        view.RefreshViewport(viewport);
        await page.Switch("ses_dense_A");
        viewport.LayoutForTest();
        CompositionTarget.Frame();
        var serializations = page.MessageWindowSerializationCount;
        await page.Switch("ses_dense_B");
        viewport.LayoutForTest();
        CompositionTarget.Frame();
        // A fresh authoritative DTO version, as on a real GET; cached A still owns its original buffers.
        page.FixtureMessageWindows["ses_dense_A"] = history.Select(message => message with
        {
            Content = message.Content?.Select(part => part with { }).ToList(),
        }).ToList();
        var applies = view.FullApplyCount;
        var layouts = view.UpdateLayoutCount;
        var fingerprints = view.MessageFingerprintRequestCount;
        var parts = OpenCodeConversationView.PartFingerprintsComputed;
        var projections = OpenCodeConversationView.MessageProjectionsComputed;
        var started = Stopwatch.GetTimestamp();
        await page.Switch("ses_dense_A");
        for (var frame = 0; frame < 4; frame++)
        {
            viewport.LayoutForTest(); // Native layout precedes CompositionTarget.Rendering.
            CompositionTarget.Frame();
        }
        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        // Before measurements: artifacts/switchperf-return-before-20261107T0504, same 600-row fixture.
        Console.WriteLine($"SWITCHPERF dense A-B-A before/after: full_applies=2/{view.FullApplyCount - applies} forced_layouts=5/{view.UpdateLayoutCount - layouts} outgoing_buffer_serializations=2/{page.MessageWindowSerializationCount - serializations} fingerprint_requests=1200/{view.MessageFingerprintRequestCount - fingerprints} part_fingerprints=2/{OpenCodeConversationView.PartFingerprintsComputed - parts} elapsed_ms=12.43/{elapsed:F2} (informational)");
        Console.WriteLine($"SWITCHPERF accepted-version reuse: new_message_projections={OpenCodeConversationView.MessageProjectionsComputed - projections} offscreen_parts_skipped={view.UnrealizedPartsSkipped}");
        Check(((ICollection)typeof(OpenCodeConversationView).GetField("_entries", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(view)!).Count == 600, "dense.cached-return-preserves-all-600-rows");
        Check(view.FullApplyCount - applies <= 1, "dense.cached-return-at-most-one-full-apply");
        Check(view.UpdateLayoutCount - layouts <= 1, "dense.cached-return-at-most-one-forced-layout");
        Check(page.MessageWindowSerializationCount == serializations, "dense.outgoing-buffers-not-serialized");
        Check(!File.ReadAllText(Path.Combine(repo, "src/FluentCode/Pages/OpenCodePage.MessageBinding.cs"))
            .Contains("JsonSerializer.Serialize", StringComparison.Ordinal), "dense.production-retention-has-no-JSON-serialization");
        var offset = viewport.VerticalOffset;
        var renderVersion = view.RenderVersion;
        Check(view.TryApplyRefreshedMessages(page.FixtureMessageWindows["ses_dense_A"]), "dense.unchanged-post-frame-refresh-is-accepted");
        Check(viewport.VerticalOffset == offset && view.RenderVersion == renderVersion, "dense.same-window-refresh-keeps-reader-anchor-and-layout-version");
        view.IsLoaded = false;
        view.RaiseUnloadedForTest();
    }
}
