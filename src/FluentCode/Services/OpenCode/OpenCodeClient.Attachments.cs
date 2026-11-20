using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace FluentCode.Services.OpenCode;

public sealed partial class OpenCodeClient
{
    /// <summary>
    /// 内联附件 prompt。每条消息带客户端 id，null/空附件列表委托原方法。
    /// 非空附件先整批验证，再单次发送；接纳不代表模型完成，超时/断连等必须由上层保留未知保护。
    /// </summary>
    public async Task<OpenCodeInboxUser> SendPromptAsync(string sessionId, string text,
        IReadOnlyList<PromptFileAttachment>? files, CancellationToken cancellationToken, string? messageId = null)
    {
        if (files is null || files.Count == 0)
            return await SendPromptAsync(sessionId, text, cancellationToken, messageId).ConfigureAwait(false);
        return await SendPromptGuardedAsync(sessionId, text, files,
            action => { action(); return true; }, cancellationToken, messageId: messageId).ConfigureAwait(false);
    }

    internal async Task<OpenCodeInboxUser> SendPromptGuardedAsync(string sessionId, string text,
        IReadOnlyList<PromptFileAttachment>? files, Func<Action, bool> starter, CancellationToken cancellationToken,
        string? delivery = null, IReadOnlyList<OpenCodePromptContext>? contexts = null, string? messageId = null)
    {
        var prompt = await PreparePromptAsync(sessionId, text, files, cancellationToken, delivery, contexts, messageId).ConfigureAwait(false);
        return await SendPreparedPromptGuardedAsync(prompt, starter, cancellationToken).ConfigureAwait(false);
    }
}
