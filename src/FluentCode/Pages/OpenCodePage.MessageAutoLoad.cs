using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace FluentCode.Pages;

/// <summary>
/// F3：消息历史自动加载的界面接线。分页游标、链状态、代际与单飞语义全部在
/// OpenCodePage.MessagePagination.cs；本文件负责：顶部小进度环、滚轮到顶兜底、
/// 整页折叠后不足可滚阈值时的有界自动补屏，以及达到上限或出错时的顶部轻量手动入口。
/// </summary>
public sealed partial class OpenCodePage
{
    private bool _olderMessagesScrollHooked;
    private bool _olderMessagesWasLoading;
    private bool _olderMessagesWasMore;
    private bool _olderMessagesAutoFillPending;
    private bool _olderMessagesLastFailed;
    private int _olderMessagesAutoFillCount;
    private string? _olderMessagesCursorAtStart;
    private PointerEventHandler? _olderMessagesWheelHandler;

    private void LoadOlderMessagesProgress_Loaded(object sender, RoutedEventArgs e) => HookOlderMessagesScroll();

    private void HookOlderMessagesScroll()
    {
        if (_olderMessagesScrollHooked || MessageScroll is null)
        {
            return;
        }

        _olderMessagesScrollHooked = true;
        _olderMessagesWheelHandler = MessageScroll_PointerWheelChanged;
        MessageScroll.AddHandler(UIElement.PointerWheelChangedEvent, _olderMessagesWheelHandler, handledEventsToo: true);
    }

    private void MessageScroll_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (MessageScroll is null || !CanAutoLoadOlderMessages())
        {
            return;
        }

        // Only upward wheel ticks when already pinned at top (or when collapsed content cannot scroll).
        if (e.GetCurrentPoint(MessageScroll).Properties.MouseWheelDelta <= 0)
        {
            return;
        }

        if (MessageScroll.ScrollableHeight <= 0 || MessageScroll.VerticalOffset <= 2)
        {
            _olderMessagesAutoFillCount = 0;
            _olderMessagesAutoFillPending = false;
            _ = LoadOlderMessagesAsync();
        }
    }

    private void LoadOlderMessagesButton_Click(object sender, RoutedEventArgs e)
    {
        if (!CanAutoLoadOlderMessages())
        {
            return;
        }

        _olderMessagesAutoFillCount = 0;
        _olderMessagesAutoFillPending = false;
        _ = LoadOlderMessagesAsync();
    }

    partial void OnOlderMessagesHistoryReset()
    {
        _olderMessagesAutoFillCount = 0;
        _olderMessagesAutoFillPending = false;
        _olderMessagesLastFailed = false;
    }

    partial void OnOlderMessagesLoadStarted() => _olderMessagesLastFailed = false;
    partial void OnOlderMessagesLoadFailed() => _olderMessagesLastFailed = true;

    partial void OnOlderMessagesUserTriggered()
    {
        _olderMessagesAutoFillCount = 0;
        _olderMessagesAutoFillPending = false;
    }

    private void OnOlderMessagesViewportSettled()
    {
        UpdateLoadOlderMessagesFallbackButton();
        if (_olderMessagesAutoFillPending)
        {
            TryAutoFillOlderMessages();
        }
    }

    partial void OnOlderMessagesUiChanged(bool hasMore, bool canLoad, bool loading)
    {
        HookOlderMessagesScroll();
        if (LoadOlderMessagesProgress is { } ring)
        {
            var show = hasMore && loading;
            ring.IsActive = show;
            ring.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        if (!_olderMessagesWasLoading && loading)
        {
            _olderMessagesCursorAtStart = _messageNextCursor;
        }

        // 只有成功推进了游标的续页才允许继续（失败/取消时游标不变：绝不自动重试，避免错误时反复请求）。
        var finished = _olderMessagesWasLoading && !loading
            && !string.Equals(_olderMessagesCursorAtStart, _messageNextCursor, System.StringComparison.Ordinal);
        var becameAvailable = !_olderMessagesWasMore && hasMore;
        _olderMessagesWasLoading = loading;
        _olderMessagesWasMore = hasMore;
        if (!hasMore)
        {
            _olderMessagesAutoFillCount = 0;
            _olderMessagesAutoFillPending = false;
        }

        UpdateLoadOlderMessagesFallbackButton();
        if (!canLoad || !(finished || becameAvailable))
        {
            return;
        }

        _olderMessagesAutoFillPending = true;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, TryAutoFillOlderMessages);
    }

    private void TryAutoFillOlderMessages()
    {
        if (!_olderMessagesAutoFillPending || MessageScroll is null || !CanAutoLoadOlderMessages())
        {
            _olderMessagesAutoFillPending = false;
            UpdateLoadOlderMessagesFallbackButton();
            return;
        }

        // Wait for viewport restoration to settle instead of silently giving up once and stalling.
        if (_conversationView.IsRestoringViewport)
        {
            return;
        }

        _olderMessagesAutoFillPending = false;
        if (!ShouldFillOlderMessages(MessageScroll.ExtentHeight, MessageScroll.ViewportHeight,
                MessageScroll.ScrollableHeight, _conversationView.HasProjectedMessages))
        {
            UpdateLoadOlderMessagesFallbackButton();
            return;
        }

        if (_olderMessagesAutoFillCount >= OlderMessagesMaxAutoFillPages)
        {
            UpdateLoadOlderMessagesFallbackButton();
            return;
        }

        _olderMessagesAutoFillCount++;
        _ = LoadOlderMessagesAsync();
    }

    private void UpdateLoadOlderMessagesFallbackButton()
    {
        if (LoadOlderMessagesButton is not { } button || MessageScroll is null)
        {
            return;
        }

        var hasMore = _pageActive && !_sessionMissing && _messageNextCursor is not null;
        var canLoad = hasMore && CanAutoLoadOlderMessages();
        var shortCollapsed = _conversationView.HasProjectedMessages
            && MessageScroll.ViewportHeight > 0
            && MessageScroll.ScrollableHeight <= OlderMessagesAutoFillScrollableThreshold;
        var show = canLoad && !_isLoadingOlderMessages
            && (_olderMessagesLastFailed || (shortCollapsed && _olderMessagesAutoFillCount >= OlderMessagesMaxAutoFillPages));
        button.Content = _olderMessagesLastFailed ? "重试加载更早消息" : "加载更早消息";
        button.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }
}
