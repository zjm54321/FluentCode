using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Pages;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;

internal static partial class Program
{
    private static Task HomeAttentionTruthTable()
    {
        var now = new DateTimeOffset(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);
        var completedAt = now.AddDays(-24).ToUnixTimeMilliseconds();
        var project = new OpenCodeHomeProjectKey("home-source", "/project/worktree");
        var info = new OpenCodeSessionInfo { Id = "ses_attention", Outcome = "succeeded",
            Time = new() { Updated = completedAt, Idle = completedAt, Viewed = completedAt - 1 } };
        var noCompletion = info with { Outcome = null, Time = new() { Updated = completedAt } };
        var completion = new OpenCodeCompletionMark("succeeded", completedAt);
        OpenCodeSessionUiState State(bool? working = false, bool? pending = false, bool? question = false,
            bool mutationProtected = false, OpenCodeCompletionMark? mark = null, double? viewed = null)
            => new(info.Id!, working, pending, mutationProtected, mark, viewed, OpenCodeStateUnknownReason.None)
                { QuestionPending = question };
        var cases = new (string Name, OpenCodeSessionUiState? State, OpenCodeSessionInfo Info,
            bool Attention, bool Unread, bool Dot, OpenCodeHomeTone Tone)[]
        {
            ("unobserved", null, noCompletion, false, false, false, OpenCodeHomeTone.Unknown),
            ("durable-succeeded", null, info, false, true, true, OpenCodeHomeTone.Succeeded),
            ("durable-failed", null, info with { Outcome = "failed" }, false, true, true, OpenCodeHomeTone.Failed),
            ("durable-interrupted", null, info with { Outcome = "interrupted" }, false, true, true, OpenCodeHomeTone.Interrupted),
            ("durable-viewed", null, info with { Time = info.Time! with { Viewed = completedAt } },
                false, false, false, OpenCodeHomeTone.Succeeded),
            ("state-without-completion", State(), info, false, true, true, OpenCodeHomeTone.Succeeded),
            ("tracked-succeeded", State(mark: completion), info, true, true, true, OpenCodeHomeTone.Succeeded),
            ("tracked-failed", State(mark: new("failed", completedAt)), info with { Outcome = "failed" },
                true, true, true, OpenCodeHomeTone.Failed),
            ("tracked-interrupted", State(mark: new("interrupted", completedAt)), info with { Outcome = "interrupted" },
                true, true, true, OpenCodeHomeTone.Interrupted),
            ("tracked-viewed", State(mark: completion, viewed: completedAt), info,
                false, false, false, OpenCodeHomeTone.Succeeded),
            ("newer-durable-completion", State(mark: completion, viewed: completedAt),
                info with { Time = new() { Updated = completedAt + 1, Idle = completedAt + 1, Viewed = completedAt } },
                false, true, true, OpenCodeHomeTone.Succeeded),
            ("newer-tracked-completion", State(mark: new("succeeded", completedAt + 1)), info,
                true, true, true, OpenCodeHomeTone.Succeeded),
            ("different-durable-outcome", State(mark: completion), info with { Outcome = "failed" },
                false, true, true, OpenCodeHomeTone.Failed),
            ("question-idle", State(question: true), noCompletion, true, false, false, OpenCodeHomeTone.QuestionBlocked),
            ("question-working", State(working: true, pending: null, question: true), noCompletion,
                true, false, false, OpenCodeHomeTone.QuestionBlocked),
            ("permission-idle", State(pending: true), noCompletion, true, false, false, OpenCodeHomeTone.NeedsAction),
            ("permission-working", State(working: true, pending: true), noCompletion,
                true, false, false, OpenCodeHomeTone.WorkingNeedsAction),
            ("working", State(working: true), noCompletion, false, false, false, OpenCodeHomeTone.Working),
            ("working-old-unread", State(working: true, mark: completion), info,
                false, true, false, OpenCodeHomeTone.Working),
            ("protected-only", State(mutationProtected: true), noCompletion,
                false, false, false, OpenCodeHomeTone.NeedsAction),
            ("protected-viewed", State(mutationProtected: true, mark: completion, viewed: completedAt), info,
                false, false, false, OpenCodeHomeTone.NeedsAction),
            ("protected-working-old-unread", State(working: true, mutationProtected: true, mark: completion), info,
                false, true, false, OpenCodeHomeTone.NeedsAction),
            ("unknown-working-tracked-completion", State(working: null, mark: completion), info,
                true, true, true, OpenCodeHomeTone.Succeeded),
            ("unknown-facts", State(working: null, pending: null, question: null), noCompletion,
                false, false, false, OpenCodeHomeTone.Unknown),
        };
        foreach (var item in cases)
        {
            var status = OpenCodePage.TestAdaptHomeStatus(item.State, item.Info);
            var session = new OpenCodeHomeSession(project, item.Info, status);
            var row = OpenCodeHomeProjection.Rows(new(1, [], [session]), null, null, now, TimeZoneInfo.Utc).Single();
            Check(row.NeedsAttention == item.Attention, "home.attention-" + item.Name + ": attention membership matches the agreed rule");
            Check(row.IsUnread == item.Unread && row.ShowUnreadIndicator == item.Dot && row.ShowStatusIndicator == !item.Dot
                && row.Tone == item.Tone, "home.indicators-" + item.Name + ": unread, dot and existing tone stay independent of grouping");
            Check(item.Attention || row.DateGroup == OpenCodeHomeDateGroup.Earlier,
                "home.date-group-" + item.Name + ": ordinary historical rows retain their real date group");
        }
        var history = new OpenCodeHomeSession(project, info with { Id = "ses_history" }, OpenCodePage.TestAdaptHomeStatus(null, info));
        var observed = new OpenCodeHomeSession(project, info with { Id = "ses_observed" }, OpenCodePage.TestAdaptHomeStatus(State(mark: completion), info));
        var today = new OpenCodeHomeSession(project, noCompletion with { Id = "ses_today", Time = new() { Updated = now.ToUnixTimeMilliseconds() } });
        var ordered = OpenCodeHomeProjection.Rows(new(1, [], [history, today, observed]), null, null, now, TimeZoneInfo.Utc);
        Check(ordered.Select(row => row.Session.Info.Id).SequenceEqual(new[] { "ses_observed", "ses_today", "ses_history" }),
            "home.attention-order: observed completion leads; durable-only unread remains in the ordinary date-sorted list");
        return Task.CompletedTask;
    }

    private static async Task HomeRefreshRegressions(Action<bool, string>? check = null)
    {
        check ??= Check;
        var durable = new OpenCodeSessionInfo { Id = "ses_unopened", Outcome = "failed", Time = new() { Updated = 200, Idle = 200, Viewed = 100 } };
        var mark = OpenCodePage.TestAdaptHomeStatus(null, durable);
        OpenCodeHomeSessionRow Row(OpenCodeHomeStatus? status, OpenCodeSessionInfo info)
            => OpenCodeHomeProjection.Rows(new(1, [], [new(new("home-source", "/project/worktree"), info, status)]),
                null, null, DateTimeOffset.UtcNow, TimeZoneInfo.Utc).Single();
        check(mark is { IsUnread: true, Outcome: "failed", CompletedAt: 200 }
            && Row(mark, durable) is { NeedsAttention: false, ShowUnreadIndicator: true },
            "home.unopened-completion: durable unread keeps its dot without notification tracking or attention grouping");
        var viewed = new OpenCodeSessionUiState("ses_unopened", false, false, false, new("failed", 200), 200, OpenCodeStateUnknownReason.None);
        check(OpenCodePage.TestAdaptHomeStatus(viewed, durable)?.IsUnread == false, "home.viewed-monotonic: an accepted local viewed receipt beats older server metadata");
        var newer = durable with { Outcome = "succeeded", Time = new() { Updated = 300, Idle = 300, Viewed = 200 } };
        var newerStatus = OpenCodePage.TestAdaptHomeStatus(viewed, newer);
        check(newerStatus is { IsUnread: true, Outcome: "succeeded", CompletedAt: 300 }
            && !Row(newerStatus, newer).NeedsAttention,
            "home.newer-completion: fresh metadata replaces an older app completion watermark without borrowing its observation provenance");

        using (var server = new HomeRefreshServer())
        using (var client = server.CreateClient())
        {
            var old = Enumerable.Range(0, 100).Select(i => HomeRefreshServer.Info("ses_" + i.ToString("D3"), 1000 - i)).ToArray();
            foreach (var row in old) server.Put(row);
            var page = server.Page(client); page.TestSeedCatalog(old, "cursor_100");
            server.Put(HomeRefreshServer.Info("ses_new", 5000));
            await page.TestCatalogRefresh();
            check(page.TestCatalogCount == 101 && page.TestHomeRootTitle("ses_099") is not null,
                "home.loaded-depth: a new first-page root cannot evict the already loaded displaced last row");
            check(server.MaxConcurrent == 1 && server.ListReads == 2 && server.InfoReads == 1,
                "home.depth-budget: re-read only loaded pages plus the exact displaced fringe, with one HTTP read at a time");
            check(page.TestCatalogCursor == "cursor_100", "home.cursor-frontier: reconciliation keeps a usable refreshed depth cursor");
        }

        if (!Environment.GetCommandLineArgs().Contains("--base-home"))
        {
            using var server = new HomeRefreshServer();
            using var client = server.CreateClient();
            server.Put(HomeRefreshServer.Info("ses_active", 1));
            for (var i = 0; i < 65; i++) server.Put(HomeRefreshServer.Info("ses_arc_" + i, 1000 - i) with
                { Time = new() { Created = 1, Updated = 1000 - i, Archived = 1000 - i } });
            var page = server.Page(client);
            await page.TestCatalogRefresh();
            check(page.TestCatalogCount == 1 && page.TestCatalogCursor is null,
                "home.active-page-excludes-archived: newer archive rows cannot crowd active slots");
            await page.TestArchiveSelection(revision: 0);
            check(page.TestArchivedCount == 0 && server.ArchivedReads == 0, "home.archive-selection-stale: stale event cannot fetch archive");
            await page.TestArchiveSelection();
            check(page.TestArchivedCount == 50 && page.TestArchivedCursor == "cursor_50" && page.TestCatalogCount == 1,
                "home.archived-first-page: explicit archive selection lazily reads separate archived=true root query and cursor");
            await page.TestArchiveSelection();
            check(server.ArchivedReads == 1, "home.archive-selection-loaded: selecting already loaded archive does not reread");
            server.FailArchived = true;
            await page.TestArchivePage();
            check(page.TestArchivedCount == 50 && page.TestArchivedCursor == "cursor_50" && page.TestArchivedFailed && page.TestArchivedMessage is not null,
                "home.archived-page-failure: accepted rows/cursor remain with explicit failure state");
            page.TestEnableHomeRefresh(); await page.TestHomeRefreshCompletion();
            check(server.ArchivedReads == 2, "home.archived-page-no-auto-retry: live catch-up waits after archive failure");
            server.FailArchived = false;
            await page.TestArchivePage();
            check(page.TestArchivedCount == 65 && page.TestArchivedCursor is null && page.TestCatalogCursor is null,
                "home.archived-more: independent continuation never changes active cursor");
            check(!page.TestArchivedFailed && page.TestArchivedMessage is null, "home.archived-page-retry: accepted continuation clears failure state");
            page.TestHomeSelected("ses_active");
            page.TestArchiveEvent("ses_active", true);
            check(page.TestCatalogCount == 0 && page.TestArchivedCount == 66 && page.TestTabPresent("ses_active")
                && page.TestTabArchived("ses_active") && page.RemovedTabs == 0,
                "home.external-archive: moves projections and marks open tab without losing draft/tab");
            page.TestArchiveEvent("ses_active", false);
            check(page.TestCatalogCount == 1 && page.TestArchivedCount == 65 && !page.TestTabArchived("ses_active"),
                "home.external-unarchive: returns active row and clears tab archive state");
        }
        if (!Environment.GetCommandLineArgs().Contains("--base-home"))
        {
            using var server = new HomeRefreshServer { FailArchived = true };
            using var client = server.CreateClient();
            server.Put(HomeRefreshServer.Info("ses_archived", 1) with { Time = new() { Created = 1, Updated = 1, Archived = 1 } });
            var page = server.Page(client);
            await page.TestArchiveSelection();
            check(page.TestArchivedCount == 0 && page.TestArchivedFailed && page.TestArchivedMessage is not null,
                "home.archived-initial-failure: lazy first read exposes explicit failure without active pollution");
            page.TestEnableHomeRefresh(); await page.TestHomeRefreshCompletion();
            check(server.ArchivedReads == 1, "home.archived-initial-no-auto-retry: catch-up does not loop failed first archive read");
            server.FailArchived = false;
            await page.TestArchivePage(refresh: true);
            check(page.TestArchivedCount == 1 && !page.TestArchivedFailed && page.TestArchivedMessage is null,
                "home.archived-initial-reread: explicit refresh recovers first page and clears failure");
        }

        foreach (var kind in new[] { "session.execution.succeeded", "session.execution.failed", "session.execution.interrupted", "session.viewed", "session.moved", "session.archived", "session.unarchived", "session.forked", "session.metadata.updated", "session.usage.updated" })
        {
            using var server = new HomeRefreshServer(); using var client = server.CreateClient();
            var original = HomeRefreshServer.Info("ses_root", 100);
            server.Put(original);
            var page = server.Page(client); var stream = page.TestBeginEvents(); page.TestSeedCatalog([original]);
            if (kind is "session.archived" or "session.unarchived") page.TestHomeSelected("ses_root");
            page.TestEnableHomeRefresh(); await page.TestHomeRefreshCompletion();
            var changed = kind switch
            {
                "session.execution.failed" => original with { Outcome = "failed", Time = new() { Created = 1, Updated = 200, Idle = 200 } },
                "session.execution.interrupted" => original with { Outcome = "interrupted", Time = new() { Created = 1, Updated = 200, Idle = 200 } },
                "session.execution.succeeded" => original with { Outcome = "succeeded", Time = new() { Created = 1, Updated = 200, Idle = 200 } },
                "session.viewed" => original with { Outcome = "succeeded", Time = new() { Created = 1, Updated = 200, Idle = 200, Viewed = 200 } },
                "session.moved" => original with { Location = new() { Directory = "/other-project/worktree" }, Time = new() { Created = 1, Updated = 200 } },
                "session.archived" => original with { Time = new() { Created = 1, Updated = 200, Archived = 200 } },
                "session.forked" => HomeRefreshServer.Info("ses_fork", 200, "/other-project/worktree"),
                _ => original with { Title = "server updated", Time = new() { Created = 1, Updated = 200 } },
            };
            if (kind == "session.unarchived") page.TestSeedCatalog([]);
            server.Put(changed);
            page.TestReceive(stream, HomeEvent(kind, kind == "session.forked" ? "ses_root" : changed.Id!));
            page.TestHomeTimer(makeDue: true); await page.TestHomeRefreshCompletion();
            var row = page.TestHomeRow(changed.Id!);
            if (kind == "session.archived") check(page.TestTabPresent("ses_root") && page.TestTabArchived("ses_root") && page.RemovedTabs == 0,
                "home.sse-external-archive: native SSE preserves open tab and marks archive state");
            if (kind == "session.unarchived") check(page.TestTabPresent("ses_root") && !page.TestTabArchived("ses_root"),
                "home.sse-external-unarchive: native SSE clears open tab archive state");
            var followed = kind switch
            {
                "session.archived" => row is null,
                "session.moved" => row?.Session.Project.Directory == "/other-project/worktree",
                "session.viewed" => row is { IsUnread: false } && row.Session.Status?.CompletedAt == 200,
                "session.execution.succeeded" or "session.execution.failed" or "session.execution.interrupted"
                    => row?.Session.Status is { Working: false, IsUnread: true, CompletedAt: 200 } && row.Session.Status.Outcome == changed.Outcome,
                _ => row?.Session.Info.Title == changed.Title && row?.Updated?.ToUnixTimeMilliseconds() == 200,
            };
            check(followed, "home.native-" + kind + ": an unopened/global-directory root follows the server's accepted metadata");
            check(server.MaxConcurrent == 1 && server.NonGetReads == 0, "home.read-only-" + kind + ": event reconciliation is single-flight and never sends prompts/ACK/mutations");
        }

        using (var server = new HomeRefreshServer())
        using (var client = server.CreateClient())
        {
            foreach (var i in Enumerable.Range(0, 150)) server.Put(HomeRefreshServer.Info("ses_" + i.ToString("D3"), 1000 - i));
            server.SetActive("ses_149", true);
            var page = server.Page(client); page.TestSeedCatalog(server.Rows.Take(50));
            page.TestEnableHomeRefresh(); await page.TestHomeRefreshCompletion();
            await page.TestActiveAsync();
            check(page.TestHomeRow("ses_149")?.Session.Status?.Working == true && page.TestCatalogCount == 51,
                "home.active-beyond-pages: foreground status discovers a root older than loaded pages and its real project");
        }

        foreach (var boundary in new[] { "home-return", "window-return", "reconnect", "disconnected-fallback", "healthy-foreground" })
        {
            using var server = new HomeRefreshServer(); using var client = server.CreateClient();
            var original = HomeRefreshServer.Info("ses_root", 100); server.Put(original); server.SetActive("ses_root", true);
            var page = server.Page(client); var stream = page.TestBeginEvents(); page.TestSeedCatalog([original]);
            page.TestEnableHomeRefresh(); await page.TestHomeRefreshCompletion();
            await page.TestActiveAsync(); // Also seed the base fixture's existing status publisher.
            if (boundary == "healthy-foreground") { page.TestReady(stream); await page.TestHomeRefreshCompletion(); }
            if (boundary == "home-return") page.TestLeaveHome();
            if (boundary == "window-return") page.NotifyHostWindowVisibility(false);
            server.Put(original with { Outcome = "succeeded", Time = new() { Created = 1, Updated = 200, Idle = 200 } });
            server.SetActive("ses_root", false); // Deliberately no lifecycle event: simulate a missed stream interval.
            if (boundary == "home-return") page.TestReturnHome();
            else if (boundary == "window-return") page.NotifyHostWindowVisibility(true);
            else if (boundary == "reconnect") page.TestReady(stream, reconnect: true);
            else if (boundary == "healthy-foreground") page.TestHomeTimer(makeDue: true, statusDue: true);
            else { page.TestDisconnected(stream); page.TestHomeTimer(makeDue: true); }
            await page.TestHomeRefreshCompletion();
            check(page.TestHomeRow("ses_root")?.Session.Status is { Working: false, Outcome: "succeeded", CompletedAt: 200 },
                "home." + boundary + ": missed working-to-idle metadata/status is repaired without a selection change");
        }

        using (var server = new HomeRefreshServer())
        using (var client = server.CreateClient())
        {
            var original = HomeRefreshServer.Info("ses_root", 100); server.Put(original);
            var page = server.Page(client); page.TestSeedCatalog([original], "cursor_50");
            page.NotifyHostWindowVisibility(false);
            await page.TestCatalogRefresh(); await page.TestSessionPage(); await page.TestActiveAsync(); page.TestHomeTimer(makeDue: true);
            check(server.TotalReads == 0, "home.hidden: no first-page, paging, status or Home timer requests while hidden");
        }

        using (var server = new HomeRefreshServer())
        using (var client = server.CreateClient())
        {
            var original = HomeRefreshServer.Info("ses_root", 100); server.Put(original);
            var page = server.Page(client); page.TestSeedCatalog([original], "cursor_50");
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            server.BeforeReply = route => { if (route == "list" && server.ListReads == 1) { entered.TrySetResult(); return release.Task; } return Task.CompletedTask; };
            var paging = page.TestSessionPage(); await entered.Task;
            var refresh = page.TestCatalogRefresh();
            check(server.ListReads == 1 && server.MaxConcurrent == 1, "home.paging-flight: catalog refresh waits for the existing cursor HTTP request");
            release.TrySetResult(); await Task.WhenAll(paging, refresh);
            check(server.MaxConcurrent == 1, "home.shared-flight: first page, depth, keyed metadata, active status and paging never overlap");
        }

        using (var server = new HomeRefreshServer())
        using (var client = server.CreateClient())
        {
            var original = HomeRefreshServer.Info("ses_root", 100); server.Put(original);
            var page = server.Page(client); page.TestSeedCatalog([original]);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            server.BeforeReply = route => { if (route == "list") { entered.TrySetResult(); return release.Task; } return Task.CompletedTask; };
            var first = page.TestCatalogRefresh(); await entered.Task;
            var same = page.TestCatalogRefresh();
            check(server.ListReads == 1, "home.refresh-coalescing: concurrent same-source refresh callers share one read");
            page.TestReplaceSource(); release.TrySetResult(); await Task.WhenAll(first, same);
            check(page.MetadataApplications == 0 && ReferenceEquals(page.TestHomeRow("ses_root")?.Session.Info, original),
                "home.source-fence: an old source/revision response cannot publish rows into a replacement binding");
        }

        using (var server = new HomeRefreshServer())
        using (var client = server.CreateClient())
        {
            var original = HomeRefreshServer.Info("ses_root", 100); server.Put(original);
            var page = server.Page(client); var stream = page.TestBeginEvents(); page.TestSeedCatalog([original]);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            server.BeforeReply = route => { if (route == "list") { entered.TrySetResult(); return release.Task; } return Task.CompletedTask; };
            var refresh = page.TestCatalogRefresh(); await entered.Task;
            server.Remove("ses_root"); page.TestReceive(stream, HomeEvent("session.deleted", "ses_root"));
            release.TrySetResult(); await refresh;
            check(page.TestHomeRow("ses_root") is null, "home.delete-race: a newer native deletion is not resurrected by the held older list response");
        }

        using (var server = new HomeRefreshServer())
        using (var client = server.CreateClient())
        {
            var original = HomeRefreshServer.Info("ses_root", 100); server.Put(original);
            var page = server.Page(client); var stream = page.TestBeginEvents(); page.TestSeedCatalog([original]);
            page.TestEnableHomeRefresh(); await page.TestHomeRefreshCompletion();
            var retained = page.TestHomeRow("ses_root")!.Session.Info;
            server.FailInfo = true; page.TestReceive(stream, HomeEvent("session.metadata.updated", "ses_root"));
            page.TestHomeTimer(makeDue: true); await page.TestHomeRefreshCompletion();
            var reads = server.TotalReads;
            page.TestHomeTimer(); page.TestHomeTimer(); await page.TestHomeRefreshCompletion();
            check(page.TestHomeReadFailures == 1 && page.TestHomeRetryAt > DateTimeOffset.UtcNow && server.TotalReads == reads
                && ReferenceEquals(page.TestHomeRow("ses_root")?.Session.Info, retained),
                "home.failure-backoff: a failed keyed read retains rows and does not spin/retry before its due time");
            server.FailInfo = false; server.Put(original with { Title = "recovered" });
            page.TestHomeTimer(makeDue: true); await page.TestHomeRefreshCompletion();
            check(page.TestHomeReadFailures == 0 && page.TestHomeRootTitle("ses_root") == "recovered", "home.failure-recovery: the retained dirty ID repairs after bounded retry");
        }
    }

    private static async Task HomeBaseCounterexamples()
    {
        var failed = new HashSet<string>(StringComparer.Ordinal);
        void Observe(bool condition, string message)
        {
            if (condition) return;
            var id = message.Split(':', 2)[0];
            failed.Add(id);
        }
        await HomeRefreshRegressions(Observe);
        HomeViewRefreshRegressions(Observe);
        var expected = new[]
        {
            "home.unopened-completion", "home.newer-completion", "home.loaded-depth",
            "home.native-session.execution.succeeded", "home.native-session.execution.failed", "home.native-session.execution.interrupted",
            "home.native-session.viewed", "home.native-session.moved", "home.native-session.archived", "home.native-session.unarchived",
            "home.native-session.forked", "home.native-session.metadata.updated", "home.native-session.usage.updated",
            "home.active-beyond-pages", "home.home-return", "home.window-return", "home.reconnect", "home.disconnected-fallback", "home.healthy-foreground",
            "home.hidden", "home.paging-flight", "home.shared-flight", "home.refresh-coalescing", "home.source-fence",
            "home.row-identity", "home.row-terminal", "home.row-focus", "home.viewport-anchor", "home.open-menu", "home.menu-revision",
            "home.project-ring", "home.calendar", "home.moved-row-identity", "home.project-identity",
        };
        foreach (var id in expected)
        {
            Check(failed.Contains(id), "Wave base must reproduce the behavioral counterexample: " + id);
            Console.WriteLine("BASE_STALE " + id);
        }
        Console.WriteLine("PASS BASE 9ef16e2: " + expected.Length + " behavioral counterexamples reproduced; compilation succeeded; identical synthetic inputs/native seams.");
    }

    private static OpenCodeEvent HomeEvent(string kind, string id)
    {
        using var data = JsonDocument.Parse(JsonSerializer.Serialize(new { sessionID = id }));
        return new(kind, data.RootElement.Clone(), DateTimeOffset.UtcNow);
    }

    private sealed class HomeRefreshServer : IDisposable
    {
        private readonly object _sync = new();
        private readonly Dictionary<string, OpenCodeSessionInfo> _rows = new(StringComparer.Ordinal);
        private readonly HashSet<string> _active = new(StringComparer.Ordinal);
        private int _inFlight;
        internal int MaxConcurrent, ListReads, InfoReads, ActiveReads, NonGetReads, ArchivedReads;
        internal Func<string, Task> BeforeReply = _ => Task.CompletedTask;
        internal bool FailInfo, FailArchived;
        internal int TotalReads => ListReads + InfoReads + ActiveReads;
        internal IReadOnlyList<OpenCodeSessionInfo> Rows { get { lock (_sync) return _rows.Values.OrderByDescending(row => row.Time!.Updated).ToArray(); } }
        internal void Put(OpenCodeSessionInfo info) { lock (_sync) _rows[info.Id!] = info; }
        internal void Remove(string id) { lock (_sync) _rows.Remove(id); }
        internal void SetActive(string id, bool value) { lock (_sync) { if (value) _active.Add(id); else _active.Remove(id); } }
        internal static OpenCodeSessionInfo Info(string id, double updated, string directory = "/project/worktree")
            => new() { Id = id, ProjectId = "p", Title = id, Location = new() { Directory = directory }, Time = new() { Created = 1, Updated = updated } };
        internal OpenCodePage Page(OpenCodeClient client)
        {
            var page = new OpenCodePage(); page.TestActivate("ses_other", client, CreateClient); return page;
        }
        internal OpenCodeClient CreateClient() => new(new HttpClient(new HomeRefreshHandler(this)),
            new() { BaseUrl = "https://home-refresh.invalid", AuthenticationMode = OpenCodeAuthenticationMode.None }, true);
        public void Dispose() { }

        private static object Wire(OpenCodeSessionInfo info)
        {
            var time = new Dictionary<string, object> { ["created"] = info.Time!.Created, ["updated"] = info.Time.Updated };
            if (info.Time.Idle is { } idle) time["idle"] = idle;
            if (info.Time.Viewed is { } viewed) time["viewed"] = viewed;
            if (info.Time.Archived is { } archived) time["archived"] = archived;
            var row = new Dictionary<string, object> { ["id"] = info.Id!, ["projectID"] = "p", ["title"] = info.Title!, ["cost"] = 0,
                ["tokens"] = new { }, ["time"] = time, ["location"] = new { directory = info.Location!.Directory! } };
            if (info.Outcome is { } outcome) row["outcome"] = outcome;
            if (info.ParentId is { } parent) row["parentID"] = parent;
            return row;
        }
        private async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            string route, json;
            HttpStatusCode status = HttpStatusCode.OK;
            lock (_sync)
            {
                _inFlight++; MaxConcurrent = Math.Max(MaxConcurrent, _inFlight);
                if (request.Method != HttpMethod.Get) NonGetReads++;
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/api/session/active")
                {
                    route = "active"; ActiveReads++;
                    json = JsonSerializer.Serialize(new { data = _active.ToDictionary(id => id, _ => new { type = "running" }) });
                }
                else if (path == "/api/session")
                {
                    route = "list"; ListReads++;
                    var query = request.RequestUri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                        .Select(pair => pair.Split('=', 2)).ToDictionary(pair => WebUtility.UrlDecode(pair[0]), pair => WebUtility.UrlDecode(pair[1]));
                    Check(query.GetValueOrDefault("parentID") == "null" && query.GetValueOrDefault("limit") == "50"
                        && (Environment.GetCommandLineArgs().Contains("--base-home") || query.GetValueOrDefault("archived") is "true" or "false")
                        && (!query.ContainsKey("cursor") || !query.ContainsKey("order")), "Home reconciliation keeps the real roots/limit/opaque-cursor contract");
                    var offset = query.TryGetValue("cursor", out var cursor) ? int.Parse(cursor[7..]) : 0; // Fake server only; client never parses.
                    var rows = _rows.Values.Where(row => row.IsArchived == (query.GetValueOrDefault("archived") == "true")).OrderByDescending(row => row.Time!.Updated).ToArray();
                    if (query.GetValueOrDefault("archived") == "true") ArchivedReads++;
                    var data = rows.Skip(offset).Take(50).Select(Wire).ToArray();
                    json = JsonSerializer.Serialize(new { data, cursor = new { next = offset + data.Length < rows.Length ? "cursor_" + (offset + data.Length) : null } });
                    if (query.GetValueOrDefault("archived") == "true" && FailArchived) { status = HttpStatusCode.ServiceUnavailable; json = "{}"; }
                }
                else if (path.StartsWith("/api/session/ses_", StringComparison.Ordinal))
                {
                    route = "info"; InfoReads++;
                    if (FailInfo) { status = HttpStatusCode.ServiceUnavailable; json = "{}"; }
                    else if (_rows.TryGetValue(path[13..], out var info)) json = JsonSerializer.Serialize(new { data = Wire(info) });
                    else { status = HttpStatusCode.NotFound; json = "{}"; }
                }
                else throw new InvalidOperationException("Unexpected Home refresh route " + path);
            }
            try
            {
                await BeforeReply(route); // Capture the wire response first, to reproduce a genuinely stale held GET.
                return new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            }
            finally { lock (_sync) _inFlight--; }
        }
        private sealed class HomeRefreshHandler(HomeRefreshServer owner) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => owner.Send(request, ct);
        }
    }
}
