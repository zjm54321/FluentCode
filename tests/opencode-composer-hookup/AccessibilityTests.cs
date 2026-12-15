using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using FluentCode.Pages.OpenCode;
using Microsoft.UI.Xaml.Automation;

internal static partial class Program
{
    private static void SendProgressAccessibility(string repo)
    {
        var before = checks;
        foreach (var sending in new[] { false, true })
            foreach (var working in new[] { false, true })
                foreach (var progress in new[] { false, true })
                    Check(OpenCodeAccessibilityText.SendProgressStatus(sending, working, progress)
                        == (sending ? "正在发送消息" : working ? "正在生成回复" : progress ? "正在发送或生成回复" : "空闲"),
                        "a11y.progress-state-priority");
        using var fixture = new Fixture();
        var page = fixture.Page;
        page.SetSendingForAccessibility(false);
        Check(AutomationProperties.GetName(page.SendProgress) == "空闲"
            && AutomationProperties.GetItemStatus(page.SendProgress) == "空闲", "a11y.progress-idle");
        page.SetWorking();
        Check(AutomationProperties.GetName(page.SendProgress) == "正在生成回复"
            && AutomationProperties.GetItemStatus(page.SendProgress) == "正在生成回复"
            && AutomationProperties.GetItemStatus(page.SendStopButton) == "正在生成回复", "a11y.progress-generation");
        page.SetSendingForAccessibility(true);
        Check(AutomationProperties.GetName(page.SendProgress) == "正在发送消息"
            && AutomationProperties.GetItemStatus(page.SendProgress) == "正在发送消息"
            && AutomationProperties.GetItemStatus(page.SendStopButton) == "正在发送消息", "a11y.progress-sending-precedes-working");
        page.SetSendingForAccessibility(false);
        page.SetIdle();
        Check(AutomationProperties.GetName(page.SendProgress) == "空闲"
            && AutomationProperties.GetItemStatus(page.SendProgress) == "空闲"
            && AutomationProperties.GetItemStatus(page.SendStopButton) == "", "a11y.progress-clears-stale-state");
        var document = XDocument.Load(Path.Combine(repo, "src/FluentCode/Pages/OpenCodePage.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var ring = document.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "SendProgress");
        Check((string?)ring.Attribute("AutomationProperties.Name") == "正在发送或生成回复"
            && (string?)ring.Attribute("AutomationProperties.ItemStatus") == "空闲"
            && (string?)ring.Attribute("AutomationProperties.AutomationId") == "OpenCodeSendProgress", "a11y.progress-XAML-contract");
        Check((string?)ring.Attribute("Visibility") == "Collapsed"
            && (string?)ring.Attribute("Width") == "16" && (string?)ring.Attribute("Height") == "16", "a11y.progress-visual-contract-unchanged");
        Console.WriteLine($"PASS send-progress accessibility: {checks - before} assertions; actual UpdateComposerButtons, inert UI.");
    }
}

namespace FluentCode.Pages
{
    public sealed partial class OpenCodePage
    {
        internal void SetSendingForAccessibility(bool sending) { _isSending = sending; UpdateComposerButtons(); }
    }
}
