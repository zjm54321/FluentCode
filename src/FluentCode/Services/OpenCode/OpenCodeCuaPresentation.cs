using System;
using System.Collections.Generic;
using System.Text.Json;

namespace FluentCode.Services.OpenCode;

/// <summary>CUA 的人类可读名称；只转换摘要，原始工具名与参数保持不变。</summary>
internal static class OpenCodeCuaPresentation
{
    internal sealed record Method(string Name, string Glyph, string Keys);

    internal static readonly IReadOnlyDictionary<string, Method> Methods = new Dictionary<string, Method>(StringComparer.OrdinalIgnoreCase)
    {
        ["getCapabilities"] = new("查看操控能力", "\uE7F4", ""),
        ["listApps"] = new("列出应用", "\uE7F4", ""),
        ["findApps"] = new("搜索应用", "\uE7F4", "query"),
        ["getApp"] = new("查看应用信息", "\uE7F4", "appName name selector"),
        ["launchApp"] = new("启动应用", "\uE7F4", "appName name selector"),
        ["activate"] = new("激活窗口", "\uE7F4", "windowId appHandle"),
        ["show"] = new("显示窗口", "\uE7F4", "windowId appHandle"),
        ["listWindows"] = new("列出窗口", "\uE7F4", "appName appHandle"),
        ["getState"] = new("读取界面状态", "\uE7F4", "windowId appHandle"),
        ["listActions"] = new("查看可用操作", "\uE7F4", "elementId windowId appHandle"),
        ["getActionSchema"] = new("查看操作说明", "\uE7F4", "action elementId"),
        ["performAction"] = new("执行界面操作", "\uE8B0", "action elementId windowId"),
        ["invoke"] = new("触发控件", "\uE8B0", "elementId windowId"),
        ["mouseMove"] = new("移动指针", "\uE8B0", "x y windowId"),
        ["toggleMouse"] = new("按下/释放鼠标", "\uE8B0", "button down windowId"),
        ["click"] = new("点击", "\uE8B0", "elementId button x y windowId"),
        ["drag"] = new("拖动", "\uE8B0", "elementId from to windowId"),
        ["scroll"] = new("滚动", "\uE8B0", "direction amount deltaX deltaY windowId"),
        ["setValue"] = new("设置控件值", "\uE765", "elementId value windowId"),
        ["selectText"] = new("选择文字", "\uE765", "elementId text windowId"),
        ["typeText"] = new("输入文字", "\uE765", "text windowId"),
        ["paste"] = new("粘贴", "\uE765", "text windowId"),
        ["pressKey"] = new("按键", "\uE765", "key windowId"),
        ["sendKeyEvent"] = new("发送键盘事件", "\uE765", "key eventType windowId"),
        ["screenshot"] = new("截取目标窗口", "\uE722", "windowId appHandle"),
    };

    internal static Method? Find(string? toolName)
    {
        var name = toolName?.Trim();
        if (name is null) return null;
        if (name.StartsWith("tools.", StringComparison.OrdinalIgnoreCase)) name = name[6..];
        if (name.StartsWith("cua.", StringComparison.OrdinalIgnoreCase) || name.StartsWith("cua_", StringComparison.OrdinalIgnoreCase))
            return Methods.TryGetValue(name[4..], out var method) ? method : null;
        return null;
    }

    internal static string DisplayIdentity(string name)
        => string.Equals(name.Trim(), "cua", StringComparison.OrdinalIgnoreCase) ? "桌面操控" : name;

    internal static string Arguments(string? toolName, JsonElement? input)
    {
        if (Find(toolName) is not { } method || input is not { ValueKind: JsonValueKind.Object } value) return "";
        var parts = new List<string>();
        foreach (var key in method.Keys.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (value.TryGetProperty(key, out var argument))
                parts.Add(ArgumentName(key) + "：" + Short(argument.ToString()));
        return string.Join(" · ", parts);
    }

    private static string ArgumentName(string key) => key switch
    {
        "query" => "搜索", "appName" or "name" => "应用", "selector" => "应用标识",
        "key" => "按键", "text" => "文字", "value" => "值", "windowId" => "窗口",
        "elementId" => "控件", "appHandle" => "应用标识", "action" => "操作",
        "button" => "鼠标键", "down" => "按下", "eventType" => "事件",
        "direction" => "方向", "amount" => "距离", "from" => "起点", "to" => "终点",
        _ => key,
    };

    private static string Short(string text)
    {
        var line = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        const int limit = 48;
        return line.Length <= limit ? line : line[..(char.IsHighSurrogate(line[limit - 1]) ? limit - 1 : limit)] + "…";
    }
}
