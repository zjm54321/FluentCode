using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;

internal static partial class Program
{
    private static void CuaPresentation(string repo)
    {
        var expected = new (string Method, string Name, string Glyph)[]
        {
            ("getCapabilities", "查看操控能力", "\uE7F4"), ("listApps", "列出应用", "\uE7F4"),
            ("findApps", "搜索应用", "\uE7F4"), ("getApp", "查看应用信息", "\uE7F4"),
            ("launchApp", "启动应用", "\uE7F4"), ("activate", "激活窗口", "\uE7F4"),
            ("show", "显示窗口", "\uE7F4"), ("listWindows", "列出窗口", "\uE7F4"),
            ("getState", "读取界面状态", "\uE7F4"), ("listActions", "查看可用操作", "\uE7F4"),
            ("getActionSchema", "查看操作说明", "\uE7F4"), ("performAction", "执行界面操作", "\uE8B0"),
            ("invoke", "触发控件", "\uE8B0"), ("mouseMove", "移动指针", "\uE8B0"),
            ("toggleMouse", "按下/释放鼠标", "\uE8B0"), ("click", "点击", "\uE8B0"),
            ("drag", "拖动", "\uE8B0"), ("scroll", "滚动", "\uE8B0"),
            ("setValue", "设置控件值", "\uE765"), ("selectText", "选择文字", "\uE765"),
            ("typeText", "输入文字", "\uE765"), ("paste", "粘贴", "\uE765"),
            ("pressKey", "按键", "\uE765"), ("sendKeyEvent", "发送键盘事件", "\uE765"),
            ("screenshot", "截取目标窗口", "\uE722"),
        };
        Check(OpenCodeCuaPresentation.Methods.Count == 25, "complete CUA presentation method table");
        foreach (var item in expected)
        {
            var inner = OpenCodeExecuteInnerCatalog.Find("tools.cua." + item.Method);
            Check(inner is not null && inner.Name == item.Name && inner.Glyph == item.Glyph, item.Method + " inner name/category glyph");
            foreach (var prefix in new[] { "cua.", "cua_", "tools.cua." })
            {
                var row = OpenCodeToolRowPresentation.Build(Tool(prefix + item.Method, "running", new { }, null, new { }));
                Check(row.Name == item.Name && row.GlyphOverride == item.Glyph && row.RawToolLabel == "", prefix + item.Method + " standalone Chinese/glyph/no raw badge");
                Check(row.Kind == OpenCodeToolKind.Other, prefix + item.Method + " never inherits file/browser semantics");
            }
            var permission = new OpenCodePermissionRequest { Action = "cua", Resources = ["tools.cua." + item.Method] };
            Check(OpenCodePermissionPresentation.DescribeRequestAction(permission) == "操控 Windows 应用 · " + item.Name, item.Method + " permission resource method name");
        }
        Check(OpenCodeExecuteInnerCatalog.Find("tools.cua.future") is null
            && OpenCodeCuaPresentation.Find("chrome.click") is null, "unknown methods/other namespaces stay raw");
        Check(OpenCodeAgentIcons.Glyph("cua") == "\uE7F4" && OpenCodeAgentIcons.DisplayName("CUA") == "桌面操控"
            && OpenCodeToolRowPresentation.SubagentDisplayName("cua") == "桌面操控", "CUA identity uses monitor and Chinese display");
        Check(OpenCodeAgentIcons.ThemeBrushKey("CUA") == "SystemFillColorSuccessBrush"
            && OpenCodeAgentIcons.ThemeBrushKey("fixer") is null, "CUA dedicated stable theme palette without new RGB pair");
        var agent = OpenCodeToolRowPresentation.Build(Tool("task", "running", new { agent = "cua", description = "检查应用" }, null, new { }));
        Check(agent.AgentName == "cua" && agent.Target.Contains("桌面操控", StringComparison.Ordinal), "CUA subagent row does not show Cua");
        Check(OpenCodePermissionPresentation.DescribeAction("cua") == "操控 Windows 应用"
            && OpenCodePermissionPresentation.DescribeAction("cua_system_input") == "前景键鼠输入与窗口激活", "both CUA permission actions");
        Check(OpenCodePermissionPresentation.DescribeRequestAction(new() { Action = "cua", Resources = ["*"] }) == "操控 Windows 应用", "CUA wildcard does not invent method");
        var args = JsonSerializer.Serialize(new { text = new string('字', 47) + "😀尾部", windowId = "win", elementId = "el", key = "Ctrl+C", query = "记事本", appName = "记事本" });
        var text = OpenCodeExecuteInnerCatalog.Summary(new("tools.cua.typeText", "running", args));
        Check(text == "文字：" + new string('字', 47) + "… · 窗口：win", "text safely bounded without cutting surrogate pair");
        var standalone = OpenCodeToolRowPresentation.Build(Tool("cua.typeText", "running",
            JsonSerializer.Deserialize<JsonElement>(args), null, new { }));
        Check(standalone.Target == text, "inner and standalone share short argument projection");
        Check(OpenCodeExecuteInnerCatalog.Summary(new("cua.findApps", null, args)) == "搜索：记事本"
            && OpenCodeExecuteInnerCatalog.Summary(new("cua.pressKey", null, args)) == "按键：Ctrl+C · 窗口：win"
            && OpenCodeExecuteInnerCatalog.Summary(new("cua.getApp", null, args)) == "应用：记事本", "useful query/key/application summaries");
        Check(OpenCodeExecuteInnerCatalog.Summary(new("cua.invoke", null, args)) == "控件：el · 窗口：win"
            && OpenCodeExecuteInnerCatalog.Summary(new("cua.getCapabilities", null, null)) == "", "target IDs and absent arguments");

        var raw = OpenCodeInstructionNoticeProjection.CodeModeCatalogPrefix
            + "\nNew tool namespaces are available: `cua`\nNew skills are available in addition to those previously listed:\n<id>cua</id>";
        var notice = OpenCodeCodeModeCatalogNotice.Parse(raw);
        Check(notice.Body == raw && notice.Summary.Contains("桌面操控", StringComparison.Ordinal)
            && !notice.Summary.Contains("cua", StringComparison.Ordinal), "catalog namespace/skill Chinese summary preserves original");
        Check(notice.Changes.Length == 2 && notice.Changes.All(change => change.Name == "cua"), "catalog raw change IDs preserved");
        var removed = OpenCodeCodeModeCatalogNotice.Parse(OpenCodeInstructionNoticeProjection.CodeModeCatalogPrefix
            + "\nThe following tools are no longer available and must not be called: tools.cua.click");
        Check(removed.Summary == "移除 点击" && removed.Changes.Single().Name == "tools.cua.click", "individual catalog method summary Chinese with raw ID intact");
        Check(OpenCodeCuaPresentation.DisplayIdentity("cua") == "桌面操控"
            && OpenCodeCuaPresentation.DisplayIdentity("other") == "other", "skill notice only localizes known identity");
        var skill = OpenCodeToolRowPresentation.Build(Tool("skill", "completed", new { id = "cua" }, null, new { }));
        Check(skill.Target == "桌面操控", "skill tool row Chinese target");
        var conversation = File.ReadAllText(Path.Combine(repo, "src/FluentCode/Pages/OpenCode/OpenCodeConversationView.cs"));
        Check(conversation.Contains("OpenCodeCuaPresentation.DisplayIdentity(message.Name ?? message.Skill", StringComparison.Ordinal)
            && conversation.Contains("Array.Empty<OpenCodeToolProperty>(), message.Text);", StringComparison.Ordinal), "skill notice projected label retains raw-text popup");

        foreach (var name in new[] { "cua", "cua.click", "tools.cua.click", "cua_click" })
            Check(OpenCodeWorkingPhrases.Activity(name) == OpenCodeWorkingActivity.DesktopControl, name + " desktop activity");
        foreach (var name in new[] { "getState", "listWindows", "listApps" })
            Check(OpenCodeWorkingPhrases.Activity("tools.cua." + name) == OpenCodeWorkingActivity.DesktopRead, name + " desktop read activity");
        Check(OpenCodeWorkingPhrases.Activity("cua.screenshot") == OpenCodeWorkingActivity.DesktopScreenshot, "desktop screenshot activity");
        var picker = new OpenCodeWorkingPhrasePicker(() => .6);
        picker.Start(OpenCodeWorkingActivity.Tool, OpenCodeWorkingFamily.Unknown, 0);
        picker.Tick(20_000);
        Check(picker.UpdateContext(OpenCodeWorkingActivity.DesktopControl, OpenCodeWorkingFamily.Unknown, 20_001)
            && picker.Current == "正在操控桌面…", "entering desktop immediately replaces playful generic phrase");
        Check(!picker.Tick(40_000) && picker.Current == "正在操控桌面…", "active desktop never rotates to generic/playful phrase");
        Check(picker.UpdateContext(OpenCodeWorkingActivity.DesktopRead, OpenCodeWorkingFamily.Unknown, 40_001)
            && picker.Current == "正在读取界面状态…", "live read activity phrase");
        Check(picker.UpdateContext(OpenCodeWorkingActivity.DesktopScreenshot, OpenCodeWorkingFamily.Unknown, 40_002)
            && picker.Current == "正在截取目标窗口…", "live screenshot phrase");
        Check(picker.UpdateContext(OpenCodeWorkingActivity.Tool, OpenCodeWorkingFamily.Unknown, 40_003)
            && picker.Current != "正在截取目标窗口…", "leaving desktop restores normal activity phrase");
        Check(CuaWorkingProbe.WorkingActivity(false, agent) == OpenCodeWorkingActivity.DesktopControl, "live CUA subagent refines timeline");
        Check(CuaWorkingProbe.WorkingActivity(false, new() { ToolName = "cua.click", Status = OpenCodeToolRowStatus.Completed })
            == OpenCodeWorkingActivity.General, "completed CUA call never leaves desktop working phrase active");
        var script = OpenCodeToolRowPresentation.Build(Tool("execute", "running", new { code = "await tools.cua.click({})" }, null,
            new { toolCalls = new[] { new { tool = "tools.cua.click", status = "running", input = new { } } } }));
        Check(CuaWorkingProbe.WorkingActivity(false, script) == OpenCodeWorkingActivity.DesktopControl, "live Code Mode CUA inner call refines timeline");
    }
}
