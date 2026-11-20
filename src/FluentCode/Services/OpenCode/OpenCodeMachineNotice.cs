using System;
using System.Text.Json;

namespace FluentCode.Services.OpenCode;

internal enum OpenCodeMachineNoticeKind
{
    PlanModeReminder,
    GoalContinuation,
}

/// <summary>Pure recognition of the built-in server plugins' persisted reminders; human input is never a notice.</summary>
internal sealed record OpenCodeMachineNotice(OpenCodeMachineNoticeKind Kind, string Text)
{
    // opencode.plan (core 2.2.5) supplies no metadata. Only the directory line varies in its exact enter template.
    private const string PlanEnterPrefix = "<system-reminder>\n"
        + "You are in Plan mode. Discuss the plan with the user directly in the conversation. Do not create or update plan files unless the user explicitly asks you to; when they do, write them only in:\n";
    private const string PlanEnterSuffix = "\n\nDo not modify any other files or ask a subagent to do so.\n\n"
        + "You remain in Plan mode until the user switches agents. If the user asks you to implement changes, do not do so. Tell them they need to switch agents.\n</system-reminder>";
    private const string PlanLeave = "<system-reminder>\n"
        + "You are NO LONGER in Plan mode. The previous Plan restrictions no longer apply. Any Plan mode instructions from earlier in this conversation are no longer active.\n</system-reminder>";

    internal static bool TryRead(OpenCodeMessage? message, out OpenCodeMachineNotice notice)
    {
        notice = null!;
        if (message?.Type is not (OpenCodeMessageTypes.Synthetic or OpenCodeMessageTypes.System)
            || message.Text is not { Length: > 0 } text) return false;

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

        if (!IsPlanReminder(text)) return false;
        notice = new(OpenCodeMachineNoticeKind.PlanModeReminder, text);
        return true;
    }

    private static bool IsPlanReminder(string text)
    {
        if (text == PlanLeave) return true;
        if (text.Length <= PlanEnterPrefix.Length + PlanEnterSuffix.Length
            || !text.StartsWith(PlanEnterPrefix, StringComparison.Ordinal)
            || !text.EndsWith(PlanEnterSuffix, StringComparison.Ordinal)) return false;

        var directory = text.Substring(PlanEnterPrefix.Length, text.Length - PlanEnterPrefix.Length - PlanEnterSuffix.Length);
        return !string.IsNullOrWhiteSpace(directory) && !directory.Contains('\r') && !directory.Contains('\n');
    }
}
