using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

// The server's notice after 转入后台 (upstream packages/core/src/session.ts, Session.background): the first sentence,
// an empty line, "Backgrounded work:", one "- <job type>: <job title>" item per job, an empty line, the paragraph for
// the model. A shell job's title is its whole command, so an item may span many lines.
internal static partial class Program
{
    private const string ManualFirst = "User requested that active blocking work be moved to the background.";
    private const string ManualLast = "The backgrounded work is still unfinished. Move on to other work if you can. If there is nothing else useful to do, finish your response. Do not wait, sleep, poll, or report the backgrounded work as complete until a later completion notification is added to the conversation.";

    // Same shape as the owner's command, different content: two lines, a heredoc with a script (an empty line and a
    // line that begins with "- " inside it), the heredoc's end, a tail.
    private const string ManualCommand = "T=/tmp/fc-demo; rm -f $T/x.log\n"
        + "{ printf 'param($Root)\\n'; cat <<'EOF'\n"
        + "$ErrorActionPreference = 'Stop'\n"
        + "- not a list item, a script line\n"
        + "\n"
        + "Get-ChildItem $Root | Measure-Object\n"
        + "EOF\n"
        + "} > $T/x.ps1; tail -n 3 $T/x.log";

    private static void ManualBackgroundNotices()
    {
        var before = _assertions;
        var notice = ManualNotice("msg_manual_notice", "- shell: " + ManualCommand);
        var call = ManualShellCall("msg_manual_call", "part_manual_call", ManualCommand);
        var user = new OpenCodeMessage { Id = "msg_manual_user", Type = "user", Text = "A normal request", Time = new() { Created = 1 } };

        // The real view, with the call: the tool row owns the operation, the notice adds nothing and shows no raw text.
        ConversationViewTestProbe.Reset();
        var view = new OpenCodeConversationView();
        view.ApplyMessages(new[] { user, call, notice });
        Check(!ManualRawTextShown(view), "manual.multi-line-notice-is-not-raw-text");
        Check(!Constructed<OpenCodeTimelineChipView>().Any(), "manual.represented-item-adds-no-second-row");
        view.ClearMessages();

        // The reader: one item, whose title is the whole command.
        Check(OpenCodeManualBackgroundIndex.TryReadNotice(notice, out var items) && items.Count == 1
            && items[0] == ("shell", ManualCommand), "manual.multi-line-shell-item-is-read-whole");
        var index = new OpenCodeManualBackgroundIndex();
        Check(index.Update(new[] { user, call, notice }) && index.Contains("msg_manual_call", "part_manual_call")
            && index.IsNoticeItemRepresented(notice.Id, "shell", ManualCommand), "manual.multi-line-item-binds-the-exact-running-call");
        Check(OpenCodeToolRowPresentation.Build(call.Content!.Single(), manualBackground: true).Summary.Contains("后台运行中"),
            "manual.bound-call-row-says-background-running");

        // Without the call in the loaded history the notice keeps its own row: one line, full command in the detail.
        ConversationViewTestProbe.Reset();
        view = new OpenCodeConversationView();
        view.ApplyMessages(new[] { user, notice });
        var chip = Constructed<OpenCodeTimelineChipView>().Single();
        Check(chip.Content.Name == "终端（后台）" && chip.Content.Target == "T=/tmp/fc-demo; rm -f $T/x.log …"
            && chip.Content.Summary == "后台运行中" && chip.Content.Status == OpenCodeToolRowStatus.Running,
            "manual.multi-line-row-is-one-line-like-the-tool-row");
        Check(chip.Content.Target == OpenCodeToolRowPresentation.Build(call.Content!.Single()).Target,
            "manual.row-shortens-the-command-exactly-as-the-tool-row-does");
        Check(chip.Content.DetailText == ManualCommand && !chip.Content.AccessibleName.Contains('\n')
            && !chip.Content.AccessibleName.Contains("EOF"), "manual.full-command-only-in-the-detail");
        Check(!ManualRawTextShown(view) && !ManualEnglish(chip.Content), "manual.paragraph-for-the-model-never-shown");
        view.ClearMessages();

        // One line: unchanged.
        const string oneLine = "bun run build";
        ConversationViewTestProbe.Reset();
        view = new OpenCodeConversationView();
        view.ApplyMessages(new[] { user, ManualNotice("msg_manual_one", "- shell: " + oneLine) });
        chip = Constructed<OpenCodeTimelineChipView>().Single();
        Check(chip.Content is { Name: "终端（后台）", Target: oneLine, Summary: "后台运行中", DetailText: oneLine }
            && chip.Content.AccessibleName == "终端（后台） · " + oneLine + " · 后台运行中（通知时尚未完成）", "manual.one-line-row-unchanged");
        view.ClearMessages();

        // More real notices that were refused before.
        Check(OpenCodeManualBackgroundIndex.TryReadNotice(ManualNotice("n", "- shell: a\r\nb\n- subagent: Review the patch"), out items)
            && items.SequenceEqual(new[] { ("shell", "a\r\nb"), ("subagent", "Review the patch") }), "manual.carriage-return-in-a-command-is-kept");
        Check(OpenCodeManualBackgroundIndex.TryReadNotice(ManualNotice("n", "- shell: sleep 60\n- shell: sleep 60"), out items)
            && items.Count == 2, "manual.two-jobs-with-one-title-are-two-items");
        Check(OpenCodeManualBackgroundIndex.TryReadNotice(ManualNotice("n", "- shell: sh_01JABCDEF"), out items)
            && items.Single() == ("shell", "sh_01JABCDEF"), "manual.job-id-in-place-of-an-empty-title-is-read");
        var scripts = ManualNotice("msg_manual_script", "- shell: echo ready\n- codemode: Code Mode script");
        Check(OpenCodeManualBackgroundIndex.TryReadNotice(scripts, out items)
            && items.SequenceEqual(new[] { ("shell", "echo ready"), ("codemode", "Code Mode script") }),
            "manual.v244-code-mode-bullet-is-not-part-of-the-shell-command");
        var script = call with { Content = new() { call.Content!.Single() with
        {
            Name = "execute", State = JsonSerializer.SerializeToElement(new
            {
                status = "running", metadata = new { background = true },
            }),
        } } };
        var scriptIndex = new OpenCodeManualBackgroundIndex();
        Check(!OpenCodeToolRowPresentation.Build(script.Content!.Single()).IsBackground
            && scriptIndex.Update(new[] { script, scripts }) && scriptIndex.Contains(script.Id!, script.Content!.Single().Id!)
            && OpenCodeToolRowPresentation.Build(script.Content!.Single(), manualBackground: true)
                is { Name: "脚本执行", Summary: "后台运行中", IsBackground: true },
            "manual.v244-execute-progress-flag-allows-association-but-is-not-evidence-of-detachment");
        ConversationViewTestProbe.Reset();
        view = new OpenCodeConversationView();
        view.ApplyMessages(new[] { ManualNotice("msg_manual_script_only", "- codemode: Code Mode script") });
        Check(Constructed<OpenCodeTimelineChipView>().Single().Content is { Name: "脚本执行（后台）", Summary: "已转入后台", Status: null },
            "manual.v244-orphan-script-notice-does-not-claim-live-state");
        view.ClearMessages();

        index.Clear();
        var twin = ManualShellCall("msg_manual_twin", "part_manual_twin", "sleep 60");
        var twin2 = ManualShellCall("msg_manual_twin2", "part_manual_twin2", "sleep 60");
        Check(!index.Update(new[] { user, twin, twin2, ManualNotice("msg_manual_twins", "- shell: sleep 60\n- shell: sleep 60") })
            && !index.Contains("msg_manual_twin", "part_manual_twin"), "manual.same-title-jobs-are-never-guessed-onto-calls");
        index.Clear();
        Check(!index.Update(new[] { user, ManualShellCall("msg_manual_call", "part_manual_call", ManualCommand + "\n"), notice }),
            "manual.association-compares-the-whole-title");

        // Unreadable items: one quiet row, nothing else.
        foreach (var broken in new[]
        {
            ManualFirst,
            ManualFirst + "\n\nBackgrounded work:\n- shell: " + ManualCommand,
            ManualFirst + "\n\nBackgrounded work:\n- image: a picture\n\n" + ManualLast,
            ManualFirst + "\n\nBackgrounded work:\n- shell: \n\n" + ManualLast,
            ManualFirst + "\n\nSomething the server may write one day.\n\n" + ManualLast,
        })
        {
            var unreadable = new OpenCodeMessage { Id = "msg_manual_broken", Type = "synthetic", Text = broken, Time = new() { Created = 20 } };
            Check(OpenCodeManualBackgroundIndex.TryReadNotice(unreadable, out items) && items.Count == 0, "manual.unreadable-notice-is-still-the-notice");
            ConversationViewTestProbe.Reset();
            view = new OpenCodeConversationView();
            view.ApplyMessages(new[] { user, call, unreadable });
            chip = Constructed<OpenCodeTimelineChipView>().Single();
            Check(chip.Content is { Name: "已转入后台", Target: "", Summary: "", Status: null, DetailText: null, AccessibleName: "已转入后台" }
                && chip.Content.Properties.Count == 0 && !ManualRawTextShown(view), "manual.unreadable-notice-is-one-quiet-row");
            view.ClearMessages();
        }

        // Machine origin stays strict. A person's own message that quotes the notice is an ordinary message.
        var envelope = notice with { Id = "msg_manual_envelope", Type = "user", Text = null,
            Content = new() { new() { Id = "part_manual_envelope", Type = "text", Synthetic = true, Text = notice.Text } } };
        Check(OpenCodeManualBackgroundIndex.TryReadNotice(envelope, out items) && items.Single() == ("shell", ManualCommand),
            "manual.all-synthetic-user-envelope-is-machine-origin");
        var quotes = new[]
        {
            notice with { Id = "msg_manual_quote", Type = "user" },
            notice with { Id = "msg_manual_quote_parts", Type = "user", Text = null,
                Content = new() { new() { Id = "part_manual_quote", Type = "text", Text = notice.Text } } },
            notice with { Id = "msg_manual_quote_mixed", Type = "user", Text = null, Content = new()
            {
                new() { Id = "part_manual_mixed_a", Type = "text", Synthetic = true, Text = notice.Text },
                new() { Id = "part_manual_mixed_b", Type = "text", Text = "请看这个" },
            } },
            notice with { Id = "msg_manual_quote_assistant", Type = "assistant", Text = null, Time = new() { Created = 4, Completed = 5 },
                Content = new() { new() { Id = "part_manual_quote_assistant", Type = "text", Text = notice.Text } } },
        };
        Check(quotes.All(quote => !OpenCodeManualBackgroundIndex.TryReadNotice(quote, out _)), "manual.a-quoted-notice-is-not-the-notice");
        Check(!OpenCodeManualBackgroundIndex.TryReadNotice(notice with { Text = "> " + notice.Text }, out _)
            && !OpenCodeManualBackgroundIndex.TryReadNotice(notice with { Text = "Note: " + ManualFirst }, out _),
            "manual.machine-text-that-does-not-begin-with-the-first-sentence-is-not-the-notice");
        ConversationViewTestProbe.Reset();
        view = new OpenCodeConversationView();
        view.ApplyMessages(new[] { quotes[0], quotes[3] });
        Check(!Constructed<OpenCodeTimelineChipView>().Any()
            && ConversationViewTestProbe.Records.Count(record => record.Operation == "Render" && record.Input as string == notice.Text) >= 2,
            "manual.quoted-notice-stays-ordinary-visible-prose");
        view.ClearMessages();
        Console.WriteLine($"PASS manual background notices: {_assertions - before} assertions; real reader/index/ConversationView with inert rows, nothing drawn on a screen.");
    }

    private static OpenCodeMessage ManualNotice(string id, string items) => new()
    {
        Id = id, Type = "synthetic", Time = new() { Created = 20 },
        Text = string.Join("\n", new[] { ManualFirst, "", "Backgrounded work:", items, "", ManualLast }),
    };

    private static OpenCodeMessage ManualShellCall(string messageId, string partId, string command) => new()
    {
        Id = messageId, Type = "assistant", Time = new() { Created = 2 },
        Content = new() { new() { Id = partId, Type = "tool", Name = "shell", Time = new() { Created = 2, Ran = 10 },
            State = JsonSerializer.SerializeToElement(new { status = "running", input = new { command } }) } },
    };

    private static bool ManualEnglish(OpenCodeTimelineRowContent content)
        => (content.Name + content.Target + content.Summary + content.AccessibleName + content.DetailTitle + content.DetailText)
            .Contains("background", StringComparison.OrdinalIgnoreCase);

    // Any TextBlock under any entry, or any prose presenter, that carries the notice's own sentences.
    private static bool ManualRawTextShown(OpenCodeConversationView view)
    {
        static bool Raw(string? text) => text is not null
            && (text.Contains("User requested", StringComparison.Ordinal) || text.Contains("Backgrounded work", StringComparison.Ordinal)
                || text.Contains("still unfinished", StringComparison.Ordinal));
        static bool Walk(object? element) => element switch
        {
            TextBlock block => Raw(block.Text),
            Panel panel => panel.Children.Cast<object>().Any(Walk),
            Border border => Walk(border.Child),
            ContentControl control => Walk(control.Content),
            _ => false,
        };
        var entries = (IEnumerable)view.GetType().GetField("_entries", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!;
        return entries.Cast<object>().Any(entry => Walk(entry.GetType().GetProperty("Element")!.GetValue(entry)))
            || ConversationViewTestProbe.Records.Any(record => record.Operation == "Render" && Raw(record.Input as string));
    }
}
