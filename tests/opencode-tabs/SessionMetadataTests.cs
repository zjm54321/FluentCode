using System;
using System.Linq;
using FluentCode.Pages;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;

internal static class SessionMetadataTests
{
    internal static void Run()
    {
        var checks = 0;
        void Check(bool value, string label) { if (!value) throw new InvalidOperationException(label); checks++; }
        var source = new OpenCodePageSource("synthetic-metadata", 7,
            () => new(new() { BaseUrl = "https://offline.invalid", AuthenticationMode = OpenCodeAuthenticationMode.None }));
        using var client = source.CreateClient();
        var page = new OpenCodePage(source, client, OpenCodeInteractionGate.Shared, home: false);
        page.AddTab("ses_root", active: true);
        page.AddTab("ses_inactive");
        page.AddTab("ses_archive");
        page.MetadataArchive("ses_archive");
        page.MetadataSetup("ses_root");
        page.MetadataChild("ses_child", "ses_root");
        page.MetadataReceive("session.renamed", new { sessionID = "ses_root", title = "AI title" });
        Check(page.Header("ses_root") == "AI title" && page.MetadataHome("ses_root").Title == "AI title",
            "AI rename immediately updates active tab and cached Home row");
        Check(page.MetadataRight?.Title == "AI title" && page.WindowTitle == "AI title",
            "live title overrides stale right-panel state and updates window title immediately");
        page.MetadataReceive("session.renamed", new { sessionID = "ses_inactive", title = "background title" });
        Check(page.Header("ses_inactive") == "background title" && page.MetadataHome("ses_inactive").Title == "background title"
            && page.MetadataRight?.Title == "AI title", "inactive/background tab projects without replacing active surface");
        page.MetadataReceive("session.renamed", new { sessionID = "ses_archive", title = "archived title" });
        Check(page.Header("ses_archive") == "archived title" && page.MetadataHome("ses_archive").Title == "archived title",
            "archived cache and tab share live title");
        page.MetadataReceive("session.renamed", new { sessionID = "ses_child", title = "child title" });
        Check(page.MetadataChildInfo("ses_child").Title == "child title" && page.TreeRenders >= 4,
            "child rename is projected and visible agent tree re-rendered immediately");
        Check(page.SavedTitleChanges >= 3, "every open renamed tab queues saved-title persistence");
        page.MetadataReceive("session.moved", new { sessionID = "ses_root", location = "/new", projectID = "new-project" });
        Check(page.MetadataBindingDirectory == "/new" && page.MetadataRight?.Directory == "/new"
            && page.ComposerOverviewDirectory == "/new", "move updates binding, bottom-right card, and narrow overview");
        Check(page.MetadataHome("ses_root").Location?.Directory == "/new" && page.MetadataHome("ses_root").ProjectId == "new-project"
            && page.MetadataTreeDirectory == "/new" && page.WindowContexts > 0 && page.MetadataNeedsState,
            "move updates Home grouping, tree root, window context and state boundary");
        page.MetadataReceive("session.moved", new { sessionID = "ses_inactive", location = "/background", projectID = "background-project" });
        Check(page.MetadataHome("ses_inactive").Location?.Directory == "/background" && page.MetadataBindingDirectory == "/new",
            "inactive/background move projects immediately without disturbing selected binding");
        page.MetadataReceive("session.moved", new { sessionID = "ses_child", location = "/child", projectID = "child-project" });
        Check(page.MetadataChildInfo("ses_child").Location?.Directory == "/child", "child move updates tree row");
        page.MetadataReceive("session.moved", new { sessionID = "ses_archive", location = "/archive" });
        Check(page.MetadataHome("ses_archive").Location?.Directory == "/archive", "archived move updates cached Home row");

        // Captured before the events, completed after them: projection must fence both REST DTO kinds.
        var stale = new OpenCodeSessionInfo { Id = "ses_root", Title = "old REST", ProjectId = "old",
            Location = new() { Directory = "/old" } };
        page.MetadataReadComplete(stale);
        page.MetadataControlReadComplete(new("ses_root", "/old", null, null, "synthetic") { Title = "old state" });
        Check(page.MetadataHome("ses_root").Title == "AI title" && page.MetadataHome("ses_root").Location?.Directory == "/new"
            && page.MetadataHome("ses_root").ProjectId == "new-project" && page.MetadataRight?.Title == "AI title"
            && page.MetadataRight.Directory == "/new", "stale List/Get/session-control REST cannot revert newer title or directory");
        page.MetadataSwitch("ses_inactive");
        Check(page.MetadataRight?.Title == "background title" && page.MetadataRight.Directory == "/background"
            && page.MetadataBindingDirectory == "/background", "return to inactive tab uses already-updated metadata");
        page.MetadataReset();
        page.MetadataReadComplete(stale);
        Check(page.MetadataHome("ses_root").Title == "old REST", "source reset retires metadata fences");
        Console.WriteLine($"PASS session metadata: {checks} assertions; production shared projection/tab/right-panel logic, inert native views.");
    }
}
