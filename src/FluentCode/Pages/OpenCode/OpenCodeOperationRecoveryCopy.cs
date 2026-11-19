using FluentCode.Services.OpenCode;
using FluentCode.Services.Notifications;

namespace FluentCode.Pages.OpenCode;

/// <summary>Fixed local notices; no server error body, target payload or credentials are shown.</summary>
public static class OpenCodeOperationRecoveryCopy
{
    public const string RereadButton = "重新读取";
    public static (string Title, string Body) Notice(OpenCodeOperationRecoveryResult result)
        => result.Operation.Control?.Kind == SessionControlKind.Interrupt ? result.Status switch
    {
        OpenCodeOperationRecoveryStatus.Matched => ("已停止", "这个会话现在没有在运行，也可能本来就是空闲的。"),
        OpenCodeOperationRecoveryStatus.NotMatched => ("没有停止", "这个会话现在还在运行，可以再按一次停止。"),
        _ => ("不知道有没有停止", "没能读到会话有没有在运行，这个会话暂时不能操作。连接恢复后点“重新读取”，不会自动重发。"),
    } : result.Status switch
    {
        OpenCodeOperationRecoveryStatus.Matched => ("已切换模型", "现在用的就是你选的模型。"),
        OpenCodeOperationRecoveryStatus.NotMatched => ("模型没有切换", "现在用的还是原来的模型。如果刚才的请求稍后才到，会盖掉你之后的选择。"),
        _ => ("不知道模型有没有切换", "没能读到会话现在用的模型，这个会话暂时不能操作。连接恢复后点“重新读取”，不会自动重发。"),
    };
}
