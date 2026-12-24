using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace FluentCode.Services.OpenCode;

internal enum OpenCodeMachineNoticeKind
{
    PlanModeReminder,
    GoalContinuation,
    PersistentReminder,
}

internal sealed record OpenCodePersistentBudget(long ClockMs, long? DeadlineMs, long? RenewedMs)
{
    private const long RollingWindowMs = 86_400_000;
    private const long MinuteMs = 60_000;
    internal bool IsActive => DeadlineMs is not null;

    internal double? ProgressFraction(long referenceMs)
    {
        if (DeadlineMs is not { } deadline) return null;
        var start = RenewedMs is { } renewed && renewed < deadline ? renewed : deadline - RollingWindowMs;
        return Math.Clamp((referenceMs - (double)start) / (deadline - (double)start), 0, 1);
    }

    internal long? RemainingMs(long referenceMs)
        => DeadlineMs is { } deadline ? Math.Max(0, deadline - referenceMs) : null;

    internal static string FormatDuration(long ms)
    {
        if (ms <= 0) return "已到期";
        var minutes = ms / MinuteMs;
        if (minutes == 0) return "< 1 分钟";
        return minutes < 60 ? $"{minutes} 分钟" : $"{minutes / 60} 小时 {minutes % 60} 分";
    }

    internal static string FormatLocalDeadline(long epochMs, DateTimeOffset referenceLocal)
    {
        var epoch = DateTimeOffset.FromUnixTimeMilliseconds(epochMs);
        var deadline = referenceLocal.Offset == TimeZoneInfo.Local.GetUtcOffset(referenceLocal)
            ? epoch.ToLocalTime() : epoch.ToOffset(referenceLocal.Offset);
        var days = (deadline.Date - referenceLocal.Date).Days;
        var time = deadline.ToString("HH:mm", CultureInfo.InvariantCulture);
        return days switch
        {
            0 => "今天 " + time,
            1 => "明天 " + time,
            _ => deadline.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture),
        };
    }

    internal static string FormatLocalTimestamp(long epochMs)
        => DateTimeOffset.FromUnixTimeMilliseconds(epochMs).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    internal string SummaryText(DateTimeOffset? referenceLocal = null)
    {
        if (DeadlineMs is not { } deadline) return "预算已结束";
        var now = referenceLocal ?? DateTimeOffset.Now;
        var remaining = Math.Max(0, deadline - now.ToUnixTimeMilliseconds());
        var duration = FormatDuration(remaining);
        return (remaining > 0 ? "剩 " + duration : duration) + " · 截止 " + FormatLocalDeadline(deadline, now);
    }

    internal static OpenCodePersistentBudget? FindLatest(IEnumerable<OpenCodeMessage> messages)
    {
        // Accepted history is already in server order. Do not skip the end of a budget.
        var ordered = messages as IReadOnlyList<OpenCodeMessage> ?? messages.ToArray();
        for (var i = ordered.Count - 1; i >= 0; i--)
            if (ordered[i] is { Type: OpenCodeMessageTypes.Synthetic } message
                && OpenCodeMachineNotice.TryRead(message, out var notice) && notice.Kind == OpenCodeMachineNoticeKind.PersistentReminder)
                return notice.PersistentBudget;
        return null;
    }
}

/// <summary>Pure recognition of the built-in server plugins' persisted reminders; human input is never a notice.</summary>
internal sealed record OpenCodeMachineNotice(OpenCodeMachineNoticeKind Kind, string Text, OpenCodePersistentBudget? PersistentBudget = null)
{
    private const string LegacyOpen = "<system-reminder>\n";
    private const string LegacyClose = "\n</system-reminder>";
    private const string PlanEnterPrefix = "You are in Plan mode. Discuss the plan with the user directly in the conversation. Do not create or update plan files unless the user explicitly asks you to; when they do, write them only in:\n";
    private const string PlanEnterSuffix = "\n\nDo not modify any other files or ask a subagent to do so.\n\n"
        + "You remain in Plan mode until the user switches agents. If the user asks you to implement changes, do not do so. Tell them they need to switch agents.";
    private const string PlanRestrictionsEnded = "NO LONGER in Plan mode. The previous Plan restrictions no longer apply. Any Plan mode instructions from earlier in this conversation are no longer active.";
    private const string LegacyPlanLeave = "You are " + PlanRestrictionsEnded;
    private const string CurrentPlanLeave = "You are no longer the Plan agent, so you are " + PlanRestrictionsEnded;

    internal static bool TryRead(OpenCodeMessage? message, out OpenCodeMachineNotice notice)
    {
        notice = null!;
        if (message?.Type is not (OpenCodeMessageTypes.Synthetic or OpenCodeMessageTypes.System)) return false;
        if (IsCurrentPlanReminder(message, out var plan))
        {
            notice = new(OpenCodeMachineNoticeKind.PlanModeReminder, plan);
            return true;
        }
        if (message.Metadata is { ValueKind: JsonValueKind.Object } marker && marker.TryGetProperty("notice", out var tag)
            && tag.ValueKind == JsonValueKind.String && tag.GetString() == "instructions") return false;
        if (message.Text is not { Length: > 0 } text) return false;

        // Core 2.6.7 Persistent mode injects hidden synthetic reminders identified by metadata["openai.persistent-reminder"].
        if (message.Type == OpenCodeMessageTypes.Synthetic
            && message.Metadata is { ValueKind: JsonValueKind.Object } persistentMeta
            && persistentMeta.TryGetProperty("openai.persistent-reminder", out var persistentReminder)
            && persistentReminder.ValueKind == JsonValueKind.Object)
        {
            notice = new(OpenCodeMachineNoticeKind.PersistentReminder, text, ReadPersistentBudget(persistentReminder));
            return true;
        }

        // Goal kickoff shares the source/goalID but has a description (or is an attachment-bearing user prompt).
        // Continuations and /goal resume have no description; their metadata, not their wording, identifies them.
        if (message.Description is null && message.Metadata is { ValueKind: JsonValueKind.Object } metadata
            && metadata.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.String
            && source.GetString() == "goal"
            && metadata.TryGetProperty("goalID", out var goalId) && goalId.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(goalId.GetString()))
        {
            notice = new(OpenCodeMachineNoticeKind.GoalContinuation, text);
            return true;
        }

        // Core 2.2.5 uses the wrapped template without instruction metadata.
        if (text.Length <= LegacyOpen.Length + LegacyClose.Length
            || !text.StartsWith(LegacyOpen, StringComparison.Ordinal) || !text.EndsWith(LegacyClose, StringComparison.Ordinal)
            || !IsPlanTemplate(text.AsSpan(LegacyOpen.Length, text.Length - LegacyOpen.Length - LegacyClose.Length), LegacyPlanLeave))
            return false;
        notice = new(OpenCodeMachineNoticeKind.PlanModeReminder, text);
        return true;
    }

    private static OpenCodePersistentBudget? ReadPersistentBudget(JsonElement reminder)
    {
        if (ReadEpochMs(reminder, "clock") is not { } clock) return null;
        if (!reminder.TryGetProperty("budget", out var budget)) return new(clock, null, null);
        // Keep recognizing reminders with an unknown budget shape, without treating them as an explicit end.
        if (budget.ValueKind != JsonValueKind.Object || ReadEpochMs(budget, "deadline") is not { } deadline) return null;
        return new(clock, deadline, ReadEpochMs(budget, "renewed"));
    }

    private static long? ReadEpochMs(JsonElement parent, string key)
    {
        if (!parent.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.Number
            || !value.TryGetDouble(out var number) || !double.IsFinite(number)
            || number < -62_135_596_800_000 || number > 253_402_300_799_999) // DateTimeOffset Unix milliseconds range
            return null;
        return value.TryGetInt64(out var integer) ? integer : (long)number;
    }

    // Core 2.4.4 writes agent instruction updates as system messages. A mixed update stays in the safe,
    // generic instruction UI; recognizing the Plan text must not reclassify arbitrary instruction prose.
    internal static bool IsCurrentPlanReminder(OpenCodeMessage message, out string text)
    {
        text = string.Empty;
        if (message.Type != OpenCodeMessageTypes.System
            || message.Metadata is not { ValueKind: JsonValueKind.Object } metadata
            || !metadata.TryGetProperty("notice", out var notice) || notice.ValueKind != JsonValueKind.String || notice.GetString() != "instructions"
            || !metadata.TryGetProperty("instructionSources", out var sources) || sources.ValueKind != JsonValueKind.Array
            || sources.GetArrayLength() != 1 || sources[0].ValueKind != JsonValueKind.String || sources[0].GetString() != "core/agent"
            || (message.InstructionBody ?? message.Text) is not { } body
            || !IsPlanTemplate(body.AsSpan(), CurrentPlanLeave))
            return false;
        text = body;
        return true;
    }

    private static bool IsPlanTemplate(ReadOnlySpan<char> text, string leave)
    {
        if (text.SequenceEqual(leave)) return true;
        if (text.Length <= PlanEnterPrefix.Length + PlanEnterSuffix.Length
            || !text.StartsWith(PlanEnterPrefix, StringComparison.Ordinal)
            || !text.EndsWith(PlanEnterSuffix, StringComparison.Ordinal)) return false;

        var directory = text[PlanEnterPrefix.Length..^PlanEnterSuffix.Length];
        return !directory.IsWhiteSpace() && !directory.Contains('\r') && !directory.Contains('\n');
    }
}
