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
    public static (string Title, string Body) Notice(OpenCodeOperationRecoveryResult result)
        => OpenCodeOperationRecovery.IsPrompt(result.Operation) ? Prompt(result) : result.Operation.Control?.Kind switch
    {
        SessionControlKind.Interrupt => Stop(result.Status),
        SessionControlKind.RenameRoot => Rename(result.Status),
        SessionControlKind.DeleteRoot => Delete(result.Status),
        SessionControlKind.ArchiveRoot => Archive(result.Status),
        _ => Model(result.Status),
    };

    private static (string Title, string Body) Prompt(OpenCodeOperationRecoveryResult result) => result.Status switch
    {
        OpenCodeOperationRecoveryStatus.Matched when result.Operation.Control is not null && !result.RevertReadSucceeded
            => ("已发出", "会话里已经找到了这条消息，但没能读到撤回现在的状态，请重新读取会话。"),
        OpenCodeOperationRecoveryStatus.Matched when result.State?.Revert is not null
            => ("已发出", "会话里已经找到了这条消息，现在还有待确认的撤回。"),
        OpenCodeOperationRecoveryStatus.Matched => ("已发出", "会话里已经找到了这条消息，不代表助手已经做完。"),
        OpenCodeOperationRecoveryStatus.Unconfirmed => ("未确认发出", result.ProtectionRetained
            ? "收件箱和消息记录里还没有找到这条消息，这个会话暂时不能操作。不会自动重发。"
            : "收件箱和消息记录里还没有找到这条消息，草稿已保留，不会自动重发。"),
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
}
