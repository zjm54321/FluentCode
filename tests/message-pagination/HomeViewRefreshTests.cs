using System;
using System.Linq;
using FluentCode.Pages;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

internal static partial class Program
{
    private static void HomeTimestampToggle()
    {
        var stamp = DateTimeOffset.UtcNow.AddMinutes(-5).AddSeconds(-2);
        var project = new OpenCodeHomeProjectKey("home-source", "/project/worktree");
        var session = new OpenCodeHomeSession(project, new()
        {
            Id = "ses_timestamp", Title = "timestamp", Location = new() { Directory = project.Directory },
            Time = new() { Created = 1, Updated = stamp.ToUnixTimeMilliseconds() },
        });
        stamp = DateTimeOffset.FromUnixTimeMilliseconds(stamp.ToUnixTimeMilliseconds());
        var view = new OpenCodeHomeView();
        view.TestSnapshot(new(1, [new(project, "project")], [session]));
        var label = (TextBlock)((Grid)view.TestItem("ses_timestamp").Content!).Children[3];
        var expected = OpenCodeTimestampFormatter.FormatDisplay(stamp, DateTimeOffset.UtcNow, exact: true);
        Check(label.Text == "5 分钟前" && (string?)label.Tooltip == expected, "Home shows relative text and an exact tooltip");
        Check(label.Tap() && label.Text == expected, "Home timestamp consumes the tap before session navigation");
        view.TestSnapshot(new(2, [new(project, "project")], [session with { Info = session.Info with { Title = "renamed" } }]));
        Check(label.Text == expected && label.Tap() && label.Text == "5 分钟前", "Home retains exact mode across metadata refresh, then toggles back");
        view.TestSearch("timestamp");
        Check(!view.IsArchivedSelected && view.TestRowIds.SequenceEqual(new[] { "ses_timestamp" }), "active search stays in the active view");
        view.TestSnapshot(new(3, [new(project, "project")], [session]));
        Check(!view.IsArchivedSelected && view.TestFooter is null, "same-query refresh retains active mode without an archived footer");
        view.TestSearch("different");
        Check(!view.IsArchivedSelected && view.TestRowIds.Length == 0, "different active search does not select archive");
        Check(view.TestClearFilters.Visibility == Visibility.Visible, "zero-row search exposes clear-filter action");
        view.TestClearFilters.RaiseClick();
        Check(view.TestQuery == "" && view.TestRowIds.SequenceEqual(new[] { "ses_timestamp" }), "clear action restores all active sessions");
        view.TestSearch("timestamp");
        view.TestReturnHome();
        Check(view.TestQuery == "timestamp", "Home return preserves a matching intentional search");
        view.TestSearch("missing");
        view.TestReturnHome();
        Check(view.TestQuery == "" && view.TestRowIds.Length == 1, "Home return clears stale zero-row search");
        view.TestSelectNavigation(1);
        view.TestReturnHome();
        Check(!view.IsArchivedSelected && view.SelectedProject is null && view.TestRowIds.Length == 1, "empty archive return repairs to all active");
        var emptyProject = new OpenCodeHomeProjectKey("home-source", "/empty");
        view.TestSnapshot(new(4, [new(project, "project"), new(emptyProject, "empty")], [session]));
        view.TestSelectProject(emptyProject);
        Check(view.TestClearFilters.Visibility == Visibility.Visible, "zero-row project exposes clear action");
        view.TestReturnHome();
        Check(view.SelectedProject is null && view.TestRowIds.Length == 1, "Home return clears empty project");
        FluentCode.Motion.ActionFeedback.HoldRowExit = true;
        try
        {
            view.TestSnapshot(new(5, [], []));
            Check(view.TestRowIds.Length == 1, "exit can wait for native animation");
            view.TestFinishExits();
            view.TestSnapshot(new(6, [new(project, "project")], [session]));
            Check(view.TestRowIds.Length == 1, "missing Composition callback cannot wedge later snapshots");
        }
        finally { FluentCode.Motion.ActionFeedback.HoldRowExit = false; }
    }

#if !HOME_BASE_REGRESSION
    private static void HomePinnedRows()
    {
        var key = new OpenCodeHomeProjectKey("home-source", "/work/a");
        var other = new OpenCodeHomeProjectKey("home-source", "/work/b");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        OpenCodeHomeSession Session(string id, OpenCodeHomeProjectKey project, double updated)
            => new(project, new() { Id = id, Title = id, Location = new() { Directory = project.Directory },
                Time = new() { Created = 1, Updated = updated } });
        var first = Session("ses_first", key, now - 100000);
        var second = Session("ses_second", other, now);
        var regular = Session("ses_regular", key, now) with { Status = new() { QuestionPending = true } };
        var snapshot = new OpenCodeHomeSnapshot(1, [new(key, "Project A"), new(other, "Project B")], [regular, second, first]);
        var view = new OpenCodeHomeView();
        view.TestActions((_, _, _) => true, _ => { });
        view.TestSnapshot(snapshot, ["ses_first", "ses_second"]);
        Check(view.TestHeaders[0] == "已固定" && view.TestHeaders.Count(header => header == "已固定") == 1
            && view.TestRowIds.SequenceEqual(new[] { "ses_first", "ses_second", "ses_regular" }),
            "Home renders one top pinned group before attention with no duplicated date rows");
        var owner = view.TestItem("ses_first"); var grid = (Grid)owner.Content!;
        var icon = (FontIcon)grid.Children[4];
        Check(icon.Glyph == "\uE718" && icon.Visibility == Visibility.Visible && icon.ThemeKey == OpenCodeToolTheme.TextSecondary
            && owner.AutomationName!.Contains("已固定"), "pin uses subtle theme-aware glyph with accessible row status");
        var menu = owner.ContextFlyout!; menu.Show();
        Check(menu.Commands.Single(command => command?.AutomationId == "OpenCodeHomeMenuTogglePin")
            is { Label: "取消固定", Glyph: "\uE77A", Enabled: true }, "pinned Home menu offers local unpin");
        menu.Hide();
        view.TestSnapshot(snapshot with { Revision = 2 }, ["ses_second"]);
        Check(ReferenceEquals(view.TestItem("ses_first"), owner) && ReferenceEquals(owner.Content, grid)
            && icon.Visibility == Visibility.Collapsed, "unpin reuses native row/grid/icon while moving it to its normal date group");
        menu.Show();
        Check(menu.Commands.Single(command => command?.AutomationId == "OpenCodeHomeMenuTogglePin")
            is { Label: "固定会话", Glyph: "\uE718" }, "menu re-evaluates latest pin state");
        menu.Hide();
        view.TestSelectProject(key);
        Check(!view.TestHeaders.Contains("已固定") && view.TestRowIds.All(id => id != "ses_second"),
            "project filter omits unmatched pinned header and rows");
        view.TestSelectNavigation(0); view.TestSearch("ses_first");
        Check(!view.TestHeaders.Contains("已固定") && view.TestRowIds.SequenceEqual(new[] { "ses_first" }),
            "search filter omits unmatched pinned header");
        view.TestSearch("");
        var archived = second with { Info = second.Info with { Time = second.Info.Time! with { Archived = now } } };
        view.TestSnapshot(snapshot with { Revision = 3, Sessions = [regular, first], ArchivedSessions = [archived], ArchivedLoaded = true }, ["ses_second"]);
        Check(!view.TestHeaders.Contains("已固定"), "archived-only pins do not create active group");
        view.TestSelectNavigation(1);
        Check(view.TestHeaders.SequenceEqual(new[] { "已归档" }) && view.TestRowIds.SequenceEqual(new[] { "ses_second" })
            && view.TestItem("ses_second").Tag is OpenCodeHomeSessionRow { IsPinned: true, IsArchived: true },
            "pinned archive remains in dedicated archive group and retains pin metadata");
        view.TestSnapshot(snapshot with { Revision = 4, ArchivedSessions = [], ArchivedLoaded = true }, ["ses_second"]);
        view.TestSelectNavigation(0);
        Check(view.TestHeaders[0] == "已固定" && view.TestRowIds[0] == "ses_second", "unarchived pin returns to top pinned group");
    }

    private static void HomeArchivedNavigation()
    {
        var projects = Enumerable.Range(0, 7).Select(i => new OpenCodeHomeProject(new("home-source", "/project/" + i), "Project " + i)).ToArray();
        var key = projects[0].Key;
        OpenCodeHomeSession Session(string id, string title, double updated, double? archived = null)
            => new(key, new() { Id = id, Title = title, Location = new() { Directory = key.Directory },
                Time = new() { Created = 1, Updated = updated, Archived = archived } });
        var active = Session("ses_active", "Active only", 9000);
        var older = Session("ses_old", "older archive", 8000, 1000);
        var newer = Session("ses_new", "needle archive", 1, 2000);
        var snapshot = new OpenCodeHomeSnapshot(1, projects, [active, older], ArchivedSessions: [older, newer, active]);
        var view = new OpenCodeHomeView();
        var selections = 0; var moreActive = 0; var moreArchive = 0; var rereads = 0; var automations = 0;
        view.AutomationsRequested += (_, _) => automations++;
        view.ArchivedSelected += (_, e) => { selections++; Check(e.Project is null, "archive selection echoes no active project"); };
        view.LoadMore += (_, _) => moreActive++;
        view.LoadMoreArchived += (_, _) => moreArchive++;
        view.RefreshArchived += (_, _) => rereads++;
        view.TestSnapshot(snapshot);
        string Title(ListViewItem item) => ((TextBlock)((StackPanel)((Grid)item.Content!).Children[1]).Children[0]).Text;
        Check(view.TestNavigation.Take(3).Select(Title).SequenceEqual(new[] { "全部项目", "已归档", "自动化" })
            && view.TestNavigation[1].AutomationId == "OpenCodeHomeArchived"
            && view.TestNavigation[1].AutomationName == "已归档"
            && view.TestNavigation[2].AutomationId == "OpenCodeHomeAutomations", "wide top-level all/archive/automation navigation has stable accessible identity");
        Check(view.TestChips.Length == 7 && view.TestChips.Take(3).Select(chip => chip.Content).SequenceEqual(new[] { "全部", "已归档", "自动化" })
            && view.TestChips[1].AutomationId == "OpenCodeHomeArchivedChip"
            && view.TestChips[2].AutomationId == "OpenCodeHomeAutomationsChip", "narrow chips pin all/archive/automation before at most four projects");
        Check(view.TestArchivedCount == "" && view.TestFooter is null && view.TestRowIds.SequenceEqual(new[] { "ses_active" }),
            "unloaded archive badge is blank and active view has no archived rows or footer");
        view.TestSelectProject(key);
        view.TestSelectNavigation(1);
        Check(view.IsArchivedSelected && view.SelectedProject is null && selections == 1
            && view.TestRowIds.SequenceEqual(new[] { "ses_new", "ses_old" }), "archive selection clears project and shows only archived rows by archive time, not update time");
        Check(view.TestSearchPlaceholder == "搜索已归档会话、项目或 session ID" && view.TestSessionsName == "已归档会话",
            "archive center search and list expose dedicated accessible names");
        view.TestSnapshot(snapshot with { Revision = 2, ArchivedLoaded = true });
        view.TestChips[2].RaiseClick();
        Check(automations == 1 && view.IsAutomationsSelected && !view.IsArchivedSelected && view.TestChips[2].IsChecked == true && view.TestAutomationsVisible,
            "automation chip switches Home center column in-place to automations");
        view.TestChips[2].RaiseClick();
        Check(automations == 1 && view.IsAutomationsSelected && view.TestChips[2].IsChecked == true,
            "clicking selected automation chip stays selected without redundant requests");
        view.TestSelectNavigation(1);
        Check(!view.IsAutomationsSelected && view.IsArchivedSelected && view.TestSessionsVisible && selections == 2,
            "selecting archived from automations restores session surface");
        view.TestSelectNavigation(2);
        Check(automations == 2 && view.IsAutomationsSelected && view.TestAutomationsVisible,
            "wide automation navigation switches center column in-place");
        view.TestReturnHome();
        Check(!view.IsAutomationsSelected && view.SelectedProject is null && view.TestSessionsVisible,
            "returning to Home from another tab resets in-place automations back to sessions");
        view.TestSelectNavigation(1);
        Check(view.TestArchivedCount == "3" && view.TestChips.Count(chip => chip.IsChecked == true) == 1 && view.TestChips[1].IsChecked == true,
            "loaded archive badge updates and archive is the sole selected chip");
        var archiveChip = view.TestChips[1];
        archiveChip.Focus(FocusState.Keyboard);
        view.TestSnapshot(snapshot with { Revision = 3, ArchivedLoaded = true });
        Check(ReferenceEquals(view.TestChips[1], archiveChip) && ReferenceEquals(FocusManager.Current, archiveChip),
            "snapshot refresh preserves archive chip identity and focus");
        Check(archiveChip.RaiseKey(Windows.System.VirtualKey.Left) && ReferenceEquals(FocusManager.Current, view.TestChips[0]),
            "left arrow reaches all from archive chip");
        Check(view.TestChips[0].RaiseKey(Windows.System.VirtualKey.End) && ReferenceEquals(FocusManager.Current, view.TestChips[^1])
            && view.TestChips[^1].RaiseKey(Windows.System.VirtualKey.Home) && ReferenceEquals(FocusManager.Current, view.TestChips[0]),
            "Home/End navigation works across all/archive/project chips");
        view.TestSearch("needle");
        Check(view.TestRowIds.SequenceEqual(new[] { "ses_new" }), "archive search matches title only within archived source");
        view.TestSearch("Project 0");
        Check(view.TestRowIds.Length == 2, "archive search matches project display name");
        view.TestSearch(key.Directory);
        Check(view.TestRowIds.Length == 2, "archive search matches project path");
        view.TestSearch("ses_old");
        Check(view.TestRowIds.SequenceEqual(new[] { "ses_old" }), "archive search matches session ID");
        view.TestSearch("not found");
        Check(view.TestRowIds.Length == 0 && view.TestMessage.Contains("清除筛选") && view.TestClearFilters.Visibility == Visibility.Visible, "archive search-empty status is actionable");
        view.TestSearch("");
        view.TestSelectNavigation(0);
        Check(!view.IsArchivedSelected && view.SelectedProject is null && view.TestRowIds.SequenceEqual(new[] { "ses_active" }) && view.TestFooter is null,
            "all projects returns to active rows without archived clutter");
        var priorSelections = selections;
        view.TestSearch("needle");
        Check(selections == priorSelections && view.TestRowIds.Length == 0, "active search never requests archive selection/loading");
        view.TestSearch("");
        archiveChip.RaiseClick();
        Check(view.IsArchivedSelected && selections == priorSelections + 1, "narrow archive chip switches to archive");
        archiveChip.RaiseClick();
        Check(view.IsArchivedSelected && archiveChip.IsChecked == true && selections == priorSelections + 1,
            "clicking selected archive chip cannot uncheck or refetch it");
        view.TestSelectNavigation(3);
        Check(!view.IsArchivedSelected && view.SelectedProject == key && view.TestRowIds.SequenceEqual(new[] { "ses_active" }),
            "project selection switches back to active-only rows");
        archiveChip.RaiseClick();
        view.TestSnapshot(snapshot with { Revision = 4, ArchivedLoaded = true, HasMoreArchivedSessions = true });
        view.TestScroll(0, 100, 1000);
        Check(moreArchive == 0 && moreActive == 0, "archive scroll far from end does not request paging");
        view.TestScroll(800, 100, 1000); view.TestScroll(800, 100, 1000);
        Check(moreArchive == 1 && moreActive == 0, "archive infinite scroll routes only to LoadMoreArchived and suppresses repeated requests");
        view.TestSnapshot(snapshot with { Revision = 5, ArchivedLoaded = true, ArchivedLoading = true, HasMoreArchivedSessions = true });
        Check(view.TestMoreLoading && !view.TestLoading, "archive continuation uses the native spinner tail rather than initial footer spinner");
        view.TestSnapshot(snapshot with { Revision = 6, ArchivedLoaded = true, HasMoreArchivedSessions = true,
            ArchivedLoadMoreFailed = true, ArchivedMessage = "读取归档会话失败" });
        view.TestScroll(800, 100, 1000);
        Check(moreArchive == 1 && view.TestRetry?.Content is "重试加载更多" && view.TestMessage == "读取归档会话失败",
            "archive page failure stops automatic paging and offers explicit retry");
        view.TestRetry!.RaiseClick();
        Check(moreArchive == 2 && moreActive == 0, "archive continuation retry reaches archived pager");
        view.TestSnapshot(snapshot with { Revision = 7, ArchivedSessions = [], ArchivedLoaded = false, ArchivedLoading = true });
        Check(view.TestLoading && view.TestMessage == "正在读取已归档会话…", "archive initial load uses center loading status");
        view.TestSnapshot(snapshot with { Revision = 8, ArchivedSessions = [], ArchivedLoaded = false,
            ArchivedLoadMoreFailed = true, ArchivedMessage = "initial failure" });
        Check(view.TestRetry?.Content is "重新读取" && view.TestRetry.AutomationId == "OpenCodeHomeArchivedRetry"
            && view.TestMessage == "initial failure", "archive first-load failure exposes reread with stable identity");
        view.TestRetry!.RaiseClick();
        Check(rereads == 1 && moreActive == 0, "archive first-load reread routes to RefreshArchived");
        view.TestSnapshot(snapshot with { Revision = 9, ArchivedSessions = [], ArchivedLoaded = true });
        Check(view.TestMessage.Contains("清除筛选") && view.TestClearFilters.Visibility == Visibility.Visible
            && view.TestArchivedCount == "0" && view.TestRetry is null, "empty loaded archive shows zero badge and clear-filter action");
        view.TestSelectNavigation(0);
        view.TestSnapshot(snapshot with { Revision = 10, HasMoreSessions = true });
        view.TestScroll(800, 100, 1000);
        Check(moreActive == 1 && moreArchive == 2, "switching back routes native infinite scroll to active pager");
    }
#else
    private static void HomePinnedRows() { }
    private static void HomeArchivedNavigation() { } // Archive contracts did not exist in the historical Home-wave counterexample.
#endif

    private static void HomeViewRefreshRegressions(Action<bool, string>? check = null)
    {
        check ??= Check;
        var project = new OpenCodeHomeProjectKey("home-source", "/project/worktree");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        OpenCodeHomeSession Session(string id, double updated, OpenCodeHomeStatus? status = null)
            => new(project, new() { Id = id, Title = id, Location = new() { Directory = project.Directory }, Time = new() { Created = 1, Updated = updated } }, status);
        OpenCodeHomeSnapshot Snapshot(long revision, params OpenCodeHomeSession[] sessions)
            => new(revision, [new(project, "project")], sessions);
        OpenCodeHomeStatus? ObservedCompletion(string id, double completedAt)
            => OpenCodePage.TestAdaptHomeStatus(new(id, false, false, false, new("succeeded", completedAt), null,
                OpenCodeStateUnknownReason.None), new() { Id = id });

        {
            var view = new OpenCodeHomeView();
            var active = Session("ses_running", now, new(Working: true));
            view.TestSnapshot(Snapshot(1, active));
            var owner = view.TestItem("ses_running"); var grid = (Grid)owner.Content!;
            var badges = (Grid)grid.Children[0]; var host = (ContentControl)badges.Children[0];
            var ring = host.Content; var title = grid.Children[1]; var time = (TextBlock)grid.Children[3];
            view.TestSnapshot(Snapshot(2, active with { Info = active.Info with { Title = "live title", Time = new() { Created = 1, Updated = now + 1 } } }));
            check(ReferenceEquals(view.TestItem("ses_running"), owner) && ReferenceEquals(owner.Content, grid)
                && ReferenceEquals(((ContentControl)((Grid)grid.Children[0]).Children[0]).Content, ring)
                && ReferenceEquals(grid.Children[1], title) && ReferenceEquals(grid.Children[3], time),
                "home.row-identity: live DTO refresh retains the container/grid/labels/feedback host and running ring");
            check(((TextBlock)title).Text == "live title" && time.Text == "进行中", "home.row-live-values: retained native labels still update");
            view.TestSnapshot(Snapshot(3, active with { Status = ObservedCompletion("ses_running", now) }));
            check(ReferenceEquals(view.TestItem("ses_running"), owner) && ReferenceEquals(owner.Content, grid)
                && badges.Children[1].Visibility == Visibility.Visible
                && ((FrameworkElement)host.Content!).Visibility == Visibility.Collapsed && time.Text != "进行中"
                && owner.Tag is OpenCodeHomeSessionRow { NeedsAttention: true },
                "home.row-terminal: completion updates the same row to one unread dot instead of a frozen ring/label");
        }
        {
            var view = new OpenCodeHomeView(); var completedAt = now - TimeSpan.FromDays(24).TotalMilliseconds;
            var history = Session("ses_history", completedAt);
            view.TestSnapshot(Snapshot(1, history));
            var owner = view.TestItem("ses_history"); var grid = (Grid)owner.Content!;
            var info = history.Info with { Outcome = "failed", Time = history.Info.Time! with { Idle = completedAt } };
            view.TestSnapshot(Snapshot(2, history with { Info = info, Status = OpenCodePage.TestAdaptHomeStatus(null, info) }));
            check(ReferenceEquals(view.TestItem("ses_history"), owner) && ReferenceEquals(owner.Content, grid)
                && owner.Tag is OpenCodeHomeSessionRow { NeedsAttention: false, ShowUnreadIndicator: true, DateGroup: OpenCodeHomeDateGroup.Earlier }
                && ((Grid)grid.Children[0]).Children[1].Visibility == Visibility.Visible,
                "home.row-history-unread: durable-only completion refresh keeps the native row and unread dot in its ordinary date group");
        }
        {
            var view = new OpenCodeHomeView();
            var a = Session("ses_A", now); var b = Session("ses_B", now - 1);
            view.TestSnapshot(Snapshot(1, a, b)); view.TestOffset = 80;
            var owner = view.TestItem("ses_B"); owner.Focus(FocusState.Keyboard);
            var top = view.TestTop(owner);
            var attention = b with { Status = ObservedCompletion("ses_B", now) };
            view.TestSnapshot(Snapshot(2, a, attention));
            check(ReferenceEquals(view.TestItem("ses_B"), owner) && ReferenceEquals(FocusManager.Current, owner)
                && owner.FocusState == FocusState.Keyboard && owner.Tag is OpenCodeHomeSessionRow { NeedsAttention: true },
                "home.row-focus: moving a newly completed attention row restores its exact native keyboard owner");
            check(Math.Abs(view.TestTop(owner) - top) < 0.01,
                "home.viewport-anchor: date/attention reordering preserves the first visible container's viewport position");
        }
        {
            var view = new OpenCodeHomeView(); var a = Session("ses_menu", now);
            var expectedRevision = 1L; OpenCodeHomeSessionActionEventArgs? requested = null;
            view.TestActions((revision, session, action) => revision == expectedRevision && session.Project == project && session.Info.Id == "ses_menu",
                args => requested = args);
            view.TestSnapshot(Snapshot(1, a));
            var owner = view.TestItem("ses_menu"); var originalGrid = owner.Content; owner.Focus(FocusState.Keyboard);
            var menu = owner.ContextFlyout!; menu.Show(); var popupFocus = FocusManager.Current;
            var itemCount = view.TestItems;
            expectedRevision = 2;
            var latest = a with { Info = a.Info with { Title = "latest metadata" } };
            view.TestSnapshot(Snapshot(2, latest, Session("ses_new", now + 1)));
            check(menu.IsOpen && view.TestItems == itemCount && ReferenceEquals(originalGrid, owner.Content)
                && ReferenceEquals(FocusManager.Current, popupFocus),
                "home.open-menu: live metadata/badges update without moving/replacing its native owner or stealing popup focus");
            menu.Commands[0]!.Execute();
            check(requested is { Revision: 2 } && requested.Session.Info.Title == "latest metadata",
                "home.menu-revision: an already open command uses current row metadata/revision after cosmetic refresh");
            menu.Hide(); view.DispatcherQueue.Drain();
            check(view.TestItems > itemCount && ReferenceEquals(view.TestItem("ses_menu"), owner),
                "home.menu-close: deferred membership reconciliation catches up using the same owner containers");
        }
        {
            var view = new OpenCodeHomeView(); var root = Session("ses_protected", now, new(Working: true) { QuestionPending = true });
            view.TestSnapshot(Snapshot(1, root));
            check(view.TestProjectWorking(project), "home.project-ring: a question/protection glyph does not erase the independent project working fact");
            var layouts = view.TestLayouts; view.TestCalendarRollover();
            check(view.TestLayouts > layouts, "home.calendar: a local day rollover reprojects calendar/time groups without any server event");
        }
        {
            var view = new OpenCodeHomeView(); var root = Session("ses_move", now);
            view.TestSnapshot(Snapshot(1, root));
            var owner = view.TestItem("ses_move"); var grid = owner.Content;
            var movedProject = new OpenCodeHomeProjectKey(project.SourceId, "/other-project/worktree");
            var moved = root with { Project = movedProject, Info = root.Info with { Location = new() { Directory = movedProject.Directory } } };
            view.TestSnapshot(new(2, [new(project, "project"), new(movedProject, "other")], [moved]));
            check(ReferenceEquals(view.TestItem("ses_move"), owner) && ReferenceEquals(owner.Content, grid)
                && owner.Tag is OpenCodeHomeSessionRow current && current.Session.Project == movedProject,
                "home.moved-row-identity: a root moving directories keeps its source/session container while updating its exact project identity");
        }
        {
            var view = new OpenCodeHomeView(); var root = Session("ses_project", now);
            view.TestSnapshot(Snapshot(1, root)); view.TestSelectProject(project);
            var owner = view.TestProjectItem(project); var grid = owner.Content; owner.Focus(FocusState.Keyboard);
            var added = new OpenCodeHomeProjectKey(project.SourceId, "/added-project/worktree");
            view.TestSnapshot(new(2, [new(project, "updated project"), new(added, "added")], [root]));
            check(ReferenceEquals(view.TestProjectItem(project), owner) && ReferenceEquals(owner.Content, grid)
                && view.TestProjectSelection(project, owner) && ReferenceEquals(FocusManager.Current, owner),
                "home.project-identity: adding/renaming projects retains the selected native project row, ring/count hosts and keyboard focus");
        }
    }
}
