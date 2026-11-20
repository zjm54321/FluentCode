using System;

namespace FluentCode.Pages.OpenCode;

/// <summary>
/// What is said when 撤回 / 恢复 did not happen, or when nobody could find out. One row per cause; every row says
/// what happened to the session, and, when this act stopped the run first, that the run was stopped. Server text is
/// never echoed. The other half of this class (menu, command list, done lines, bar) is in
/// OpenCodeMessageRollbackPolicy.cs, which has no dependency on the coordinator.
/// </summary>
internal static partial class OpenCodeRollbackCopy
{
    /// <param name="undo">撤回 (true) or 恢复 (false).</param>
    /// <param name="seconds">The bound of one request and of the wait, for the two rows that name it.</param>
    internal static (string Title, string Body) NotDone(bool undo, SessionRevertResult result, int seconds = 30)
    {
        ArgumentNullException.ThrowIfNull(result);
        string verb = undo ? "撤回" : "恢复", title = "没有" + verb;
        // The run this act stopped stays stopped: said first, so that it is not missed.
        string stopped = result.Stopped ? "运行已经停止。" : "";
        return result.Cause switch
        {
            // The narrow revert resolver never settles another kind; use that operation's read/release route.
            SessionRevertCause.Protected => ("无法" + verb, "这个会话还有一个操作没有收到结果，请先重新读取会话，核对那次操作后再试。"),
            SessionRevertCause.Queued => (title, "还有 " + result.Queued + " 条消息在排队。先在队列里撤回或发出它们，再来撤回。"),
            SessionRevertCause.CannotKeepFiles => (title, stopped + "没能确认文件能保持现在的样子，这次没有撤回。请再试一次。"),
            SessionRevertCause.StopFailed => (title, "没能停止运行，会话没有变化。"),
            SessionRevertCause.StopUnanswered => (title, "没有收到停止运行的回复，运行可能已经停下。消息没有撤回，请再试一次。"),
            SessionRevertCause.NotIdleInTime => (title, "已经发出停止，但会话 " + seconds + " 秒内没有停下来。等它停下后再试。"),
            SessionRevertCause.WaitUnsupported => (title, "运行已经停止，但这个服务器不支持等待它结束。请再点一次撤回。"),
            SessionRevertCause.WaitFailed => (title, "已经发出停止，但没能确认会话停下来了。请再点一次撤回。"),
            SessionRevertCause.Busy when !undo => (title, "会话正在运行。先停止运行，再恢复。"),
            SessionRevertCause.Busy when result.Stopped => (title, "运行已经停止，但会话又开始运行了。请再试一次。"),
            SessionRevertCause.Busy => (title, "会话正在运行。再点一次会先停止运行。"),
            SessionRevertCause.MessageNotFound => (title, stopped + "这条消息已不存在。"),
            SessionRevertCause.SessionNotFound => (title, stopped + "找不到这个会话。"),
            SessionRevertCause.Unauthorized => (title, stopped + "认证没有通过，请检查连接设置。会话没有变化。"),
            SessionRevertCause.ServerError => (title, stopped + (undo
                ? "服务器改回文件时出错。消息没有撤回，但部分文件可能已经改动，请检查工作区。"
                : "服务器改回文件时出错。撤回的消息还没有恢复，但部分文件可能已经改动，请检查工作区。")),
            SessionRevertCause.Timeout => (title, stopped + seconds + " 秒内没有等到回复，会话里也还没有这次" + verb
                + "。如果服务器仍在处理，会话稍后会自己更新。"),
            // After a send, the state read answered "not there": the request may still be on its way.
            SessionRevertCause.Transport when result.StateKnown => (title, stopped + "连接中断，会话里还没有这次" + verb
                + "。如果服务器仍在处理，会话稍后会自己更新。"),
            // Before anything was sent (the queue read, or the read that settles an earlier unknown).
            SessionRevertCause.Transport => (title, stopped + "连接中断，会话没有变化。"),
            _ => (title, stopped + "服务器没有接受这次" + verb + (result.HttpStatus is { } status ? "（HTTP " + status + "）" : "") + "。"),
        };
    }

    /// <summary>The reply was lost and the session state could not be read either.</summary>
    internal static (string Title, string Body) Unknown(bool undo, bool stopped)
        => ((undo ? "撤回" : "恢复") + "结果未知", (stopped ? "运行已经停止。" : "") + "没有收到回复，也没能读到会话状态。");

    internal const string RereadButton = "重新读取";
}
