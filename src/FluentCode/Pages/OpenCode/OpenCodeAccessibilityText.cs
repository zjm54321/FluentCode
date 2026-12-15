using System;
using System.Globalization;
using System.Text;

namespace FluentCode.Pages.OpenCode;

/// <summary>Pure UI Automation text projections; never change displayed content or operation state.</summary>
internal static class OpenCodeAccessibilityText
{
    internal const int SummaryLength = 80;
    private const int SummaryScanLimit = 4096;

    internal static string FormatWindowTitle(string? sessionTitle, string? workspaceDirectory)
    {
        if (string.IsNullOrWhiteSpace(sessionTitle)) return "FluentCode";
        var title = sessionTitle.Trim();
        var workspace = WorkspaceName(workspaceDirectory);
        return "FluentCode — " + title
            + (workspace.Length == 0 || string.Equals(title, workspace, StringComparison.OrdinalIgnoreCase)
                ? string.Empty : " · " + workspace);
    }

    internal static string WorkspaceName(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return string.Empty;
        var path = directory.Trim().TrimEnd('/', '\\');
        // A filesystem root has no project/directory name.
        if (path.Length == 0 || (path.Length == 2 && char.IsLetter(path[0]) && path[1] == ':')) return string.Empty;
        var separator = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
        return path[(separator + 1)..];
    }

    internal static string MetadataName(string label, string? value)
        => label + "：" + (string.IsNullOrWhiteSpace(value) ? "未提供" : value);

    // Escape the escape marker too, so distinct message keys cannot collide after sanitization.
    internal static string MessageAutomationId(string prefix, string key)
    {
        var id = new StringBuilder(prefix).Append('_');
        foreach (var c in key)
        {
            if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-')
                id.Append(c);
            else if (c == '_') id.Append("__");
            else id.Append('_').Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
        }
        return id.ToString();
    }

    internal static string Summary(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "无文本内容";
        var result = new StringBuilder(SummaryLength + 1);
        var space = false;
        var i = 0;
        for (; i < text.Length && i < SummaryScanLimit && result.Length <= SummaryLength; i++)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                space = result.Length > 0;
                continue;
            }
            if (space) result.Append(' ');
            space = false;
            result.Append(c);
        }
        if (result.Length == 0) return "无文本内容";
        if (result.Length > SummaryLength || i < text.Length)
        {
            result.Length = Math.Min(result.Length, SummaryLength - 1);
            if (result.Length > 0 && char.IsHighSurrogate(result[^1])) result.Length--;
            result.Append('…');
        }
        return result.ToString();
    }

    internal static string MessageName(bool assistant, string? text)
        => (assistant ? "助手消息：" : "用户消息：") + Summary(text);

    internal static string ExpansionStatus(bool expanded) => expanded ? "已展开" : "已折叠";

    internal static string UserToggleName(string? text, bool expanded)
        => (expanded ? "收起用户消息：" : "展开用户消息：") + Summary(text);

    internal static string AssistantStatus(bool completed, bool hasError, bool retrying, bool streaming)
        => hasError ? "出错" : retrying ? "服务端记录了重试" : completed ? "已完成"
            : streaming ? "正在生成回复" : "状态未提供";

    internal static string SendProgressStatus(bool sending, bool working, bool showProgress)
        => sending ? "正在发送消息" : working ? "正在生成回复"
            : showProgress ? "正在发送或生成回复" : "空闲";
}
