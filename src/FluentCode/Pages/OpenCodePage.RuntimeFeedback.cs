using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode.Pages;

public sealed partial class OpenCodePage
{
    private string? _backgroundAttempt;
    private MessageHistoryRead? _backgroundBinding;
    private CancellationTokenSource? _toolDetailBindingCts;

    private void ResetToolDetailBinding()
    {
        _conversationView.ConfigureToolDetail = null;
        _toolDetailBindingCts?.Cancel();
        _toolDetailBindingCts?.Dispose();
        _toolDetailBindingCts = null;
    }
    private OpenCodeMessageRetry? _publishedRetry;
    private string? _publishedRetryMessageId;

    private void ResetRuntimeFeedback()
    {
        _backgroundAttempt = null;
        _backgroundBinding = null;
        ResetToolDetailBinding();
        _publishedRetry = null;
        _publishedRetryMessageId = null;
        _eventReducer?.ClearCurrentRetry();
        _conversationView.ClearCurrentRetry();
        _conversationView.SetBackgroundAction(null);
    }

    private void RefreshCurrentRetry()
    {
        // Only event-owned state participates. Never reserialize/merge the full history on this hot path.
        var current = _pageActive && SourceReady && !_sessionMissing && _messageHistoryWorkflowOwner is null
            && !_messageHistoryNeedsState && _eventReducer?.IsCurrentRetryVisible(_messageRevertBoundary) == true;
        var retry = current ? _eventReducer?.CurrentRetry : null;
        var retryId = current ? _eventReducer?.CurrentRetryMessageId : null;
        if (Equals(retry, _publishedRetry) && retryId == _publishedRetryMessageId) return;
        _publishedRetry = retry;
        _publishedRetryMessageId = retryId;
        _conversationView.SetCurrentRetry(retry);
    }

    partial void OnRuntimeMessagesAccepted(IReadOnlyList<OpenCodeMessage> messages)
    {
        if (!_pageActive || !SourceReady || _sessionMissing || _messageHistoryNeedsState
            || _messageHistoryWorkflowOwner is not null || _selectedSessionId is not { } sessionId || _client is not { } client)
        {
            if (_backgroundBinding is not null)
            {
                _backgroundBinding = null;
                ResetToolDetailBinding();
                _conversationView.SetBackgroundAction(null);
            }
            RefreshCurrentRetry();
            return;
        }
        // ResetRuntimeFeedback invalidates this cache on every existing ClearMessages/reset path.
        // New row controllers inherit the conversation field; deltas need no all-entry re-registration.
        if (_backgroundBinding is null || !IsCurrentMessageHistoryRead(_backgroundBinding))
        {
            var read = CaptureMessageHistoryRead(client, sessionId);
            _backgroundBinding = read;
            ResetToolDetailBinding();
            if (read.Source is { } detailSource)
            {
                _toolDetailBindingCts = CreateOperationToken(detailSource);
                var bindingToken = _toolDetailBindingCts.Token;
                var conversation = _conversationView;
                _conversationView.ConfigureToolDetail = (options, parent, rowCanRead) =>
                {
                    bool Current() => ReferenceEquals(conversation, _conversationView) && !bindingToken.IsCancellationRequested
                        && IsCurrentMessageHistoryRead(read) && conversation.ContainsRenderedMessage(parent);
                    OpenCodeToolDetailBuiltins.BindLiveChildOutput(options, client,
                        child => Current() && rowCanRead(child), bindingToken);
                    options.PathActionUnavailableReason = (path, directory) => !Current() ? "会话或连接已切换"
                        : DetailPathUnavailableReason(read, path, directory);
                    options.OpenDirectory = path => { if (Current()) _ = LaunchDetailPathAsync(read, path, true, false, null); };
                    options.RevealFile = path => { if (Current()) _ = LaunchDetailPathAsync(read, path, true, true, null); };
                    options.OpenFile = (path, line) => { if (Current()) _ = LaunchDetailPathAsync(read, path, false, false, line); };
                    options.OpenPathWithFeedback = (path, directory, reveal, line, button) => Current()
                        ? LaunchDetailPathAsync(read, path, directory, reveal, line, button) : Task.CompletedTask;
                };
            }
            _conversationView.SetBackgroundAction((messageId, part) => _ = BackgroundForegroundToolsAsync(read, messageId, part));
        }
        RefreshCurrentRetry();
    }

    private bool IsCurrentBackgroundTarget(MessageHistoryRead read, string messageId, OpenCodeContentPart part)
    {
        if (!IsCurrentMessageHistoryRead(read) || _messageHistoryNeedsState || _isSending || HasPendingNativeAction()
            || part.Id is null) return false;
        var history = ProjectMessageHistory(MergeMessageHistory());
        var index = history.FindIndex(message => message.Id == messageId && message.Type == "assistant");
        if (index < 0 || history.Skip(index + 1).Any(message => message.Type is "user" or "assistant")) return false;
        var matches = history[index].Content?.Where(candidate => candidate.Id == part.Id).ToList();
        var current = matches?.Count == 1 ? matches[0] : null;
        if (current is null || JsonSerializer.Serialize(current, OpenCodeJson.Options) != JsonSerializer.Serialize(part, OpenCodeJson.Options)) return false;
        var keys = OpenCodeStepRunPresentation.AsyncKeys(current).ToHashSet(StringComparer.Ordinal);
        foreach (var message in history)
            if (OpenCodeStepRunPresentation.TryReadAsyncCompletion(message, out var completion) && keys.Contains(completion.Key))
                return OpenCodeToolRowPresentation.Build(current, completion).CanMoveToBackground;
        return OpenCodeToolRowPresentation.Build(current).CanMoveToBackground;
    }

    private async Task BackgroundForegroundToolsAsync(MessageHistoryRead read, string messageId, OpenCodeContentPart part)
    {
        if (read.Source is not { } source || !IsCurrentBackgroundTarget(read, messageId, part)) return;
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            read.SessionId + ":" + read.Epoch + ":" + messageId + ":" + JsonSerializer.Serialize(part, OpenCodeJson.Options))));
        if (_backgroundAttempt == fingerprint) return; // Repeated click on the same unrefreshed invocation.
        using var cancellation = CreateOperationToken(source);
        var ct = cancellation.Token;
        var operationId = Guid.NewGuid();
        OpenCodeInteractionGate.Lease? lease = null;
        try
        {
            lease = await OpenCodeInteractionGate.Shared.EnterAsync(source.Identity, read.SessionId, ct);
            if (!IsCurrentBackgroundTarget(read, messageId, part) || _backgroundAttempt == fingerprint) return;
            if (!lease.CanControlSession())
            {
                ShowMessage(InfoBarSeverity.Warning, "转后台未提交", "当前会话存在未结算操作；请先核对已有保护状态。");
                return;
            }
            await read.Client.BackgroundGuardedAsync(read.SessionId, start =>
            {
                var started = false;
                source.TryExecute(ct, () =>
                {
                    if (!IsCurrentBackgroundTarget(read, messageId, part) || !lease.CanControlSession()) return;
                    lease.BeginSessionControl(operationId, SessionControlKind.Background, fingerprint);
                    _backgroundAttempt = fingerprint;
                    start();
                    started = true;
                });
                return started;
            }, ct);
            // Settle request admission only; never mutate the part/background/completion UI from 204.
            source.TryExecute(CancellationToken.None, () =>
            {
                if (lease.GetSessionControlProtection()?.OperationId == operationId) lease.CompleteSessionControl(operationId, NotificationInteractionStatus.Succeeded);
            });
        }
        catch (OpenCodeSessionControlException ex)
        {
            if (ex.VerifiedPreEffect && lease is not null)
                source.TryExecute(CancellationToken.None, () =>
                {
                    if (lease.GetSessionControlProtection()?.OperationId != operationId) return;
                    lease.CompleteSessionControl(operationId, NotificationInteractionStatus.Failed);
                    _backgroundAttempt = null;
                });
            if (ex.VerifiedPreEffect && IsCurrentMessageHistoryRead(read))
                ShowMessage(InfoBarSeverity.Warning, "无法转入后台", "服务端没有接受转入后台的请求。");
        }
        catch (OperationCanceledException) { }
        catch (OpenCodeException) { }
        catch (System.Net.Http.HttpRequestException) { }
        finally
        {
            try
            {
                if (lease is not null && lease.GetSessionControlProtection()?.OperationId == operationId)
                {
                    OpenCodeClient? reader = null;
                    source.TryExecute(CancellationToken.None, () =>
                    {
                        lease.CompleteSessionControl(operationId, NotificationInteractionStatus.OutcomeUnknown);
                        reader = source.CreateClient();
                    });
                    if (reader is not null)
                    {
                        OpenCodeOperationRecoveryResult result;
                        using (reader) result = await OpenCodeOperationRecovery.ReadAndResolveAsync(lease, reader, source.Identity,
                            read.SessionId, lease.GetRetainedOperation()!, source.RevocationToken);
                        if (IsCurrentMessageHistoryRead(read)) ShowSessionOperationRecovery(new(source, _sourceRevision, read.SessionId, ++_nativeActionSequence), result);
                    }
                }
            }
            finally
            {
                lease?.Dispose();
                if (IsCurrentMessageHistoryRead(read)) { UpdateComposerButtons(); RefreshComposerView(); }
            }
        }
        if (IsCurrentMessageHistoryRead(read)) await RefreshMessagesAsync();
    }
}
