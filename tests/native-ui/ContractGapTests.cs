// SPDX-License-Identifier: GPL-3.0-or-later
// Places where the client and the server plugin (opencode-qol kernel/plugins/native-ui) disagreed about what a
// valid card is. Each check runs the client code; none of them reads the server.
using System;
using System.Collections.Generic;
using System.Linq;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.NativeUi;

internal static class ContractGapTests
{
    internal static void Run(string repo, Action<bool, string> require)
    {
        var checks = 0;
        void Check(bool condition, string message) { checks++; require(condition, message); }
        var catalog = NativeUiCatalog.Default; var parser = new NativeUiParser(catalog);

        // Token limit: the server skips whitespace before counting (validate.ts, scan), so line breaks are free.
        static bool Refused(Action action) { try { action(); return false; } catch (NativeUiLimitException) { return true; } }
        string Numbers(int count) => "x = [" + string.Concat(Enumerable.Repeat("1,", count)) + "]"; // 2 * count + 4 tokens
        var full = Numbers((catalog.Limits.Nodes - 4) / 2);
        Check(NativeUiSyntax.Tokenize(full, catalog.Limits).Count(token => token.Kind is not (NativeUiTokenKind.Newline or NativeUiTokenKind.EOF)) == catalog.Limits.Nodes,
            "The fixture has exactly as many tokens as the limit allows");
        Check(!Refused(() => NativeUiSyntax.Tokenize(full, catalog.Limits)), "A program with exactly 4,096 tokens is accepted");
        Check(Refused(() => NativeUiSyntax.Tokenize(full + "\ny = 1", catalog.Limits)), "One token more than the limit is still refused");
        Check(!Refused(() => NativeUiSyntax.Tokenize(full.Replace(",", ",\n", StringComparison.Ordinal) + new string('\n', 5000), catalog.Limits)),
            "Line breaks do not count toward the token limit, inside brackets or between statements");
        var spaced = parser.Parse("$n = 1\n" + new string('\n', 60000) + "root = Text(\"ok\")");
        using (var runtime = new NativeUiRuntime(spaced, catalog))
            Check(spaced.Errors.Count == 0 && runtime.EvaluateRoot() is { TypeName: "Text" },
                "A short program with 60,000 blank lines between its statements parses and renders, as the server accepts it");

        // Link and @OpenUrl: a URL with a user-info part is refused, and the refusal never repeats the URL.
        const string secretUrl = "https://alice:hunter2@example.org/report?x=1";
        foreach (var url in new[] { secretUrl, "https://alice@example.org/", "http://:hunter2@example.org/", " " + secretUrl + " " })
            Check(NativeUiSafety.UrlRefusal(url) is { Length: > 0 } refusal && !refusal.Contains("hunter2", StringComparison.Ordinal) && !refusal.Contains("alice", StringComparison.Ordinal) && !refusal.Contains("example", StringComparison.Ordinal),
                "A URL with user-info is refused without repeating any part of it: " + url.Trim().Split('@')[^1]);
        foreach (var url in new[] { "https://example.org/", "https://example.org/a?mail=alice@example.org", "https://example.org/@alice", "http://example.org:8080/a#b@c" })
            Check(NativeUiSafety.UrlRefusal(url) is null, "An ordinary http(s) URL with @ outside the authority is still opened: " + url);
        Check(NativeUiSafety.UrlRefusal("file:///x") == "仅允许 http(s) URL" && NativeUiSafety.UrlRefusal("/relative") == "仅允许 http(s) URL" && NativeUiSafety.UrlRefusal(null) == "仅允许 http(s) URL",
            "Other unusable targets keep their existing wording");
        using (var runtime = new NativeUiRuntime(parser.Parse("$n = 0\nroot = Button(\"Open\", Action([@OpenUrl(\"" + secretUrl + "\"), @Set($n, 1)]))"), catalog))
        {
            var asked = 0; runtime.OpenUrl = _ => { asked++; return System.Threading.Tasks.Task.FromResult(new NativeUiHostResult(true, "opened")); };
            var button = runtime.EvaluateRoot()!;
            runtime.ExecuteAsync((NativeUiActionPlan)button.Props["action"]!).GetAwaiter().GetResult();
            Check(asked == 0 && NativeUiValues.Number(runtime.Get("$n")) == 0 && runtime.Status.Length > 0 && !runtime.Status.Contains("hunter2", StringComparison.Ordinal) && !runtime.Status.Contains("alice", StringComparison.Ordinal),
                "@OpenUrl with credentials never reaches the host, stops the action sequence and reports without the secret");
        }
        Check(!Refused(() => NativeUiSafety.Check("See " + secretUrl + " for the syntax.", catalog.Limits)),
            "Text that only mentions such a URL is still a valid card, as it is for the server");
        string Source(string name) => System.IO.File.ReadAllText(System.IO.Path.Combine(repo, "src/FluentCode/Pages/OpenCode/NativeUi", name));
        Check(Source("NativeUiRenderer.Components.cs").Contains("if (NativeUiSafety.UrlRefusal(url) is { } refusal) return new(false, refusal);", StringComparison.Ordinal),
            "The confirmation flyout refuses such a URL before it would show it");
        Check(Source("NativeUiRenderer.Content.cs").Contains("link.IsEnabled = refusal is null && !_runtime.IsExecuting; ToolTipService.SetToolTip(link, refusal ?? S(node, \"url\"));", StringComparison.Ordinal),
            "A Link with such a URL is disabled and its tooltip gives the reason instead of the URL");

        // ListItem.marker: drawn by the List for its items, by the item itself everywhere else.
        Check(NativeUiStyleMath.ListItemOwnsMarker("root#root:Card/children/0#:ListItem") && NativeUiStyleMath.ListItemOwnsMarker("root#root:Col/children/3#step:ListItem")
            && NativeUiStyleMath.ListItemOwnsMarker("root#root:Card/children/0#:List/items/1#:ListItem/children/0#:ListItem"),
            "A ListItem outside a List, or nested in another item's children, draws its own marker");
        Check(!NativeUiStyleMath.ListItemOwnsMarker("root#root:Card/children/0#:List/items/2#:ListItem") && !NativeUiStyleMath.ListItemOwnsMarker("root#root:Card/children/0#steps:List/items/12#first:ListItem"),
            "A ListItem that is an item of a List leaves the marker to the List, so it is not drawn twice");
        using (var runtime = new NativeUiRuntime(parser.Parse("root = Card([ListItem(\"Pack\", \"Tonight\", \"1.\")])"), catalog))
            Check(runtime.EvaluateRoot() is { } card && card.Props["children"] is IReadOnlyList<object?> { Count: 1 } children
                && children[0] is NativeUiElement { TypeName: "ListItem" } alone && NativeUiValues.Text(alone.Props.GetValueOrDefault("marker")) == "1.",
                "The marker of a standalone ListItem reaches the renderer's model");
        var content = Source("NativeUiRenderer.Content.cs");
        Check(content.Contains("var ownMarker = NativeUiStyleMath.ListItemOwnsMarker(key);", StringComparison.Ordinal)
            && content.Contains("itemMarker.Text = ownMarker ? S(node, \"marker\") : \"\";", StringComparison.Ordinal)
            && content.Contains("var custom = values[i] is NativeUiElement entry ? S(entry, \"marker\") : \"\";", StringComparison.Ordinal),
            "The renderer shows a standalone item's marker and the List still reads its items' markers");

        Console.WriteLine($"PASS native-ui contract gaps; {checks} checks");
    }
}
