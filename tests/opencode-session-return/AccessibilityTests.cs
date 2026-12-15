using System;
using System.Linq;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml.Automation;

internal static partial class Program
{
    private static void ConversationAccessibility()
    {
        var before = _assertions;
        Check(OpenCodeAccessibilityText.Summary(null) == "无文本内容", "a11y.empty-summary");
        Check(OpenCodeAccessibilityText.Summary(" \r\n hello\tworld \n") == "hello world", "a11y.single-line-summary");
        Check(OpenCodeAccessibilityText.Summary(new string('x', 1_000_000)).Length <= 80, "a11y.bounded-huge-text");
        Check(OpenCodeAccessibilityText.Summary(new string(' ', 1_000_000)) == "无文本内容", "a11y.bounded-whitespace-scan");
        var unicode = OpenCodeAccessibilityText.Summary(new string('x', 78) + "😀more");
        Check(!char.IsHighSurrogate(unicode[^2]) && unicode.EndsWith('…'), "a11y.no-split-surrogate");
        var keys = new[] { "msg_a", "msg/a", "msg_002Fa", "msg#a", "msg:a", "消息", "", "msg_a#1" };
        Check(keys.Select(key => OpenCodeAccessibilityText.MessageAutomationId("row", key)).Distinct().Count() == keys.Length,
            "a11y.injective-sanitized-ids");
        Check(OpenCodeAccessibilityText.MessageAutomationId("row", "msg/a") == OpenCodeAccessibilityText.MessageAutomationId("row", "msg/a"),
            "a11y.deterministic-id");
        Check(OpenCodeAccessibilityText.MessageAutomationId("row", "msg/a").All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'),
            "a11y.safe-id");

        ConversationViewTestProbe.Reset();
        var view = new OpenCodeConversationView();
        var user = new OpenCodeMessage { Id = "msg/user", Type = "user", Text = "first\nquestion", Time = new() { Created = 1 } };
        var assistant = new OpenCodeMessage
        {
            Id = "msg/assistant", Type = "assistant", Time = new() { Created = 2, Streamed = 3 },
            Content = new() { new() { Id = "part_a", Type = "text", Text = "first answer" } },
        };
        view.ApplyMessages(new[] { user, assistant, user with { Id = "msg_002Fuser", Time = new() { Created = 4 } } });
        var bubbles = Constructed<OpenCodeUserBubbleView>().ToArray();
        var bubble = bubbles[0];
        Check(bubbles.Length == 2 && AutomationProperties.GetAutomationId(bubbles[0].AutomationGroupForTest) != AutomationProperties.GetAutomationId(bubbles[1].AutomationGroupForTest),
            "a11y.unique-user-row-ids");
        Check(AutomationProperties.GetName(bubble.AutomationGroupForTest) == "用户消息：first question", "a11y.user-role-summary");
        Check(AutomationProperties.GetItemStatus(bubble.AutomationGroupForTest) == "已折叠", "a11y.user-initial-fold-status");
        Check(AutomationProperties.GetAutomationId(bubble.ToggleForTest) != AutomationProperties.GetAutomationId(bubbles[1].ToggleForTest)
            && AutomationProperties.GetName(bubble.ToggleForTest) == "展开用户消息：first question", "a11y.unique-contextual-toggles");
        bubble.SetExpanded(true);
        Check(AutomationProperties.GetName(bubble.ToggleForTest) == "收起用户消息：first question"
            && AutomationProperties.GetItemStatus(bubble.ToggleForTest) == "已展开"
            && AutomationProperties.GetItemStatus(bubble.AutomationGroupForTest) == "已展开", "a11y.expanded-toggle-and-root-sync");

        var assistantId = OpenCodeAccessibilityText.MessageAutomationId("OpenCodeAssistantMessage", assistant.Id!);
        var assistantElement = view.Children.Single(element => AutomationProperties.GetAutomationId(element) == assistantId);
        Check(AutomationProperties.GetName(assistantElement) == "助手消息：first answer"
            && AutomationProperties.GetItemStatus(assistantElement) == "正在生成回复", "a11y.assistant-streaming");
        view.ApplyMessages(new[]
        {
            user with { Text = "edited question" },
            assistant with { Time = new() { Created = 2, Completed = 5 }, Content = new() { new() { Id = "part_a", Type = "text", Text = "final answer" } } },
            user with { Id = "msg_002Fuser", Time = new() { Created = 4 } },
        });
        Check(ReferenceEquals(assistantElement, view.Children.Single(element => AutomationProperties.GetAutomationId(element) == assistantId))
            && AutomationProperties.GetName(assistantElement) == "助手消息：final answer"
            && AutomationProperties.GetItemStatus(assistantElement) == "已完成", "a11y.assistant-reused-row-updates");
        Check(Constructed<OpenCodeUserBubbleView>().Count() == 2
            && AutomationProperties.GetName(bubble.AutomationGroupForTest) == "用户消息：edited question"
            && AutomationProperties.GetName(bubble.ToggleForTest) == "收起用户消息：edited question"
            && AutomationProperties.GetItemStatus(bubble.AutomationGroupForTest) == "已展开", "a11y.user-reused-row-updates-preserve-expansion");
        bubble.SetExpanded(false);
        Check(AutomationProperties.GetName(bubble.ToggleForTest) == "展开用户消息：edited question"
            && AutomationProperties.GetItemStatus(bubble.AutomationGroupForTest) == "已折叠", "a11y.collapse-sync");
        Check(OpenCodeAccessibilityText.AssistantStatus(false, true, false, true) == "出错"
            && OpenCodeAccessibilityText.AssistantStatus(false, false, true, true) == "服务端记录了重试"
            && OpenCodeAccessibilityText.AssistantStatus(false, false, false, false) == "状态未提供", "a11y.error-retry-unknown-status");
        Console.WriteLine($"PASS conversation accessibility: {_assertions - before} assertions; actual rows and bubble metadata methods, inert layout/presenters.");
    }
}
