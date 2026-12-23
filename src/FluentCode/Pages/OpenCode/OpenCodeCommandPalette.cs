using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace FluentCode.Pages.OpenCode;

/// <summary>Pure command data. Invocation is supplied by the page, never by the ranking engine.</summary>
internal sealed record OpenCodeCommandPaletteItem(
    string Id, string Title, string Category, string Glyph, IReadOnlyList<string> Keywords, Func<Task> Invoke,
    string? Shortcut = null, string? Detail = null);

/// <summary>Display capabilities captured on the UI thread; handlers recheck their own authority on invocation.</summary>
internal sealed record OpenCodeCommandPaletteContext
{
    internal bool SourceReady { get; init; }
    internal bool Session { get; init; }
    internal bool Root { get; init; }
    internal bool Pinned { get; init; }
    internal bool Archived { get; init; }
    internal bool ManageRoot { get; init; }
    internal bool Fork { get; init; }
    internal bool HasUserMessages { get; init; }
    internal bool Stop { get; init; }
    internal bool Composer { get; init; }
    internal bool ChooseModel { get; init; }
    internal bool ChooseAgent { get; init; }
    internal bool ChooseVariant { get; init; }
    internal bool Shell { get; init; }
    internal bool ShellActive { get; init; }
    internal bool Attach { get; init; }
    internal bool Sidebar { get; init; }
    internal bool SidebarOpen { get; init; }
    internal bool Insights { get; init; }
    internal bool Pty { get; init; }
    internal bool Browser { get; init; }
    internal bool Connection { get; init; }
    internal int TabCount { get; init; }
    internal int SessionTabCount { get; init; }
    internal bool ClosableTab { get; init; }
    internal string? SessionTitle { get; init; }
    internal string? ModelDetail { get; init; }
    internal string? AgentDetail { get; init; }
}

internal static class OpenCodeCommandPalette
{
    internal static IReadOnlyList<OpenCodeCommandPaletteItem> CreateCatalog(OpenCodeCommandPaletteContext c,
        IReadOnlyDictionary<string, Func<Task>> handlers)
    {
        var items = new List<OpenCodeCommandPaletteItem>();
        void Add(bool available, string id, string title, string category, string glyph, string aliases,
            string? shortcut = null, string? detail = null)
        {
            if (available && handlers.TryGetValue(id, out var invoke))
                items.Add(new(id, title, category, glyph, aliases.Split(' ', StringSplitOptions.RemoveEmptyEntries),
                    invoke, shortcut, detail));
        }
        Add(c.SourceReady, "session.new", "新建会话", "会话", "\uE710", "new create session 新建");
        Add(true, "session.home", "打开首页 / 聚焦首页搜索", "会话", "\uE80F", "home search sessions 首页 搜索", "Ctrl+K");
        Add(c.Session, "session.locate", "在首页定位当前会话", "会话", "\uE8A4", "locate home session 定位", detail: c.SessionTitle);
        Add(c.Session && c.Root && c.SourceReady, "session.pin", c.Pinned ? "取消固定当前会话" : "固定当前会话",
            "会话", c.Pinned ? "\uE77A" : "\uE718", "pin unpin 固定", detail: c.SessionTitle);
        Add(c.Session && c.Root && c.ManageRoot, "session.rename", "重命名当前会话", "会话", "\uE8AC",
            "rename title 重命名", "F2", c.SessionTitle);
        Add(c.Session && c.Root && c.Fork, "session.fork", "分叉当前会话（完整历史）", "会话", "\uE8A7", "fork history 分叉", detail: c.SessionTitle);
        Add(c.Session && c.Root && c.Fork && c.HasUserMessages, "session.fork-message", "从指定消息分叉…",
            "会话", "\uE8A7", "fork message 分叉 消息");
        Add(c.Session && c.Root && c.ManageRoot, "session.archive", c.Archived ? "取消归档当前会话" : "归档当前会话",
            "会话", "\uE7B8", "archive unarchive 归档", detail: c.SessionTitle);
        Add(c.Session, "session.copy-id", "复制当前会话 ID", "会话", "\uE8C8", "copy id 复制");
        Add(c.Session, "session.copy-link", "复制会话链接", "会话", "\uE71B", "copy link opencode 复制 链接");
        Add(c.Session && c.SourceReady, "session.export-markdown", "导出会话为 Markdown", "会话", "\uE74E", "export markdown md transcript 导出", detail: c.SessionTitle);
        Add(c.Session && c.SourceReady, "session.export-json", "导出会话为 JSON", "会话", "\uE74E", "export json transcript 导出", detail: c.SessionTitle);
        Add(c.Session && c.Root && c.ManageRoot, "session.delete", "删除当前会话…", "会话", "\uE74D", "delete remove 删除", detail: c.SessionTitle);
        Add(c.Session && c.Stop, "session.stop", "停止当前生成", "会话", "\uE71A", "stop interrupt busy 停止");
        Add(c.TabCount > 1, "tab.next", "切换到下一个标签", "标签", "\uE76C", "tab next 标签 下一个", "Ctrl+Tab");
        Add(c.TabCount > 1, "tab.previous", "切换到上一个标签", "标签", "\uE76B", "tab previous prev 标签 上一个", "Ctrl+Shift+Tab");
        Add(c.ClosableTab, "tab.close", "关闭当前标签", "标签", "\uE711", "tab close 关闭", "Ctrl+W");
        Add(c.Session && c.SessionTabCount > 1, "tab.close-others", "关闭其他标签", "标签", "\uE711", "tab close others 关闭 其他");
        Add(c.Composer, "composer.focus", "聚焦输入框", "输入与模型", "\uE70F", "composer input focus 输入");
        Add(c.Composer && c.ChooseModel, "composer.model", "切换模型…", "输入与模型", "\uE8F1", "model 模型", detail: c.ModelDetail);
        Add(c.Composer && c.ChooseVariant, "composer.variant", "切换推理强度 / 变体…", "输入与模型", "\uE945", "variant effort reasoning strength 推理 强度 变体");
        Add(c.Composer && c.ChooseAgent, "composer.agent", "切换智能体…", "输入与模型", "\uE77B", "agent 智能体", detail: c.AgentDetail);
        Add(c.Composer && c.Shell, "composer.shell", c.ShellActive ? "切换到普通输入模式" : "切换到终端输入模式",
            "输入与模型", "\uE756", "shell terminal normal ! 终端 普通", "!");
        Add(c.Composer && c.Attach, "composer.attach", "附加文件…", "输入与模型", "\uE723", "attach file attachment 附件 文件");
        Add(c.Session && c.Sidebar, "view.sidebar", c.SidebarOpen ? "隐藏右侧信息栏" : "显示右侧信息栏",
            "视图与工具", "\uE8A0", "sidebar overview right 信息栏 概况");
        Add(c.Session && c.Pty, "view.pty", "打开 / 切换持久终端", "视图与工具", "\uE756", "pty terminal 持久终端", "Ctrl+`");
        Add(c.Session && c.Browser, "view.browser", "打开 / 切换内置浏览器", "视图与工具", "\uE774", "browser web 浏览器");
        Add(c.Connection, "view.connection", "打开连接与 MCP 状态", "视图与工具", "\uE968", "connection mcp status 连接 状态");
        Add(c.Session && c.Insights, "view.insights", "打开上下文与用量面板", "视图与工具", "\uE9D9", "context usage tokens billion 上下文 用量");
        Add(c.SourceReady, "automation.open", "打开自动化工作台", "应用", "\uE823", "automation automations schedule 自动化 工作台");
        Add(c.SourceReady, "automation.create", "新建自动化", "应用", "\uE710", "automation create schedule 新建 自动化");
        Add(true, "app.settings", "打开设置", "应用", "\uE713", "settings preferences 设置", "Ctrl+,");
        Add(c.SourceReady, "app.refresh", "刷新会话列表", "应用", "\uE72C", "refresh reload sessions 刷新");
        return items;
    }

    internal static int CycleIndex(int count, int selectedIndex, int direction)
        => count <= 0 ? -1 : selectedIndex < 0 ? (direction < 0 ? count - 1 : 0)
            : ((selectedIndex + direction) % count + count) % count;

    internal static IReadOnlyList<OpenCodeCommandPaletteItem> FilterAndRank(
        IReadOnlyList<OpenCodeCommandPaletteItem> items, string? query)
    {
        ArgumentNullException.ThrowIfNull(items);
        var tokens = (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return items.Select((item, index) => (Item: item, Index: index, Score: Score(item, tokens)))
            .Where(row => row.Score >= 0)
            .OrderByDescending(row => row.Score)
            .ThenBy(row => CategoryOrder(row.Item.Category))
            .ThenBy(row => row.Index)
            .Select(row => row.Item).ToArray();
    }

    private static int CategoryOrder(string category) => category switch
    {
        "会话" => 0, "标签" => 1, "输入与模型" => 2, "视图与工具" => 3, "应用" => 4, _ => 5,
    };

    private static int Score(OpenCodeCommandPaletteItem item, string[] tokens)
    {
        var fields = new[] { item.Title, item.Category, item.Detail ?? "" }.Concat(item.Keywords).ToArray();
        var total = 0;
        foreach (var token in tokens)
        {
            var best = fields.Max(field => Match(field, token));
            if (best < 0) return -1;
            total += best;
        }
        return total;
    }

    private static int Match(string field, string token)
    {
        if (field.StartsWith(token, StringComparison.OrdinalIgnoreCase)) return 1000;
        for (var index = field.IndexOf(token, StringComparison.OrdinalIgnoreCase); index >= 0;
             index = field.IndexOf(token, index + 1, StringComparison.OrdinalIgnoreCase))
            if (!char.IsLetterOrDigit(field[index - 1])) return 700;
        if (field.Contains(token, StringComparison.OrdinalIgnoreCase)) return 400;
        var position = 0;
        var first = -1;
        foreach (var character in token)
        {
            var found = field.IndexOf(character.ToString(), position, StringComparison.OrdinalIgnoreCase);
            if (found < 0) return -1;
            if (first < 0) first = found;
            position = found + 1;
        }
        return Math.Max(1, 100 - (position - first - token.Length));
    }
}
