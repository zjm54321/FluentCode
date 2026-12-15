using System;
using System.IO;
using FluentCode.Pages.OpenCode;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

internal static partial class Program
{
    private static void RightPanelAccessibility()
    {
        var before = checks;
        var panel = new OpenCodeRightPanelView();
        panel.RenderSession(new("ses_first", "review", @"C:\work\project"));
        Check(AutomationProperties.GetName(panel.TitleForTest) == "会话标题：review", "a11y.panel-title-value");
        Check(AutomationProperties.GetName(panel.IdForTest) == "会话 ID：ses_first", "a11y.panel-id-value");
        Check(AutomationProperties.GetName(panel.DirectoryForTest) == @"工作目录：C:\work\project", "a11y.panel-full-Windows-path");
        panel.RenderSession(new("ses_second", "renamed", "/mnt/c/work/other"));
        Check(AutomationProperties.GetName(panel.TitleForTest) == "会话标题：renamed"
            && AutomationProperties.GetName(panel.IdForTest) == "会话 ID：ses_second"
            && AutomationProperties.GetName(panel.DirectoryForTest) == "工作目录：/mnt/c/work/other", "a11y.panel-reused-values-update");
        panel.RenderSession(new("ses_second", "renamed", ""));
        Check(AutomationProperties.GetName(panel.DirectoryForTest) == "工作目录：未提供", "a11y.panel-empty-path");
        panel.RenderSession(null);
        Check(AutomationProperties.GetName(panel.TitleForTest) == "会话标题：未提供"
            && AutomationProperties.GetName(panel.IdForTest) == "会话 ID：未提供"
            && AutomationProperties.GetName(panel.DirectoryForTest) == "工作目录：未提供", "a11y.panel-clears-stale-values");
        Check(OpenCodeAccessibilityText.MetadataName("工作目录", "  ") == "工作目录：未提供", "a11y.panel-whitespace-path");

        var repo = Environment.GetEnvironmentVariable("FC_SPLASH_REPO")!;
        var source = File.ReadAllText(Path.Combine(repo, "src/FluentCode/Pages/OpenCode/OpenCodeRightPanelView.cs"));
        foreach (var (field, id) in new[]
        {
            ("_title", "OpenCodeRightPanelSessionTitle"), ("_id", "OpenCodeRightPanelSessionId"), ("_directory", "OpenCodeRightPanelDirectoryValue"),
        })
            Check(source.Contains($"AutomationProperties.SetAutomationId({field}, \"{id}\");")
                && source.Contains($"AutomationProperties.SetHelpText({field}, \"只读\");"), "a11y.panel-stable-id-readonly-help: " + id);
        Check(source.Contains("AutomationProperties.SetAutomationId(directoryBox, \"OpenCodeRightPanelDirectory\");"), "a11y.panel-existing-container-id");
        Console.WriteLine($"PASS right-panel accessibility: {checks - before} assertions; actual RenderSession, inert UI fields.");
    }
}

namespace FluentCode.Pages.OpenCode
{
    internal sealed partial class OpenCodeRightPanelView
    {
        private readonly TextBlock _title = new(), _id = new(), _directory = new();
        internal TextBlock TitleForTest => _title;
        internal TextBlock IdForTest => _id;
        internal TextBlock DirectoryForTest => _directory;
        internal Microsoft.UI.Xaml.FrameworkElement Directory { get; } = new();
        internal Button CopyButton { get; } = new();
        internal Button LinkButton { get; } = new();
    }
}

namespace Microsoft.UI.Xaml
{
    public enum Visibility { Visible, Collapsed }
    public class FrameworkElement
    {
        public Visibility Visibility { get; set; }
        internal string AutomationName { get; set; } = "";
    }
}
namespace Microsoft.UI.Xaml.Controls
{
    public sealed class TextBlock : Microsoft.UI.Xaml.FrameworkElement { public string Text { get; set; } = ""; }
    public sealed class Button : Microsoft.UI.Xaml.FrameworkElement { public bool IsEnabled { get; set; } }
    public static class ToolTipService { public static void SetToolTip(object element, object? text) { } }
}
namespace Microsoft.UI.Xaml.Automation
{
    public static class AutomationProperties
    {
        public static void SetName(Microsoft.UI.Xaml.FrameworkElement element, string name) => element.AutomationName = name;
        public static string GetName(Microsoft.UI.Xaml.FrameworkElement element) => element.AutomationName;
    }
}
