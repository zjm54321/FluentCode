using System;
using System.Linq;
using System.Threading.Tasks;
using FluentCode.Pages;
using FluentCode.Services.OpenCode;

// The one rule that decides whether a refreshed newest page continues the loaded history
// (OpenCodeMessageWindowConnection), as a table, and the two places of the real page that depend on it.
internal static partial class Program
{
    private static string?[] ConnectionIds(string ids) => ids.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static Task MessageWindowConnectionTable()
    {
        foreach (var (name, history, window, connects, above) in new (string, string, string, bool, int)[]
        {
            ("nothing loaded, first page", "", "a b c", true, 0),
            ("nothing loaded, empty page", "", "", true, 0),
            ("same page again", "a b c", "a b c", true, 0),
            ("append", "a b c", "a b c d e", true, 0),
            ("forward slide: old suffix is the new prefix", "a b c d", "c d e f", true, 0),
            ("forward slide by the whole page but one id", "a b c d", "d e f g", true, 0),
            ("page starts inside the older block and repeats the whole tail", "o1 o2 o3 a b", "o2 o3 a b c", true, 0),
            ("page starts inside the older block, nothing new", "o1 o2 a b", "o2 a b", true, 0),
            ("whole history inside the page, older ids above", "c d", "a b c d e", true, 2),
            ("whole history at the end of the page", "c d", "a b c d", true, 2),
            ("non-lexical ids keep server order", "z a m", "a m d", true, 0),
            ("disjoint", "a b c", "e f g", false, 0),
            ("backward window", "b c d", "a b c", false, 0),
            ("shorter tail: the newest loaded id is gone", "a b c d", "b c", false, 0),
            ("tail deletion while starting inside the older block", "o1 o2 a b c", "o2 a b", false, 0),
            ("missing middle id", "a b c d", "a c d", false, 0),
            ("reordered", "a b c d", "a c b d", false, 0),
            ("old prefix moved behind the suffix", "a b c", "b c a", false, 0),
            ("insertion inside the overlap", "a b c", "a x b c", false, 0),
            ("older loaded id returns as a new one", "o1 a b c", "b c o1", false, 0),
            ("history is not one run of the page", "b d", "a b c d", false, 0),
            ("history run reordered inside the page", "b c", "a c b", false, 0),
            ("history run cut by the end of the page", "c d e", "a b c d", false, 0),
            ("loaded history answered by an empty page", "a b", "", false, 0),
        })
        {
            var result = OpenCodeMessageWindowConnection.Connects(ConnectionIds(history), ConnectionIds(window), out var rows);
            Check(result == connects && rows == above, $"connection rule: {name}");
        }

        foreach (var invalid in new string?[] { null, "", " ", "x\ty", "x\0y", "a" })
        {
            Check(!OpenCodeMessageWindowConnection.Connects(new[] { "a" }, new[] { "a", invalid }, out var rows) && rows == 0,
                "connection rule: an empty, blank, control-character or repeated id in the page never connects");
            Check(!OpenCodeMessageWindowConnection.Connects(new[] { "a", invalid }, new[] { "a", "b" }, out _)
                && !OpenCodeMessageWindowConnection.Connects(new[] { "a", invalid }, Array.Empty<string?>(), out _),
                "connection rule: the same id in the loaded history never connects");
            Check(!OpenCodeMessageWindowConnection.Connects(Array.Empty<string?>(), new[] { "a", invalid }, out _),
                "connection rule: an invalid first page is not certified either");
        }

        return Task.CompletedTask;
    }

    private static async Task MessageWindowConnectionPage()
    {
        var backend = new Backend();
        backend.OnRequest(_ => Task.FromResult(Page(1, 2, null)));
        using var client = backend.CreateClient();
        var page = new OpenCodePage();
        page.TestActivate(Session, client);

        // A page that reaches back into the older block: connected, and no id is ever held twice.
        page.TestApplyRefresh(Asc(3, 4), "older", explicitRefresh: false);
        await page.TestLoadOlderAsync();
        Check(page.TestHistoryComplete && SameIds(Ids(page), 1, 4), "older block of two rows precedes the newest page");
        page.TestApplyRefresh(Asc(2, 5), null, explicitRefresh: false);
        Check(page.TestHistoryComplete && SameIds(Ids(page), 1, 5), "a page starting inside the older block connects");
        page.TestApplyRefresh(Asc(4, 6), null, explicitRefresh: false);
        Check(page.TestHistoryComplete && SameIds(Ids(page), 1, 6), "rows shared with the older block roll off once, in order");
        page.TestApplyRefresh(Asc(1, 5), null, explicitRefresh: false);
        Check(!page.TestHistoryComplete && Ids(page).Distinct().Count() == Ids(page).Count,
            "a tail deletion seen from inside the older block stays a gap and repeats no row");

        // Rows above the loaded history: credible while the server reports older history, a gap once it said there is none.
        var grown = new OpenCodePage();
        grown.TestActivate(Session, client);
        grown.TestApplyRefresh(Asc(5, 6), "first", explicitRefresh: false);
        grown.TestApplyRefresh(Asc(3, 7), "second", explicitRefresh: false);
        Check(SameIds(Ids(grown), 3, 7) && grown.TestNextCursor == "second", "a larger page around the loaded rows restarts the unused chain");
        await grown.TestLoadOlderAsync();
        Check(grown.TestHistoryComplete && SameIds(Ids(grown), 1, 7), "a larger page around the loaded rows connects while older history exists");

        var ended = new OpenCodePage();
        ended.TestActivate(Session, client);
        ended.TestApplyRefresh(Asc(5, 6), null, explicitRefresh: false);
        Check(ended.TestHistoryComplete, "a first page without cursor is complete history");
        ended.TestApplyRefresh(Asc(3, 7), null, explicitRefresh: false);
        Check(!ended.TestHistoryComplete, "rows above history the server called complete are a gap");
    }
}
