using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentCode.Services.OpenCode;

namespace FluentCode.Pages.OpenCode;

internal enum OpenCodeAutomationFilter { All, Active, Paused, Done }

/// <summary>Editable values only; history/state are never copied into a PATCH.</summary>
internal sealed record OpenCodeAutomationForm
{
    internal string Name { get; init; } = "";
    internal string Directory { get; init; } = "";
    internal string SessionId { get; init; } = "";
    internal string TriggerType { get; init; } = "every";
    internal string TriggerValue { get; init; } = "10 minutes";
    internal string TimeZone { get; init; } = "";
    internal string ActionType { get; init; } = "prompt";
    internal string ActionText { get; init; } = "";
    internal string TargetSessionId { get; init; } = "";
    internal string TargetSubagent { get; init; } = "";
    internal string TargetModel { get; init; } = "";
    internal string ArgsJson { get; init; } = "";
    internal string Timeout { get; init; } = "";
    internal string Expires { get; init; } = "";
    internal bool ResetState { get; init; }
}

/// <summary>Pure workbench presentation and form validation; requires no WinUI tree.</summary>
internal static class OpenCodeAutomationPresentation
{
    internal static string Trigger(OpenCodeAutomationTrigger trigger, string? timezone = null)
    {
        var label = trigger.Type switch
        {
            "at" => "一次性时间 · " + trigger.At,
            "every" => "每隔 " + Duration(trigger.Every),
            "cron" => "Cron 表达式 · " + trigger.Cron,
            "event" => "MCP 事件 · " + trigger.Server + " · " + trigger.Event,
            _ => trigger.Type,
        };
        var tz = Optional(trigger.Tz) ?? Optional(timezone);
        return label + (tz is null || tz is "UTC" or "Etc/UTC" ? "" : " · " + tz);
    }

    internal static string ActionType(string type) => type switch
    { "prompt" => "提示词", "code" => "Code Mode", "shell" => "Shell", _ => type };

    internal static string Action(OpenCodeAutomationAction action)
    {
        var target = new List<string>();
        if (Optional(action.TargetSessionId) is { } session) target.Add("目标会话 " + session);
        if (Optional(action.TargetSubagent) is { } agent) target.Add("子智能体 " + agent);
        if (Optional(action.TargetModel) is { } model) target.Add("模型 " + model);
        return ActionType(action.Type) + (action.Type == "code" ? " 脚本" : action.Type == "shell" ? " 命令" : "")
            + (target.Count == 0 ? "" : " · " + string.Join(" · ", target));
    }

    internal static string ActionText(OpenCodeAutomationAction action) => action.Type switch
    { "prompt" => action.Prompt ?? "", "code" => action.Code ?? "", "shell" => action.Command ?? "", _ => "" };

    internal static string Status(string? status) => status switch
    { "active" => "运行中", "paused" => "已暂停", "done" => "已完成", "running" => "正在执行", _ => status ?? "未知" };

    internal static string Outcome(string? outcome) => outcome switch
    {
        "fired" => "已执行", "late" => "延迟执行", "skipped" => "已跳过", "disabled" => "已禁用",
        "failed" => "执行失败", "expired" => "已过期", "running" => "正在执行", _ => outcome ?? "尚未运行",
    };

    internal static string Time(DateTimeOffset? value, DateTimeOffset? now = null, TimeZoneInfo? zone = null)
    {
        if (value is not { } at) return "—";
        var relative = RelativeTime(at, now);
        return relative + " · " + TimeZoneInfo.ConvertTime(at, zone ?? TimeZoneInfo.Local).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    }

    internal static string RelativeTime(DateTimeOffset? value, DateTimeOffset? now = null)
    {
        if (value is not { } at) return "—";
        var delta = at - (now ?? DateTimeOffset.UtcNow);
        var magnitude = delta.Duration();
        return magnitude.TotalSeconds < 60 ? (delta >= TimeSpan.Zero ? "即将" : "刚刚")
            : (magnitude.TotalDays >= 1 ? Math.Floor(magnitude.TotalDays) + " 天"
                : magnitude.TotalHours >= 1 ? Math.Floor(magnitude.TotalHours) + " 小时"
                : Math.Floor(magnitude.TotalMinutes) + " 分钟") + (delta >= TimeSpan.Zero ? "后" : "前");
    }

    internal static string TriggerShort(OpenCodeAutomationTrigger trigger) => trigger.Type switch
    {
        "at" => "一次性",
        "every" => "每 " + Duration(trigger.Every),
        "cron" => "Cron " + trigger.Cron,
        "event" => "MCP 事件",
        _ => trigger.Type,
    };

    internal static string CompactNextRun(OpenCodeAutomationInfo item, DateTimeOffset? now = null)
    {
        if (item.Running) return "执行中";
        if (item.Status == "paused") return "已暂停";
        if (item.Status == "done") return "已完成";
        if (item.Trigger.Type == "event") return "MCP 事件";
        if (item.NextDueAt is { } due) return RelativeTime(due, now);
        return TriggerShort(item.Trigger);
    }

    internal static string ShortDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return "";
        var trimmed = directory.Trim().TrimEnd('/', '\\');
        if (trimmed.Length == 0) return directory.Trim();
        var slash = trimmed.LastIndexOfAny(['/', '\\']);
        return slash >= 0 && slash + 1 < trimmed.Length ? trimmed[(slash + 1)..] : trimmed;
    }

    /// <summary>Sidebar projection: NEVER shows done automations. Default shows running+active; showAll adds paused.</summary>
    internal static IReadOnlyList<OpenCodeAutomationInfo> SidebarAutomations(IEnumerable<OpenCodeAutomationInfo> items, bool showAll)
        => items.Where(item => item.Status != "done" && (showAll || item.Running || item.Status == "active"))
            .OrderBy(item => item.Running ? 0 : item.Status == "active" ? 1 : 2)
            .ThenBy(item => item.NextDueAt ?? DateTimeOffset.MaxValue)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    internal static string SidebarCountLabel(IEnumerable<OpenCodeAutomationInfo> items, bool showAll)
    {
        var unfinished = items.Where(item => item.Status != "done").ToArray();
        var active = unfinished.Count(item => item.Running || item.Status == "active");
        return showAll ? $"{active} / {unfinished.Length}" : active.ToString(CultureInfo.InvariantCulture);
    }

    internal static int UnfinishedCount(IEnumerable<OpenCodeAutomationInfo> items)
        => items.Count(item => item.Status != "done");

    internal static string Duration(string? value)
    {
        if (value is null) return "—";
        return Regex.Replace(value, @"\b(milliseconds?|seconds?|minutes?|hours?|days?|weeks?)\b", match =>
            match.Value.ToLowerInvariant().TrimEnd('s') switch
            { "millisecond" => "毫秒", "second" => "秒", "minute" => "分钟", "hour" => "小时", "day" => "天", "week" => "周", _ => match.Value },
            RegexOptions.IgnoreCase);
    }

    internal static bool Matches(OpenCodeAutomationInfo item, OpenCodeAutomationFilter filter, string? query)
    {
        if (filter != OpenCodeAutomationFilter.All && item.Status != filter.ToString().ToLowerInvariant()) return false;
        return MatchesQuery(item, query);
    }

    internal static bool MatchesHome(OpenCodeAutomationInfo item, OpenCodeAutomationFilter filter, bool includeDone, string? query)
    {
        if (!includeDone && item.Status == "done") return false;
        var statusMatch = filter switch
        {
            OpenCodeAutomationFilter.Active => item.Running || item.Status == "active",
            OpenCodeAutomationFilter.Paused => item.Status == "paused" && !item.Running,
            OpenCodeAutomationFilter.Done => item.Status == "done",
            _ => true,
        };
        return statusMatch && MatchesQuery(item, query);
    }

    private static bool MatchesQuery(OpenCodeAutomationInfo item, string? query)
    {
        var text = string.Join("\n", item.Name, item.Id, item.Directory, Trigger(item.Trigger, item.Tz),
            Action(item.Action), ActionText(item.Action), item.SessionId, item.Action.TargetSessionId);
        return (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .All(token => text.Contains(token, StringComparison.OrdinalIgnoreCase));
    }

    internal static OpenCodeAutomationForm FromInfo(OpenCodeAutomationInfo item) => new()
    {
        Name = item.Name, Directory = item.Directory, SessionId = item.SessionId ?? "",
        TriggerType = item.Trigger.Type, TriggerValue = item.Trigger.At ?? item.Trigger.Every ?? item.Trigger.Cron ?? "",
        TimeZone = item.Trigger.Tz ?? item.Tz, ActionType = item.Action.Type, ActionText = ActionText(item.Action),
        TargetSessionId = item.Action.TargetSessionId ?? "", TargetSubagent = item.Action.TargetSubagent ?? "",
        TargetModel = item.Action.TargetModel ?? "", ArgsJson = item.Action.ArgsJson ?? "", Timeout = item.Timeout ?? "",
        Expires = item.Expires?.ToString("O", CultureInfo.InvariantCulture) ?? "",
    };

    internal static bool TryCreate(OpenCodeAutomationForm form, out OpenCodeAutomationCreateRequest? request, out string? error)
    {
        request = null;
        if (!Validate(form, null, out var trigger, out var action, out error)) return false;
        request = new() { Name = form.Name.Trim(), Directory = Optional(form.Directory), SessionId = Optional(form.SessionId),
            Trigger = trigger!, Action = action!, Timeout = Optional(form.Timeout), Expires = Optional(form.Expires) };
        return true;
    }

    internal static bool TryUpdate(OpenCodeAutomationForm form, OpenCodeAutomationInfo original,
        out OpenCodeAutomationUpdateRequest? request, out string? error)
    {
        request = null;
        if (!Validate(form, original, out var trigger, out var action, out error)) return false;
        var expires = Optional(form.Expires);
        var timeout = Optional(form.Timeout);
        var sameExpires = expires is not null && DateTimeOffset.TryParse(expires, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var time) && time == original.Expires;
        request = new()
        {
            Name = form.Name.Trim() == original.Name ? null : form.Name.Trim(),
            Trigger = trigger == original.Trigger ? null : trigger,
            Action = SameAction(action!, original.Action) ? null : action,
            Expires = sameExpires ? null : expires, ClearExpires = expires is null && original.Expires is not null,
            Timeout = timeout == original.Timeout ? null : timeout, ClearTimeout = timeout is null && original.Timeout is not null,
            ResetState = form.ResetState,
        };
        return true;
    }

    private static bool SameAction(OpenCodeAutomationAction a, OpenCodeAutomationAction b)
        => a.Type == b.Type && ActionText(a) == ActionText(b) && a.TargetSessionId == b.TargetSessionId
        && a.TargetSubagent == b.TargetSubagent && a.TargetModel == b.TargetModel && SameJson(a.ArgsJson, b.ArgsJson);

    private static bool SameJson(string? a, string? b)
        => a == b || a is not null && b is not null && JsonElement.DeepEquals(
            JsonSerializer.Deserialize<JsonElement>(a), JsonSerializer.Deserialize<JsonElement>(b));

    private static bool Validate(OpenCodeAutomationForm form, OpenCodeAutomationInfo? original,
        out OpenCodeAutomationTrigger? trigger, out OpenCodeAutomationAction? action, out string? error)
    {
        trigger = null; action = null; error = null;
        if (string.IsNullOrWhiteSpace(form.Name)) { error = "请输入自动化名称。"; return false; }
        var value = form.TriggerValue.Trim();
        if (form.TriggerType == "event")
        {
            if (original?.Trigger.Type != "event") { error = "MCP 事件自动化只能由 MCP 注册，不能通过 HTTP 新建。"; return false; }
            trigger = original.Trigger; // Event registration is read-only, including its args and timezone.
        }
        else
        {
            if (form.TriggerType is not ("at" or "every" or "cron")) { error = "请选择有效触发方式。"; return false; }
            if (value.Length == 0) { error = "请输入触发时间、固定间隔或 Cron 表达式。"; return false; }
            if (form.TriggerType == "every" && !ValidDuration(value)) { error = "固定间隔无效，请输入正数时长，例如 10 minutes 或 1h。"; return false; }
            if (form.TriggerType == "at" && !ValidTime(value)) { error = "一次性时间无效，请输入日期时间或 in 10 minutes。"; return false; }
            if (form.TriggerType == "cron" && !ValidCron(value)) { error = "Cron 表达式无效，需要 5 个字段（分 时 日 月 星期）。"; return false; }
            var tz = Optional(form.TimeZone);
            // Existing top-level tz is the effective default; do not add it to an unchanged trigger.
            if (original is not null && tz == (original.Trigger.Tz ?? original.Tz)) tz = original.Trigger.Tz;
            trigger = new() { Type = form.TriggerType, At = form.TriggerType == "at" ? value : null,
                Every = form.TriggerType == "every" ? value : null, Cron = form.TriggerType == "cron" ? value : null, Tz = tz };
        }
        if (string.IsNullOrWhiteSpace(form.ActionText)) { error = "请输入提示词、Code Mode 脚本或 Shell 命令。"; return false; }
        if (form.ActionType is not ("prompt" or "code" or "shell")) { error = "请选择有效动作类型。"; return false; }
        var session = Optional(form.TargetSessionId);
        var agent = Optional(form.TargetSubagent);
        var model = Optional(form.TargetModel);
        if (form.ActionType == "prompt" && (session is null && agent is null || session is not null && (agent is not null || model is not null)))
        { error = "提示词需要目标会话，或子智能体（可选模型）；目标会话不能同时指定子智能体或模型。"; return false; }
        var args = form.ActionType == "code" ? Optional(form.ArgsJson) : null;
        try { if (args is not null) using (JsonDocument.Parse(args)) { } }
        catch (JsonException) { error = "args 必须是有效 JSON。"; return false; }
        if (Optional(form.Timeout) is { } timeout && !ValidDuration(timeout)) { error = "超时无效，请输入正数时长，例如 10 minutes。"; return false; }
        if (Optional(form.Expires) is { } expires && !ValidTime(expires)) { error = "过期时间无效，请输入日期时间或 in 8 hours。"; return false; }
        action = new() { Type = form.ActionType, Prompt = form.ActionType == "prompt" ? form.ActionText : null,
            TargetSessionId = form.ActionType == "prompt" ? session : null,
            TargetSubagent = form.ActionType == "prompt" ? agent : null, TargetModel = form.ActionType == "prompt" ? model : null,
            Code = form.ActionType == "code" ? form.ActionText : null, ArgsJson = args,
            Command = form.ActionType == "shell" ? form.ActionText : null };
        return true;
    }

    private static bool ValidDuration(string value) => Regex.IsMatch(value,
        @"^(?=.*[1-9])(?:\d+(?:\.\d+)?\s*(?:ms|s|m|h|d|w|milliseconds?|seconds?|minutes?|hours?|days?|weeks?)\s*)+$",
        RegexOptions.IgnoreCase);

    private static bool ValidTime(string value) => DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
        DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal, out _)
        || value.StartsWith("in ", StringComparison.OrdinalIgnoreCase) && ValidDuration(value[3..])
        || Regex.IsMatch(value, @"^(today|tomorrow|next (monday|tuesday|wednesday|thursday|friday|saturday|sunday))(\s+at\s+\d{1,2}(:\d{2})?\s*(am|pm)?)?$", RegexOptions.IgnoreCase);

    private static bool ValidCron(string value)
    {
        var fields = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 5) return false;
        var max = new[] { 59, 23, 31, 12, 7 };
        var min = new[] { 0, 0, 1, 1, 0 };
        for (var i = 0; i < fields.Length; i++)
            foreach (var part in fields[i].Split(','))
            {
                var step = part.Split('/');
                if (step.Length > 2 || step.Length == 2 && (!int.TryParse(step[1], out var n) || n <= 0)) return false;
                if (step[0] == "*") continue;
                var range = step[0].Split('-');
                if (range.Length > 2 || range.Any(token => !CronValue(token, i, min[i], max[i]))) return false;
                if (range.Length == 2 && int.TryParse(range[0], out var lo) && int.TryParse(range[1], out var hi) && lo > hi) return false;
            }
        return true;
    }

    private static bool CronValue(string token, int field, int min, int max) => int.TryParse(token, out var n) ? n >= min && n <= max
        : field == 3 && new[] { "JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JUL", "AUG", "SEP", "OCT", "NOV", "DEC" }.Contains(token.ToUpperInvariant())
        || field == 4 && new[] { "SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT" }.Contains(token.ToUpperInvariant());

    internal static string Failure(Exception error) => error switch
    {
        OpenCodeApiException { StatusCode: 400 } => "HTTP 400：服务端拒绝了这些参数，请检查触发时间、时区和动作。",
        OpenCodeApiException { StatusCode: 403 } => "HTTP 403：服务端未启用自动化，或当前连接没有访问权限。",
        OpenCodeApiException { StatusCode: 404 } => "HTTP 404：服务端不支持自动化，或该自动化已被删除。",
        OpenCodeTransportException or OpenCodeTimeoutException or OperationCanceledException
            => "操作结果未知（OutcomeUnknown），请刷新核实，勿重复提交。",
        OpenCodeApiException api => $"HTTP {api.StatusCode}：自动化操作未完成，请检查连接。",
        _ => "自动化操作未完成，请检查连接后刷新。",
    };

    private static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
