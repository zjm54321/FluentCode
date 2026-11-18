using System;
using System.Collections.Generic;
using FluentCode.Services.OpenCode;

namespace FluentCode.Pages.OpenCode;

/// <summary>Undo/redo availability for one transcript message, read when its menu opens.</summary>
/// <param name="UndoVisible">This message is the one TUI <c>/undo</c> would target (latest user message).</param>
/// <param name="UndoEnabled">Session idle, composer empty and no other native action pending.</param>
/// <param name="UndoHint">Short reason appended to the disabled item's label.</param>
/// <param name="RedoVisible">A revert is staged in this session (TUI <c>/redo</c>).</param>
internal sealed record OpenCodeRollbackMenuState(bool UndoVisible, bool UndoEnabled, string? UndoHint,
    bool RedoVisible, bool RedoEnabled);

/// <summary>Page facts the transcript needs; null means no rollback host (child/read-only windows).</summary>
internal sealed record OpenCodeRollbackContext(bool Busy, bool ComposerEmpty, bool ActionPending, bool RevertStaged);

/// <summary>Pure menu policy (no WinUI) so the session-return runner can prove it.</summary>
internal static class OpenCodeMessageRollbackPolicy
{
    /// <summary>
    /// The server stages a revert at the latest user message before the current boundary (TUI /undo). The
    /// transcript is already cut at that boundary, so only the LAST user-type row may offer 撤回. When that row
    /// is not a regular bubble (internal initiator / notice), no bubble offers it, avoiding a mismatched target.
    /// </summary>
    internal static bool IsUndoTarget(IReadOnlyList<(string Key, string? Type)> chronological, string key)
    {
        for (var i = chronological.Count - 1; i >= 0; i--)
            if (string.Equals(chronological[i].Type, "user", StringComparison.Ordinal))
                return string.Equals(chronological[i].Key, key, StringComparison.Ordinal);
        return false;
    }

    /// <summary>
    /// A message the user sent himself: the only kind 撤回 may point at (TUI: a user message). A row the app
    /// or a plugin sent in his name (the 转入后台 notice, an internal initiator) is drawn as a notice, never as his
    /// bubble, and is never a target. The same test decides which bubbles show 撤回 and which message /undo takes.
    /// </summary>
    internal static bool IsRegularUserMessage(OpenCodeMessage? message)
        => message is { Type: OpenCodeMessageTypes.User, Id.Length: > 0 } && !message.IsInternalInitiator
            && !OpenCodeManualBackgroundIndex.TryReadNotice(message, out _);

    /// <summary>What /undo takes: the newest regular user message of the history shown (already cut at the staged
    /// boundary, so a second /undo steps one further back). Null when the loaded rows hold none.</summary>
    internal static OpenCodeMessage? LatestRegularUserMessage(IReadOnlyList<OpenCodeMessage> shown)
    {
        for (var i = shown.Count - 1; i >= 0; i--)
            if (IsRegularUserMessage(shown[i])) return shown[i];
        return null;
    }

    internal static OpenCodeRollbackMenuState? Evaluate(OpenCodeRollbackContext? context, bool isUndoTarget)
    {
        if (context is null) return null;
        string? hint = context.Busy ? "运行中不可用" : context.ActionPending ? "另一操作进行中"
            : !context.ComposerEmpty ? "需先清空输入框" : null;
        return new(isUndoTarget, isUndoTarget && hint is null, hint,
            context.RevertStaged, context.RevertStaged && !context.Busy && !context.ActionPending);
    }
}

/// <summary>
/// Every sentence 撤回 / 恢复 shows, in one class. This half has no dependency on the coordinator; the notices for
/// an act that did not happen are in OpenCodeRollbackCopy.Notices.cs.
/// </summary>
internal static partial class OpenCodeRollbackCopy
{
    internal const string DoneUndoWithText = "已撤回，文字已放回输入框";
    internal const string DoneUndo = "已撤回";
    internal const string DoneRedo = "已恢复";
    /// <summary>Title of the notice that shows the text when it could not be written into the input box.</summary>
    internal const string TextNotRestored = "已撤回，文字没有放回输入框";
    internal const string AttachmentsTitle = "已撤回";
    internal const string AttachmentsBody = "附件没有放回输入框，需要重新添加。";

    internal static readonly (string Title, string Body) NothingToUndo = ("没有撤回", "这个会话里没有可以撤回的消息。");
    internal static readonly (string Title, string Body) OlderUnreadable = ("没有撤回", "没能读到更早的消息，请再试一次。");
    internal static readonly (string Title, string Body) HistoryNotLoaded = ("没有撤回", "消息还没有读完，请稍后再试。");
    internal static readonly (string Title, string Body) NothingStaged = ("没有恢复", "当前没有已撤回的消息。");
    internal static readonly (string Title, string Body) RedoWhileRunning = ("没有恢复", "会话正在运行。先停止运行，再恢复。");
}
