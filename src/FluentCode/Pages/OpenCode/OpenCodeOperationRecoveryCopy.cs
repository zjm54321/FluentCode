using FluentCode.Services.OpenCode;
using FluentCode.Services.Notifications;

namespace FluentCode.Pages.OpenCode;

/// <summary>Fixed local notices; no server error body, target payload or credentials are shown.</summary>
public static class OpenCodeOperationRecoveryCopy
{
    public const string RereadButton = "重新读取";
    public const string PromptOptionsButton = "发送结果";
    public const string ResendButton = "再发一次";
    public const string CancelButton = "取消";
    public const string ChangedDraft = "草稿已改动，不能把它当成刚才那条消息再发一次。";
    public const string ReleaseButton = "解除保护";
    public const string OperationOptionsButton = "操作结果";
    public static (string Title, string Body) Notice(OpenCodeOperationRecoveryResult result)
        => result.Status == OpenCodeOperationRecoveryStatus.ReleasedUnknown ? ("已解除保护", Released(result.Operation))
        : OpenCodeOperationRecovery.IsPrompt(result.Operation) ? Prompt(result)
        : OpenCodeOperationRecovery.CanExplicitlyRelease(result.Operation) ? Unknown(result) : result.Operation.Control?.Kind switch
    {
        SessionControlKind.Interrupt => Stop(result.Status),
        SessionControlKind.RenameRoot => Rename(result.Status),
        SessionControlKind.DeleteRoot => Delete(result.Status),
        SessionControlKind.ArchiveRoot => Archive(result.Status),
        SessionControlKind.UnarchiveRoot => Unarchive(result.Status),
        _ => Model(result.Status),
    };

    private static ComposerSubmissionKind? SubmissionKind(RetainedSessionOperation operation)
        => operation.Composer?.Kind ?? operation.Control?.ContinuationKind;

    public static string ReleaseRisk(RetainedSessionOperation operation) => SubmissionKind(operation) switch
    {
        ComposerSubmissionKind.Prompt => "不能确认这条消息有没有发出。它还可能到达，如果你之后再撤回，它可能让那次撤回变成最终结果，删掉你想保留的消息。解除保护不代表没发出。",
        ComposerSubmissionKind.Command => "不能确认命令有没有执行，草稿会保留。它仍可能执行，让你之后的撤回变成最终结果。解除保护不代表命令没有执行。",
        _ => operation.Control?.Kind switch
        {
            SessionControlKind.Background => "不能确认有没有转入后台。解除保护后它仍可能继续运行，不代表任务已经完成。",
            SessionControlKind.ApplySessionPreset => "不能确认有没有应用预设，解除保护不代表预设已经应用。",
            SessionControlKind.ClearEncryptedContents => "不能确认有没有清空加密内容，解除保护不代表内容已经清空。",
            SessionControlKind.ForkSession => "分叉可能已经创建，请先检查会话列表。解除保护不代表分叉失败；再次分叉可能创建重复会话。",
            _ => "不能确认刚才的命令或消息有没有执行，草稿会保留。它仍可能到达，让你之后的撤回变成最终结果。",
        },
    };

    private static string Released(RetainedSessionOperation operation) => SubmissionKind(operation) switch
    {
        ComposerSubmissionKind.Prompt => "这条消息有没有发出仍不知道，草稿已保留。刚才的消息仍可能到达，让你之后的撤回变成最终结果。",
        ComposerSubmissionKind.Command => "命令有没有执行仍不知道，草稿已保留。刚才的命令仍可能执行，让你之后的撤回变成最终结果。",
        _ => operation.Control?.Kind switch
        {
            SessionControlKind.Background => "有没有转入后台仍不知道，不代表任务已经完成。",
            SessionControlKind.ApplySessionPreset => "有没有应用预设仍不知道，不代表预设已经应用。",
            SessionControlKind.ClearEncryptedContents => "有没有清空加密内容仍不知道，不代表内容已经清空。",
            SessionControlKind.ForkSession => "分叉结果仍未知；请检查会话列表，不会自动重试。",
            _ => "刚才的操作有没有完成仍不知道，草稿已保留，不会自动重发。",
        },
    };

    private static (string Title, string Body) Unknown(OpenCodeOperationRecoveryResult result)
    {
        var title = SubmissionKind(result.Operation) switch
        {
            ComposerSubmissionKind.Prompt => "不知道有没有发出",
            ComposerSubmissionKind.Command => "不知道命令有没有执行",
            _ => result.Operation.Control?.Kind switch
            {
                SessionControlKind.Background => "不知道有没有转入后台",
                SessionControlKind.ApplySessionPreset => "不知道有没有应用预设",
                SessionControlKind.ClearEncryptedContents => "不知道有没有清空加密内容",
                SessionControlKind.ForkSession => "分叉结果未知",
                _ => "不知道操作有没有完成",
            },
        };
        if (result.Operation.Control?.Kind == SessionControlKind.ForkSession)
            return (title, result.Status == OpenCodeOperationRecoveryStatus.ReleaseAvailable
                ? "只能读到原会话现在的状态，不能确认分叉是否已经创建。请先检查会话列表；解除保护后再次分叉可能创建重复会话，不会自动重试。"
                : "未能读取会话状态，分叉保护已保留。请检查连接与会话列表，不会自动重试。");
        if (result.Status != OpenCodeOperationRecoveryStatus.ReleaseAvailable)
            return (title, "没能读到会话现在的状态，这个会话暂时不能操作。连接恢复后点“重新读取”，不会自动重发。");
        var body = "只能读到会话现在的状态，不能确认刚才的操作。你可以解除保护，不会自动重发。";
        if (result.Operation.Control?.Kind == SessionControlKind.RevertContinuation)
            body = result.State?.Revert is null
                ? "会话现在没有待确认的撤回，但刚才的命令或消息有没有执行仍不知道。你可以解除保护，草稿会保留，不会自动重发。"
                : "会话现在还有待确认的撤回，但刚才的命令或消息有没有执行仍不知道。你可以解除保护，草稿会保留，不会自动重发。";
        return (title, body);
    }

    private static (string Title, string Body) Prompt(OpenCodeOperationRecoveryResult result) => result.Status switch
    {
        OpenCodeOperationRecoveryStatus.Matched when result.Operation.Control is not null && !result.RevertReadSucceeded
            => ("已发出", "会话里已经找到了这条消息，但没能读到撤回现在的状态，请重新读取会话。"),
        OpenCodeOperationRecoveryStatus.Matched when result.State?.Revert is not null
            => ("已发出", "会话里已经找到了这条消息，现在还有待确认的撤回。"),
        OpenCodeOperationRecoveryStatus.Matched => ("已发出", "会话里已经找到了这条消息，不代表助手已经做完。"),
        OpenCodeOperationRecoveryStatus.Unconfirmed => ("未确认发出", result.ProtectionRetained
            ? "会话里还没有找到这条消息，它也可能还在路上。这个会话暂时不能操作，不会自动重发。"
            : "会话里还没有找到这条消息，它也可能还在路上。草稿已保留，不会自动重发。"),
        _ => ("不知道有没有发出", result.ProtectionRetained
            ? "没能查到这条消息有没有到会话里，这个会话暂时不能操作。连接恢复后点“重新读取”，不会自动重发。"
            : "没能查到这条消息有没有到会话里，草稿已保留。连接恢复后点“重新读取”，不会自动重发。"),
    };

    private static (string Title, string Body) Stop(OpenCodeOperationRecoveryStatus status) => status switch
    {
        OpenCodeOperationRecoveryStatus.Matched => ("已停止", "这个会话现在没有在运行，也可能本来就是空闲的。"),
        OpenCodeOperationRecoveryStatus.NotMatched => ("没有停止", "这个会话现在还在运行，可以再按一次停止。"),
        _ => ("不知道有没有停止", "没能读到会话有没有在运行，这个会话暂时不能操作。连接恢复后点“重新读取”，不会自动重发。"),
    };

    private static (string Title, string Body) Model(OpenCodeOperationRecoveryStatus status) => status switch
    {
        OpenCodeOperationRecoveryStatus.Matched => ("已切换模型", "现在用的就是你选的模型。"),
        OpenCodeOperationRecoveryStatus.NotMatched => ("模型没有切换", "现在用的还是原来的模型。如果刚才的请求稍后才到，会盖掉你之后的选择。"),
        _ => ("不知道模型有没有切换", "没能读到会话现在用的模型，这个会话暂时不能操作。连接恢复后点“重新读取”，不会自动重发。"),
    };

    private static (string Title, string Body) Rename(OpenCodeOperationRecoveryStatus status) => status switch
    {
        OpenCodeOperationRecoveryStatus.Matched => ("已改名", "会话现在用的就是你填的新名字。"),
        OpenCodeOperationRecoveryStatus.NotMatched => ("没有改名", "会话现在还是原来的名字。如果刚才的请求稍后才到，会盖掉你之后的名字。"),
        _ => ("不知道有没有改名", "没能读到会话现在的名字，这个会话暂时不能操作。连接恢复后点“重新读取”，不会自动重发。"),
    };

    private static (string Title, string Body) Delete(OpenCodeOperationRecoveryStatus status) => status switch
    {
        OpenCodeOperationRecoveryStatus.Matched => ("已删除", "这个会话已经不存在了。"),
        OpenCodeOperationRecoveryStatus.NotMatched => ("没有删除", "这个会话现在还在。如果刚才的请求稍后才到，它仍会被删除。"),
        _ => ("不知道有没有删除", "没能读到会话现在还在不在，这个会话暂时不能操作。连接恢复后点“重新读取”，不会自动重发。"),
    };

    private static (string Title, string Body) Archive(OpenCodeOperationRecoveryStatus status) => status switch
    {
        OpenCodeOperationRecoveryStatus.Matched => ("已归档", "这个会话现在已经归档，内容还在。"),
        OpenCodeOperationRecoveryStatus.NotMatched => ("没有归档", "这个会话现在还没有归档，可以再试一次。"),
        _ => ("不知道有没有归档", "没能读到会话有没有归档，这个会话暂时不能操作。连接恢复后点“重新读取”，不会自动重发。"),
    };

    private static (string Title, string Body) Unarchive(OpenCodeOperationRecoveryStatus status) => status switch
    {
        OpenCodeOperationRecoveryStatus.Matched => ("已取消归档", "这个会话现在没有归档，已回到活动会话列表。"),
        OpenCodeOperationRecoveryStatus.NotMatched => ("会话没有取消归档", "这个会话现在仍已归档，可以再试一次。"),
        _ => ("不知道会话有没有取消归档", "没能读到会话的归档状态，这个会话暂时不能操作。连接恢复后点“重新读取”，不会自动重发。"),
    };
}
