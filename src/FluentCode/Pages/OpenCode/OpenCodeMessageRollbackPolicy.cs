using System;
using System.Collections.Generic;
using FluentCode.Services.OpenCode;

namespace FluentCode.Pages.OpenCode;

/// <summary>撤回 / 恢复 for one transcript message, read when its menu opens.</summary>
/// <param name="UndoVisible">This bubble is a message the user sent himself: 撤回 goes back to it.</param>
/// <param name="UndoEnabled">No other native action is under way. A running session and text in the input box do not disable it.</param>
/// <param name="UndoLabel">Says so when choosing it stops the run first.</param>
/// <param name="UndoHint">Short reason shown with a disabled item.</param>
/// <param name="RedoVisible">A revert is staged in this session (TUI <c>/redo</c>).</param>
internal sealed record OpenCodeRollbackMenuState(bool UndoVisible, bool UndoEnabled, string UndoLabel, string UndoTooltip,
    string? UndoHint, bool RedoVisible, bool RedoEnabled, string? RedoHint);

/// <summary>Page facts the transcript needs; null means no rollback host (child/read-only windows).</summary>
/// <param name="Running">The session runs, or a send of this page is under way.</param>
internal sealed record OpenCodeRollbackContext(bool Running, bool ActionPending, bool RevertStaged);

/// <summary>What a message menu asks the page to do. <paramref name="MessageId"/> is the bubble for 撤回; null for 恢复.</summary>
internal readonly record struct OpenCodeRollbackRequest(bool Undo, string? MessageId);

/// <summary>Pure menu policy (no WinUI) so the session-return runner can prove it.</summary>
internal static class OpenCodeMessageRollbackPolicy
{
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

    /// <summary>
    /// Every bubble of a message the user sent himself offers 撤回, whatever is in the input box and whether or not the
    /// session runs (then the label says the run is stopped first). The transcript is already cut at a staged
    /// boundary, so every such bubble on screen is before it: choosing one moves the stage further back. 恢复 is
    /// offered on every message while a revert is staged; it never stops a run, so a running session disables it.
    /// </summary>
    internal static OpenCodeRollbackMenuState? Evaluate(OpenCodeRollbackContext? context, bool isUserBubble)
    {
        if (context is null) return null;
        string? pending = context.ActionPending ? OpenCodeRollbackCopy.MenuActionPending : null;
        return new(isUserBubble, isUserBubble && pending is null,
            context.Running ? OpenCodeRollbackCopy.MenuUndoRunning : OpenCodeRollbackCopy.MenuUndo,
            context.Running ? OpenCodeRollbackCopy.MenuUndoRunningTooltip : OpenCodeRollbackCopy.MenuUndoTooltip, pending,
            context.RevertStaged, context.RevertStaged && !context.Running && pending is null,
            context.Running ? OpenCodeRollbackCopy.MenuRedoRunning : pending);
    }
}

/// <summary>
/// Every sentence 撤回 / 恢复 shows, in one class. This half has no dependency on the coordinator; the notices for
/// an act that did not happen are in OpenCodeRollbackCopy.Notices.cs.
/// </summary>
internal static partial class OpenCodeRollbackCopy
{
    internal const string MenuUndo = "撤回这条及之后";
    internal const string MenuUndoTooltip = "这条消息和它之后的内容都会撤回，AI 改动的文件会改回去（/undo）";
    internal const string MenuUndoRunning = "停止运行并撤回";
    internal const string MenuUndoRunningTooltip = "先停止当前运行，再撤回这条消息和它之后的内容，AI 改动的文件会改回去（/undo）";
    internal const string MenuRedo = "恢复已撤回的内容";
    internal const string MenuRedoTooltip = "已撤回的消息全部回到会话里，改回的文件也恢复（/redo）";
    internal const string MenuRedoRunning = "先停止运行";
    internal const string MenuActionPending = "另一操作进行中";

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
