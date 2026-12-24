using System;
using System.Text.Json;

namespace FluentCode.Services.OpenCode;

internal enum OpenCodeMachineNoticeKind
{
    PlanModeReminder,
    GoalContinuation,
    PersistentReminder,
}

/// <summary>Pure recognition of the built-in server plugins' persisted reminders; human input is never a notice.</summary>
internal sealed record OpenCodeMachineNotice(OpenCodeMachineNoticeKind Kind, string Text)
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
            notice = new(OpenCodeMachineNoticeKind.PersistentReminder, text);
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
