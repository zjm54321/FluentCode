using System;
using System.Linq;
using System.Text.Json;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml.Controls;

internal static partial class Program
{
    // A card click in the transcript (NativeUiCardSelectionText): the bubble paints the user's sentence and is told
    // the card data for its 卡片选择 line; the menu, and so 复制整段 and 撤回, keep the message as it was sent.
    private static void CardSelectionBubbles()
    {
        var before = _assertions;
        ConversationViewTestProbe.Reset();
        var view = new OpenCodeConversationView();
        // Exactly what 1.2611.23 sent for the card in the user's report, then the spelling written from now on.
        const string reported = "界面迁移剩余项：建议\n\n[交互卡片选择]\n{\"context\":null,\"formState\":{\"$choice\":\"\\u5EFA\\u8BAE\"}}";
        const string readable = "请安排行程\n\n[交互卡片选择]\n{\"formState\":{\"$destination\":\"里斯本\",\"$days\":3}}";
        const string lookalike = "看这个\n\n[交互卡片选择]\n{\"formState\":{}} 后面还有字";
        OpenCodeMessage User(string id, string text, long at) => new() { Id = id, Type = "user", Text = text, Time = new() { Created = at } };
        OpenCodeMessage Answer(string id, long at) => new()
        {
            Id = id, Type = "assistant", Time = new() { Created = at, Completed = at + 1 },
            Content = new() { new() { Id = id + "_text", Type = "text", Text = "好的" } },
        };
        var first = User("msg_card_u1", reported, 1);
        var second = User("msg_card_u2", readable, 4);
        var third = User("msg_card_u3", lookalike, 7);
        var fourth = User("msg_card_u4", "普通消息", 10);
        var outlineChanges = 0;
        view.TurnOutlineChanged += (_, _) => outlineChanges++;
        var messages = new[] { first, Answer("msg_card_a1", 2), second, Answer("msg_card_a2", 5), third, Answer("msg_card_a3", 8), fourth };
        view.ApplyMessages(messages);

        var presenters = Constructed<OpenCodeRichTextPresenter>().ToArray();
        var bubbles = Constructed<OpenCodeUserBubbleView>().ToArray();
        var menus = Constructed<OpenCodeMessageMenuProbe>().ToArray();
        OpenCodeUserBubbleView BubbleOf(OpenCodeRichTextPresenter presenter) => bubbles.Single(bubble => bubble.Element is Border border
            && (ReferenceEquals(border.Child, presenter.Element) || border.Child is StackPanel panel && panel.Children.Contains(presenter.Element)));

        var firstText = presenters.Single(p => p.Source == "界面迁移剩余项：建议");
        Check(BubbleOf(firstText) is { Delivered: true, CardSelection: { Summary: "choice：建议", Sentence: "界面迁移剩余项：建议" } },
            "card.reported-message-paints-the-sentence-and-tells-the-bubble-choice-without-dollar");
        var secondText = presenters.Single(p => p.Source == "请安排行程");
        Check(BubbleOf(secondText).CardSelection is { Summary: "destination：里斯本 · days：3" }, "card.readable-spelling-paints-the-same-way");
        Check(!presenters.Any(p => p.Source is { } source && (source.Contains("formState", StringComparison.Ordinal) || source.Contains("卡片选择", StringComparison.Ordinal))
                && !ReferenceEquals(p, presenters.Single(q => q.Source == lookalike))),
            "card.no-recognised-bubble-renders-the-marker-or-the-json-as-text");
        var thirdText = presenters.Single(p => p.Source == lookalike);
        Check(BubbleOf(thirdText).CardSelection is null && BubbleOf(presenters.Single(p => p.Source == "普通消息")).CardSelection is null,
            "card.text-after-the-json-or-an-ordinary-message-stays-an-ordinary-bubble");
        Check(firstText.RenderedAsComplete == true && secondText.RenderedAsComplete == true, "card.sentence-is-finished-text-like-every-user-message");

        // Copy whole / 撤回 work on the message as it was sent.
        Check(menus.Count(m => m.WholeText() == reported) == 1 && menus.Count(m => m.WholeText() == readable) == 1
            && menus.Count(m => m.WholeText() == lookalike) == 1, "card.menu-copies-the-full-original-text-card-data-included");
        Check(ReferenceEquals(firstText.TextContextFlyout, menus.Single(m => m.WholeText() == reported))
            && ReferenceEquals(BubbleOf(firstText).Element.ContextFlyout, firstText.TextContextFlyout),
            "card.the-sentence-and-the-rest-of-the-bubble-share-that-one-menu");

        // Turn navigator: a card click is listed by its sentence; the hover card asks the same question.
        Check(view.TurnOutline.Select(turn => turn.Prompt).SequenceEqual(new[] { "界面迁移剩余项：建议", "请安排行程", lookalike, "普通消息" }),
            "card.turn-navigator-lists-the-sentence-alone");
        Check(view.TurnPreview(0) is { Question: "界面迁移剩余项：建议", Reply: "好的" }, "card.turn-hover-card-shows-the-sentence-alone");
        var outline = view.TurnOutline;
        var changes = outlineChanges;
        view.ApplyMessages(messages.Append(Answer("msg_card_a4", 11)).ToArray());
        Check(outlineChanges == changes && ReferenceEquals(view.TurnOutline, outline),
            "card.a-later-snapshot-does-not-rebuild-or-announce-an-unchanged-turn-list");

        // The same bubble follows an edited message both ways.
        var updates = BubbleOf(firstText).CardSelectionUpdates;
        view.ApplyMessages(new[] { first with { Text = "改成普通的一句话" }, messages[1], second, messages[3], third, messages[5], fourth });
        Check(firstText.Source == "改成普通的一句话" && BubbleOf(firstText).CardSelection is null && BubbleOf(firstText).CardSelectionUpdates > updates,
            "card.message-that-stops-being-a-card-click-loses-its-data-line");
        var changed = "界面迁移剩余项：全部关闭\n\n[交互卡片选择]\n{\"formState\":{\"$choice\":\"全部关闭\",\"$confirm\":true}}";
        view.ApplyMessages(new[] { first with { Text = changed }, messages[1], second, messages[3], third, messages[5], fourth });
        Check(firstText.Source == "界面迁移剩余项：全部关闭" && BubbleOf(firstText).CardSelection is { Summary: "choice：全部关闭 · confirm：是" }
            && menus.Single(m => ReferenceEquals(m, firstText.TextContextFlyout)).WholeText() == changed,
            "card.updated-card-click-updates-sentence-data-line-and-copied-text-in-place");
        Check(view.TurnOutline[0].Prompt == "界面迁移剩余项：全部关闭", "card.turn-navigator-follows-the-updated-sentence");

        // Still pending (插入当前回合): the dashed bubble is painted the same way before it is delivered.
        ConversationViewTestProbe.Reset();
        var pendingView = new OpenCodeConversationView();
        OpenCodeInboxItem Pending(string text) => new()
        {
            Id = "msg_card_pending", SessionId = "ses_card", Type = "user", Delivery = "steer",
            Payload = JsonSerializer.SerializeToElement(new { text }),
        };
        pendingView.ApplyAdmittedSteer("ses_card", new[] { Pending(reported) }, canChangeDelivery: _ => true);
        var pendingText = Constructed<OpenCodeRichTextPresenter>().Single(p => p.Source == "界面迁移剩余项：建议");
        var pendingBubble = Constructed<OpenCodeUserBubbleView>().Single();
        Check(pendingText.Source == "界面迁移剩余项：建议" && pendingBubble is { Delivered: false, CardSelection: { Summary: "choice：建议" } },
            "card.pending-bubble-paints-the-sentence-and-the-same-data-line");
        Check(Constructed<OpenCodeMessageMenuProbe>().Last().WholeText() == reported, "card.pending-bubble-menu-copies-the-full-original-text");
        Check(ConversationViewTestProbe.Records.Any(record => record.Operation == "AutomationName" && record.Input as string == "改为排队：界面迁移剩余项：建议")
            && !ConversationViewTestProbe.Records.Any(record => record.Operation == "AutomationName" && record.Input is string name && name.Contains("formState", StringComparison.Ordinal)),
            "card.pending-bubble-switch-button-is-named-by-the-sentence");
        pendingView.ApplyAdmittedSteer("ses_card", new[] { Pending("改成普通消息") }, canChangeDelivery: _ => true);
        Check(pendingText.Source == "改成普通消息" && pendingBubble.CardSelection is null, "card.pending-bubble-follows-a-change-to-an-ordinary-message");
        Console.WriteLine($"PASS card selection bubbles: {_assertions - before} assertions; real ConversationView + recogniser, inert bubble/rich-text/menu boundaries.");
    }
}
