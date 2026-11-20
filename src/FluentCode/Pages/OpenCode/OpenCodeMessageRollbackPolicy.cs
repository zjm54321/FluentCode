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
    /// What /undo takes: the newest row of the history shown that the conversation view draws as the user's own
    /// bubble (the history is already cut at a staged boundary, so a second /undo steps one further back). Null when
    /// the loaded rows hold none. <paramref name="isUserBubble"/> is the view's own decision
    /// (<c>OpenCodeConversationView.IsUserBubble</c>): there is no second list of "machine rows" here, so a row the
    /// view draws as a notice or a chip can never be a target, whatever its type.
    /// </summary>
    internal static OpenCodeMessage? LatestRegularUserMessage(IReadOnlyList<OpenCodeMessage> shown, Func<OpenCodeMessage, bool> isUserBubble)
    {
        ArgumentNullException.ThrowIfNull(isUserBubble);
        for (var i = shown.Count - 1; i >= 0; i--)
            if (shown[i] is { Id.Length: > 0 } message && isUserBubble(message)) return message;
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

/// <summary>One file the staged revert changed back. <paramref name="Change"/> says what was done to it.</summary>
internal sealed record OpenCodeRevertBarFile(string Change, string Path, string Counts);

/// <summary>
/// What the staged-revert bar shows, at the cut of the conversation. Pure (no WinUI), so a runner can prove every
/// sentence. <paramref name="FilesLabel"/> is the part that opens the list in place; null when no file was changed
/// back or the file list is not known. Nothing here ever says that files were changed back unless the server's
/// own list names them.
/// </summary>
internal sealed record OpenCodeRevertBarModel(string Summary, string? FilesLabel, IReadOnlyList<OpenCodeRevertBarFile> Files,
    int FilesNotListed, string Note, bool CanRestore, string? RestoreHint)
{
    /// <summary>The whole bar as one sentence for a screen reader.</summary>
    internal string AccessibleName => Summary + (FilesLabel is null ? "" : "，" + FilesLabel) + "。" + Note;
}

internal static class OpenCodeRevertBarPresentation
{
    /// <summary>Rows listed in place; a stage that changed more files names how many more there are.</summary>
    internal const int MaxFiles = 100;

    /// <param name="withdrawnUserMessages">Messages the user sent himself, from the staged boundary on.</param>
    /// <param name="stage">The stage as the server reported it; null while that is not known for this boundary.</param>
    /// <param name="running">The session runs: 恢复 is refused until it is stopped.</param>
    internal static OpenCodeRevertBarModel Describe(int withdrawnUserMessages, SessionControlRevert? stage, bool running)
    {
        var summary = withdrawnUserMessages > 0 ? "已撤回 " + withdrawnUserMessages + " 条消息" : OpenCodeRollbackCopy.BarNoCount;
        // No snapshot (the directory is not a git work tree): the server restored nothing, and the bar says so.
        if (stage is { HasSnapshot: false }) summary += " · " + OpenCodeRollbackCopy.BarNoSnapshot;
        var files = new List<OpenCodeRevertBarFile>();
        if (stage is { HasSnapshot: true } && !stage.Files.IsDefaultOrEmpty)
            foreach (var file in stage.Files)
            {
                if (files.Count == MaxFiles) break;
                files.Add(new(file.Status switch
                {
                    "added" => OpenCodeRollbackCopy.BarFilePutBack,   // The undo brought back a file that had been deleted.
                    "deleted" => OpenCodeRollbackCopy.BarFileRemoved, // The undo removed a file that had been created.
                    _ => OpenCodeRollbackCopy.BarFileChangedBack,
                }, file.Path, "+" + file.Additions + " \u2212" + file.Deletions));
            }
        int changed = stage is { HasSnapshot: true } ? stage.FileCount : 0;
        return new(summary, changed > 0 ? "改回了 " + changed + " 个文件" : null, files, Math.Max(0, changed - files.Count),
            OpenCodeRollbackCopy.BarNote, !running, running ? OpenCodeRollbackCopy.MenuRedoRunning : null);
    }

    internal static string NotListed(int count) => "还有 " + count + " 个文件没有列出";
}

/// <summary>
/// Every sentence 撤回 / 恢复 shows, in one class. This half has no dependency on the coordinator; the notices for
/// an act that did not happen are in OpenCodeRollbackCopy.Notices.cs.
/// </summary>
internal static partial class OpenCodeRollbackCopy
{
    internal const string MenuUndo = "撤回这条及之后";
    internal const string MenuUndoTooltip = "这条消息和它之后的内容都会撤回；可能改回文件时，先让你选择（/undo）";
    internal const string MenuUndoRunning = "停止运行并撤回";
    internal const string MenuUndoRunningTooltip = "先选择是否改回文件，再停止当前运行并撤回这条消息和它之后的内容（/undo）";
    internal const string MenuRedo = "恢复已撤回的内容";
    internal const string MenuRedoTooltip = "已撤回的消息全部回到会话里，改回的文件也恢复（/redo）";
    internal const string MenuRedoRunning = "先停止运行";
    internal const string MenuActionPending = "另一操作进行中";

    internal const string ConfirmationTitle = "撤回这条及之后？";
    internal const string ConfirmationRestoreFiles = "撤回并改回文件";
    internal const string ConfirmationKeepFiles = "只撤回消息";
    internal const string ConfirmationCancel = "取消";
    internal const string ConfirmationUnknown = "这条消息和它之后的内容会一起撤回。现在不知道会不会改回文件。";
    internal const string ConfirmationFilesHeading = "可能改回的文件：";
    internal const string ConfirmationKeepFilesNote = "选“只撤回消息”，文件保持现在的样子。";
    internal static string ConfirmationFiles(int count) => "这条消息和它之后的内容会一起撤回，可能会改回 " + count + " 个文件。";

    internal const string BarNoCount = "已撤回这之后的内容";
    internal const string BarNoSnapshot = "这个目录没有文件快照，文件没有改回";
    internal const string BarNote = "发送下一条消息后，就不能再恢复了。";
    internal const string BarRestore = "恢复";
    internal const string BarRestoreTooltip = "已撤回的消息全部回到会话里，改回的文件也恢复（/redo）";
    internal const string BarFilePutBack = "已放回";
    internal const string BarFileChangedBack = "已改回";
    internal const string BarFileRemoved = "已删除";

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
