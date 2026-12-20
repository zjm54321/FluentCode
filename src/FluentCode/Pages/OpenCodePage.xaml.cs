using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Pages.OpenCode;
using OpenCodeExecutionState = FluentCode.Pages.OpenCode.OpenCodeExecutionState;
using FluentCode.Services.Configuration;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Dispatching;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;

namespace FluentCode.Pages;

/// <summary>
/// OpenCode 页：左侧会话列表（新会话 / 刷新）、中央待处理交互卡片（权限 / 表单，可操作）、
/// 消息时间线（用户 / 助手文本与工具部件）、底部自增高输入与单按钮（发送 / 停止）。
/// </summary>
/// <remarks>
/// <para>
/// 数据来源为 App 发布的 <see cref="OpenCodePageSource"/>：页面直接订阅 <c>App.OpenCodeSourceChanged</c>，
/// 事件仅提示重读 <c>App.CurrentOpenCodePageSource</c>；本页不读取设置或凭据、不自行构造可提交客户端。
/// 每个来源代际（引用 + Revision；同 identity 换凭据也会换代）由页面经 <c>CreateClient()</c> 创建
/// 自有客户端并负责释放（绝不释放 App monitor 的客户端）；来源为 null/已撤销时只显示等待，
/// 立即取消全部操作、增加来源与会话代际，绝不使用匿名回退。
/// 本页不实现设置编辑：未就绪时只显示说明，并通过 <see cref="SettingsRequested"/> 事件
/// 把设置入口交给宿主接线。
/// </para>
/// <para>
/// 已核实语义（见 docs/opencode-integration.md）在本页的落实：
/// prompt 回执仅表示“已接受并排程”（成功后才清空输入；错误一律保留输入）；
/// 待投递状态经 inbox 条目跟踪（条目消失 = 已投递，投递 ≠ 完成）；
/// 停止使用 InterruptAsync 并只转述服务端 interrupted 结果；
/// 权限请求与表单可在卡片中操作：提交前重新查询 pending 并比对指纹，
/// 仅服务端 204 视为成功；超时/连接中断/未知状态一律按“结果未知”处理，绝不自动重发；
/// 消息通过不重叠、可取消的定时刷新与手动刷新获取，绝不根据 idle /
/// 无变化 / 单条助手消息推断请求级成功，也不发送任何“完成”通知。
/// </para>
/// <para>
/// 生命周期：Loaded 时绑定当前来源并恢复同步；Unloaded 仅暂停活动，缓存的标签、草稿与浏览器保留。
/// 窗口关闭时由宿主调用 ShutdownPage，最终释放页面自持资源。
/// 切换会话会递增 generation 并取消旧会话的 CancellationTokenSource，
/// 迟到的旧响应在应用前一律丢弃，不会污染当前页面。
/// </para>
/// </remarks>
public sealed partial class OpenCodePage : Page
{
    private enum ConnectionState
    {
        NotConfigured,
        Unknown,
        Connected,
        Failed,
    }

    /// <summary>
    /// 整会话恢复确认快照：第一阶段（核对并确认）捕获的完整绑定（来源引用 + Revision + 来源代际 +
    /// 会话 + 会话代际）与精确来源键（RequestId + Kind）。第二阶段执行前必须逐项与实时状态一致，
    /// 否则不执行任何解除、重新核对并再次确认；旧确认绝不因面板迟到回调而复活。
    /// </summary>
    private readonly record struct SessionRecoveryOrigin(
        OpenCodePageSource Source,
        long Revision,
        int SourceGeneration,
        string SessionId,
        int SessionGeneration,
        string RequestId,
        NotificationNavigationKind Kind);

    private const double ScrollBottomThreshold = 48;

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(12);

    private OpenCodeConversationView _conversationView = null!;
    private readonly Dictionary<string, OpenCodeSessionInfo> _sessionItems = new(StringComparer.Ordinal);
    private readonly List<string> _pendingAckIds = new();
    private readonly OpenCodeInteractionsView _interactionsView = new();
    private readonly OpenCodeSessionRecoveryPanel _sessionRecoveryPanel = new();
    private readonly StackPanel _interactionsHost = new() { Orientation = Orientation.Vertical, Spacing = 8 };

    // 每会话的回合级执行状态去重锚点（idle 消息 id）与“已报告 Working”标记。
    private readonly Dictionary<string, string?> _lastIdleBySession = new(StringComparer.Ordinal);
    private readonly HashSet<string> _workingSessions = new(StringComparer.Ordinal);

    // 可信来源身份与跨页面实例的导航排队（App/MainWindow 经公开入口注入）。
    private static readonly object NavigationSync = new();
    private static readonly Queue<(NotificationNavigationTarget Target, NotificationInteractionResult? Result)> PendingNavigation = new();
    private static readonly HashSet<NotificationNavigationTarget> QueuedNavigation = new();
    private static string? _trustedEndpointIdentity;
    private static bool _navigationDraining;

    // 当前 App 发布的来源能力（引用 + Revision + 来源代际共同界定代际；同 identity 换凭据也会换代）。
    private OpenCodePageSource? _source;
    private long _sourceRevision;
    private int _sourceGeneration;

    // 本页自持客户端（由 _source.CreateClient() 创建；页面负责释放，绝不释放 App monitor 的客户端）。
    private OpenCodeClient? _client;

    // 本会话可能存在“拒绝结果未知”的整会话保护（页面侧提示；仅影响恢复入口显示，不构成授权）。
    private bool _sessionProtectionHint;

    // 用户已确认过的整会话保护快照（绑定 + 精确来源键；第二步执行前逐项复核，绝不复活旧确认）。
    private SessionRecoveryOrigin? _recoveryOrigin;

    private DispatcherQueueTimer? _pollTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _uiDispatcher;
    private CancellationTokenSource? _pageCts;
    private CancellationTokenSource? _sessionCts;

    private int _pageGeneration;
    private int _sessionGeneration;
    private bool _pageActive;
    private bool _pageReleased;
    private event EventHandler? PageReleased;
    private bool _isRefreshing;
    private bool _refreshQueued;
    private bool _refreshQueuedInitial;
    private bool _refreshQueuedForceFollow;
    private bool _refreshQueuedExplicit;
    private bool _isSending;
    private bool _isComposing;
    private bool _shiftDown;
    private bool _enterDown;
    private bool _sessionMissing;
    private bool _interactionBusy;
    private int _mutationEpoch;
    private DateTimeOffset _lastCompositionEndedAt = DateTimeOffset.MinValue;

    private string? _selectedSessionId;
    private ConnectionState _connection = ConnectionState.Unknown;

    /// <summary>
    /// 复用应用级共享设置/凭据服务（供 Frame.Navigate(typeof(OpenCodePage)) 使用）。
    /// </summary>
    public OpenCodePage()
        : this(FluentCode.Services.Configuration.AppServices.Settings, FluentCode.Services.Configuration.AppServices.Secrets)
    {
    }

    /// <summary>
    /// 使用指定的共享服务实例构造页面。
    /// </summary>
    /// <param name="settingsService">共享的设置服务。</param>
    /// <param name="secretStore">共享的 DPAPI 凭据存储。</param>
    public OpenCodePage(SettingsService settingsService, DpapiSecretStore secretStore)
    {
        // 构造签名保留给既有宿主；本页不再用这两个服务读取设置或凭据（连接一律来自 App 发布的来源）。
        ArgumentNullException.ThrowIfNull(settingsService);
        ArgumentNullException.ThrowIfNull(secretStore);
        _homeSettings = settingsService;

        this.InitializeComponent();
        _uiDispatcher = DispatcherQueue;
        // Header-only offline capture must not instantiate/measure the unrelated native composer template.
        if (IndicatorCaptureEnabled)
        {
            Composer.Visibility = ComposerCell.Visibility = Visibility.Collapsed;
        }
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;
        InitializeNoticeDismissal();
        InitializeNotices();
        InitializeComputerUse();

        _conversationView = CreateConversationView();
        AutomationProperties.SetAutomationId(_conversationView, "OpenCodeMessageList");
        AutomationProperties.SetName(_conversationView, "消息时间线");
        MessageHost.Children.Add(_conversationView);
        InitializePageMotion();
        InitializeAgentSelector();
        InitializeComposer();
        InitializeSessionControlCard();
        InitializeHomePage();
        InitializeComposerOverlays();
        InitializeQuestionOverlay();

        _interactionsHost.Children.Add(_interactionsView);
        _interactionsHost.Children.Add(_sessionRecoveryPanel);
        InteractionsScroll.Content = _interactionsHost;
        _interactionsView.PermissionDecisionRequested += (_, e) => _ = SubmitPermissionDecisionAsync(e.Request, e.Decision);
        _interactionsView.PermissionRecheckRequested += (_, e) => _ = RecheckPermissionAsync(e.RequestId);
        _interactionsView.FormSubmitRequested += (_, e) => _ = SubmitFormAnswerAsync(e.Form, e.Answer);
        _interactionsView.FormCancelRequested += (_, e) => _ = SubmitFormCancelAsync(e.Form);
        _interactionsView.FormRecheckRequested += (_, e) => _ = RecheckFormAsync(e.FormId);
        _interactionsView.ResolutionRequested += (_, e) => _ = ResolveInteractionAsync(e.IsForm, e.Id, e.Retry);
        InitializeInteractionAnchors();
        _sessionRecoveryPanel.RecoveryRequested += (_, _) => _ = BeginSessionRecoveryAsync(_sessionRecoveryTargetId);
        _sessionRecoveryPanel.DecisionRequested += (_, e) => _ = CompleteSessionRecoveryAsync(e.AllowRetry);

        // IME 组合状态经 TextCompositionStarted/Ended 跟踪（代码挂钩，避免 XAML 事件签名解析差异）。
        Composer.TextCompositionStarted += Composer_TextCompositionStarted;
        Composer.TextCompositionEnded += Composer_TextCompositionEnded;

        // Enter 拦截走 PreviewKeyDown（隧道阶段，先于原生 TextBox 的 AcceptsReturn 换行处理；
        // handledEventsToo 保证上游先行置位时仍能收到）。XAML 侧 KeyDown 保留为共享判定的幂等兜底。
        Composer.AddHandler(
            UIElement.PreviewKeyDownEvent,
            new KeyEventHandler(Composer_PreviewKeyDown),
            handledEventsToo: true);
        Composer.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler(Composer_KeyUp), handledEventsToo: true);

        // 焦点离开后组合/修饰键状态不可能继续成立：清除跟踪值，避免事件缺失导致的粘滞误判。
        Composer.LostFocus += Composer_LostFocus;

        // 单按钮与单/多行布局：内容变化刷新按钮模式；高度变化（行数/窗口宽度）切换按钮位置。
        Composer.TextChanged += (_, _) => Composer_TextChanged();

        InitializeMathRendererLifetime();
        Loaded += (_, _) => { if (!_pageReleased) ObserveComposerLayoutRoot(); };
        Unloaded += (_, _) => { if (!IsLoaded) ReleaseComposerLayoutRoot(); };
        PageReleased += (_, _) => ReleaseComposerLayoutRoot();
        this.Loaded += OnPageLoaded;
        this.Unloaded += OnPageUnloaded;
        InitializeSessionStateUi();
        InitializeSessionInsights();
        InitializeSidebars();
        InitializeRightPanelMetadata();
        InitializeComposerToolbar();
        InitializeWslQuickAccess();
        InitializeAgentTree();
        InitializeSessionLinks();

        UpdateConnectionStatus();
        UpdateComposerButtons();
        UpdateEmptyState();
    }

    /// <summary>
    /// 设置入口请求：页面处于“未配置 / 设置不可用”状态且用户点击“打开设置”时触发。
    /// 宿主（MainWindow / App）可订阅此事件导航到设置界面；无订阅时页面只显示说明，不虚构设置页。
    /// </summary>
    public event EventHandler? SettingsRequested;

    /// <summary>
    /// 请求宿主跟踪某会话（选择 / 新建 / 发送）。只含会话 ID 与结构化原因，不含正文或凭据。
    /// 宿主应据此调用 App 的 <c>TrackOpenCodeSession</c>；本页不直接引用 App。
    /// </summary>
    public event EventHandler<OpenCodeSessionTrackedEventArgs>? SessionTracked;
    public event EventHandler<OpenCodeSessionRetiredEventArgs>? SessionRetired;

    /// <summary>
    /// 回合级执行状态变化。<see cref="OpenCodeExecutionState.Working"/> 由“输入已接纳并排程”产生；
    /// 终态仅由已核实的 idle 回合终态投影产生（绝不把 prompt 回执当完成）。
    /// </summary>
    public event EventHandler<OpenCodeExecutionStateChangedEventArgs>? ExecutionStateChanged;

    /// <summary>
    /// <c>NavigateToNotificationAsync</c> 的结构化处理结果（供 App 消费；含 NeedsApp/Gap/ReadFailed 等可见状态）。
    /// </summary>
    public event EventHandler<OpenCodeNavigationResultEventArgs>? NavigationHandled;

    /// <summary>
    /// 可信来源身份发生变化（宿主调用 <see cref="SetTrustedEndpointIdentity"/> 且值实际改变时触发）。
    /// 页面据此重置共享仲裁相关的卡片状态；不改变后端、不发送请求。
    /// </summary>
    public static event EventHandler? TrustedEndpointIdentityChanged;

    protected override AutomationPeer OnCreateAutomationPeer()
    {
        return new FrameworkElementAutomationPeer(this);
    }

    // ------------------------------------------------------------------
    // 生命周期
    // ------------------------------------------------------------------

    private void InitializeMathRendererLifetime()
    {
        XamlRoot? root = null;
        void Release()
        {
            OpenCodeMathRenderer.Release(root);
            root = null;
        }
        Loaded += (_, _) => root = XamlRoot;
        Unloaded += (_, _) => { if (!IsLoaded) Release(); };
        PageReleased += (_, _) => Release();
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        if (_pageActive || _pageReleased)
        {
            return;
        }

        _pageActive = true;
        _pageGeneration++;
        _pageCts = new CancellationTokenSource();
        BindComposer();
        TrustedEndpointIdentityChanged += OpenCodePage_TrustedEndpointIdentityChanged;
        SubscribeAppSourceChanged();
        AttachConversationEvents();
        AttachViewAcknowledgementEvents();
        UpdateViewAcknowledgementVisibility(HostAttentionVisible);

        try
        {
            // App 事件仅提示重读属性：Loaded 后立即读取当前来源（null/已撤销 → 显示等待）。
            var previousSource = _source;
            ApplyCurrentSource();
            if (SourceReady && ReferenceEquals(previousSource, _source))
            {
                ResumeCachedSource();
            }
        }
        catch (Exception)
        {
            if (_pageActive)
            {
                ShowMessage(InfoBarSeverity.Error, "初始化失败", "读取应用提供的 OpenCode 连接时发生未预期错误；可重新进入本页重试。");
            }
        }
        finally
        {
            if (_pageActive)
            {
                StartPolling();
                UpdateComposerButtons();
                Composer.Focus(FocusState.Programmatic);
                _ = TryDrainNavigationQueueAsync();
            }
        }
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        // XAML reparenting can deliver a late Unloaded after a newer Loaded.
        if (IsLoaded) return;
        PausePage();
    }

    private void PausePage()
    {
        if (!_pageActive)
        {
            return;
        }

        PauseTerminalView();
        ResetPersistentPtyScope();
        SuspendDraftSlotForPageUnload();
        _pageActive = false;
        // Host visibility is a window fact, not page visibility. Retain it for reparent/reload
        // (which need not trigger a new MainWindow push), but immediately revoke the view proof.
        UpdateViewAcknowledgementVisibility(false);
        DetachViewAcknowledgementEvents();
        _pageGeneration++;
        _sessionGeneration++;
        BindComposer();

        // 卸载即失效：在途 view ACK 的 fence 立即失败（helper 保留尝试键，重进同会话绝不重发）。
        InvalidateViewAcknowledgement();

        _pollTimer?.Stop();
        _pollTimer = null;
        StopEventSync();

        var pageCts = _pageCts;
        _pageCts = null;
        pageCts?.Cancel();

        CancelSessionOperations();
        TrustedEndpointIdentityChanged -= OpenCodePage_TrustedEndpointIdentityChanged;
        UnsubscribeAppSourceChanged();
        _recoveryOrigin = null;
        DetachConversationEvents();
        // The paused page's image lease is dead (page CTS cancelled); the resume refresh rebinds it.
        ResetConversationImages();
        ClearRetainedConversationViews();
        _conversationView.DetachViewport();
        ClearAgentSelector();
        _sessionRecoveryPanel.HideConfirm();
        _mutationEpoch++;
        _interactionBusy = false;
        RevokeMessageRefresh();
        _messageChainGeneration++;
        _isLoadingOlderMessages = false;
        _isLoadingMoreSessions = false;
        _statusRefreshRunning = false;
        // The view/window/cursors and source-owned client remain intact. Old requests have
        // cancelled tokens and old generations; Loaded installs fresh capabilities, not tabs.
    }

    private void ResumeCachedSource()
    {
        ResumeMessageBinding();
        if (_selectedSessionId is not null) _sessionCts = new CancellationTokenSource();
        _messageHistoryWorkflowOwner = null;
        _messageHistoryNeedsState = true; // The navigation gap may contain a revert/model boundary.
        BeginHomeSource();
        StartEventSync();
        BindComposer();
        if (_newSessionDraftActive) EnsureBlankPreferences();
        if (!_homeActive && !_newSessionDraftActive && _selectedSessionId is { } id)
            ConfigureAgentSelectorForSession(id);
        QueueAgentTreeRefresh();
        QueueChildInteractionDiscovery();
        RefreshRightPanelMetadata();
        _ = RefreshSessionsAsync();
        _ = RefreshMessagesAsync(); // Non-initial refresh retains the current reading position.
    }

    /// <summary>宿主窗口最终关闭；即使页面已离开 Frame 也必须调用。UI 线程、幂等。</summary>
    public void ShutdownPage()
    {
        if (_pageReleased) return;
        PublishTabsNow(); // Last look at the strip while it is intact (ignored after the shutdown save); written off-thread.
        _ = OpenCodeSavedTabsStore.Shared.FlushAsync();
        // Force pause even when Window.Closed precedes the native Unloaded notification.
        _pageReleased = true;
        PausePage();
        UnsubscribeComputerUse();
        SessionStateUi_Unloaded(this, new RoutedEventArgs());
        ResetHomeSource();
        _homeChromeTimer?.Stop();
        ResetAgentTree();
        ClearRightPanelCopyHint();
        StopDockMotion();
        if (_sidebarMotionSubscribed) Motion.FluentMotion.EnabledChanged -= Sidebars_MotionEnabledChanged;
        _sidebarMotionSubscribed = false;
        if (_wslQuickAccessSubscribed) _homeSettings.Changed -= WslQuickAccessSettingsChanged;
        _wslQuickAccessSubscribed = false;
        ResetWslQuickAccessHome();
        PageReleased?.Invoke(this, EventArgs.Empty);
        PageReleased = null;
        _source = null;
        _sourceRevision = 0;
        DisposeOwnClient();
        ClearSessionReturnContext();
        ClearAgentSelector();
        _conversationView.ClearMessages();
        _interactionsView.ClearAll();
        _sessionRecoveryPanel.HideConfirm();
        _sessionRecoveryPanel.HideEntry();
        _sessionItems.Clear();
        _lastIdleBySession.Clear();
        _workingSessions.Clear();
        ResetSessionPaginationState();
        ResetMessagePaginationState();
        foreach (var slot in _draftSlots.Values.ToArray()) ReleaseDraftSlot(slot);
        _createdDraftTransfers.Clear();
        _activeDraftSlot = null;
        _draftRecoverySlot = null;
        if (_composerController is { } controller) controller.DiscardDraft(controller.Snapshot.Token);
    }

    // ------------------------------------------------------------------
    // 来源绑定（App 发布 OpenCodePageSource；页面自持独立客户端）
    // ------------------------------------------------------------------

    /// <summary>来源与页面客户端是否就绪（未撤销）。</summary>
    private bool SourceReady => _source is { IsRevoked: false } && _client is not null;

    /// <summary>
    /// App 来源变化：事件仅提示重读 <c>App.CurrentOpenCodePageSource</c>；同引用同 Revision 的事件不触发任何重置。
    /// </summary>
    private void App_OpenCodeSourceChanged(object? sender, EventArgs e)
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(ApplyCurrentSource);
            return;
        }

        ApplyCurrentSource();
    }

    private void SubscribeAppSourceChanged()
    {
        try
        {
            if (Application.Current is App app)
            {
                app.OpenCodeSourceChanged += App_OpenCodeSourceChanged;
                app.OpenCodeRecoveryStatusChanged += App_OpenCodeRecoveryStatusChanged;
            }
        }
        catch
        {
            // 无 App 实例（设计器/测试宿主）：保持等待状态，不伪造来源。
        }
    }

    private void UnsubscribeAppSourceChanged()
    {
        try
        {
            if (Application.Current is App app)
            {
                app.OpenCodeSourceChanged -= App_OpenCodeSourceChanged;
                app.OpenCodeRecoveryStatusChanged -= App_OpenCodeRecoveryStatusChanged;
            }
        }
        catch
        {
        }
    }

    private void App_OpenCodeRecoveryStatusChanged(object? sender, EventArgs e)
    {
        if (_pageActive) UpdateConnectionStatus();
    }

    private static OpenCodePageSource? ReadAppSource()
    {
        try
        {
            return (Application.Current as App)?.CurrentOpenCodePageSource;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 重读 App 当前来源并按“引用 + Revision”判断代际：未变化则无操作；null/已撤销 → 立即失效
    /// （取消全部操作、增加来源与会话代际、释放自有客户端）并显示等待；新来源 → 失效旧代际后
    /// 创建本页自有客户端并加载会话。绝不读取设置/凭据、绝不匿名回退。
    /// </summary>
    private void ApplyCurrentSource()
    {
        if (!_pageActive)
        {
            return;
        }

        var source = ReadAppSource();
        if (ReferenceEquals(source, _source) && (source is null ? _client is null
            : !source.IsRevoked && source.Revision == _sourceRevision && _client is not null))
        {
            if (source is not null && _client is { } currentClient) _ = InitializeDesktopBridgeAsync(source, currentClient);
            return;
        }

        if (source is null || source.IsRevoked)
        {
            InvalidateForSourceChange(retireDraftSource: false);
            ShowSourceWaiting();
            return;
        }

        OpenCodeClient client;
        try
        {
            client = source.CreateClient();
        }
        catch (InvalidOperationException)
        {
            // 创建期间来源被撤销：按等待处理（换代事件会再次到达并重读）。
            InvalidateForSourceChange(retireDraftSource: false);
            ShowSourceWaiting();
            return;
        }

        // 创建后复核：来源仍是 App 当前来源且未被撤销，才把本页绑定切到该代际。
        if (source.IsRevoked || !ReferenceEquals(ReadAppSource(), source))
        {
            client.Dispose();
            InvalidateForSourceChange(retireDraftSource: false);
            ShowSourceWaiting();
            return;
        }

        InvalidateForSourceChange(retireDraftSource: _lastBoundSourceIdentity is not null
            && (_lastBoundSourceIdentity != source.Identity || !source.SharesDraftScope(_draftEpochSource)));
        _source = source;
        _sourceRevision = source.Revision;
        _lastBoundSourceIdentity = source.Identity;
        _client = client;
        _ = InitializeDesktopBridgeAsync(source, client);
        EnsureDraftSourceEpoch(source);
        BeginHomeSource();
        StartEventSync();
        BindComposer();
        if (_newSessionDraftActive) EnsureBlankPreferences();
        ShowWorkspace();
        BeginTabRestore(source); // Saved tabs of this server; the page is fully bound to the source by now.
        _ = ReadServerInfoAsync(); // B2 footer: once per installed source, never polled.
        _ = RefreshSessionsAsync();
        TryResumeSessionTab();
        _ = TryDrainNavigationQueueAsync();
    }

    /// <summary>
    /// 来源代际失效（null / 已撤销 / 安装新代际前）：取消页面级与会话级操作、增加来源与会话代际、
    /// 释放本页自有客户端、清空旧代际的会话选中与交互卡片；旧请求的迟到结果不会污染新代际。
    /// </summary>
    private void InvalidateForSourceChange(bool retireDraftSource = true)
    {
        InvalidateViewAcknowledgement();
        if (retireDraftSource)
        {
            _reconnectActiveTabSessionId = null;
            InvalidateDraftSourceEpoch();
        }
        else if (_source is not null)
        {
            RememberSessionTabForReconnect();
            SuspendDraftSlotForSourceGap();
        }
        ResetHomeSource();
        StopEventSync();
        _sourceGeneration++;
        ClearRetainedConversationViews();
        ClearSessionReturnContext();
        _pageGeneration++;
        _source = null;
        _sourceRevision = 0;
        _selectedSessionId = null;
        BindComposer();
        var pageCts = _pageCts;
        _pageCts = new CancellationTokenSource();
        pageCts?.Cancel();
        _sessionGeneration++;
        BindComposer();

        // 来源换代/撤销：view ACK 活动快照立即失效（尝试键保留，绝不重发结果未知的 POST）。
        InvalidateViewAcknowledgement();
        CancelSessionOperations();
        _mutationEpoch++;
        _interactionBusy = false;
        _sessionProtectionHint = false;
        _recoveryOrigin = null;

        _source = null;
        _sourceRevision = 0;
        DisposeOwnClient();

        _sessionItems.Clear();
        ResetSessionPaginationState();
        ResetMessagePaginationState();
        _sessionMissing = false;
        BindComposer();
        _pendingAckIds.Clear();

        _conversationView.ClearMessages();
        ClearAgentSelector();
        _interactionsView.ClearAll();
        _sessionRecoveryPanel.HideConfirm();
        _sessionRecoveryPanel.HideEntry();
        _lastIdleBySession.Clear();
        _workingSessions.Clear();
        PermissionBar.IsOpen = false;
        MessageBar.IsOpen = false;
        // 保存地址不是连接成功；仅新客户端收到真实服务响应后才标记 Connected。
        SetConnectionState(ConnectionState.Unknown);

        UpdateWaitingText();
        UpdateEmptyState();
        UpdateComposerButtons();
        UpdateInteractionsSection();
    }

    /// <summary>释放本页自持客户端（绝不释放 App monitor 的客户端）。</summary>
    private void DisposeOwnClient()
    {
        var client = _client;
        _client = null;
        BindComposer();
        client?.Dispose();
    }

    /// <summary>来源未就绪（App 尚未提供或已撤销）：显示等待面板；绝不使用匿名回退或自行读取凭据。</summary>
    private void ShowSourceWaiting()
    {
        if (_lastBoundSourceIdentity is not null)
        {
            ShowNotConfigured(SessionReconnectTitle, "已保留打开的标签和未发送草稿。连接恢复后将自动重新加载当前会话。");
            return;
        }
        ShowNotConfigured(
            "OpenCode 连接尚未就绪",
            "等待应用提供 OpenCode 连接（本页不再自行读取设置或凭据）。若已在设置中填写 openCode.baseUrl，稍候会自动加载；也可打开设置检查配置后返回本页。");
    }

    // ------------------------------------------------------------------
    // 会话列表
    // ------------------------------------------------------------------

    private async Task RefreshSessionsAsync()
    {
        if (!SourceReady || !_pageActive || !_hostWindowVisible)
        {
            return;
        }

        var client = _client;
        if (client is null)
        {
            return;
        }

        var generation = _pageGeneration;
        var catalogSource = _source;
        var catalogRevision = _sourceRevision;
        var catalogSourceGeneration = _sourceGeneration;
        bool OwnsCatalogRead() => _pageActive && generation == _pageGeneration && ReferenceEquals(client, _client)
            && catalogSource is { IsRevoked: false } && catalogSource.Revision == catalogRevision
            && ReferenceEquals(catalogSource, _source) && catalogRevision == _sourceRevision && catalogSourceGeneration == _sourceGeneration;
        if (_sessionCatalogRefreshTask is { IsCompleted: false } running)
        {
            var sameGeneration = _sessionCatalogRefreshGeneration == generation
                && ReferenceEquals(_sessionCatalogRefreshSource, catalogSource) && ReferenceEquals(_sessionCatalogRefreshClient, client);
            await running;
            if (sameGeneration) return;
            if (!SourceReady || !_hostWindowVisible || !OwnsCatalogRead()) return;
        }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _sessionCatalogRefreshTask = completion.Task;
        _sessionCatalogRefreshGeneration = generation;
        _sessionCatalogRefreshSource = catalogSource;
        _sessionCatalogRefreshClient = client;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_pageCts?.Token ?? CancellationToken.None,
            catalogSource?.RevocationToken ?? CancellationToken.None, _homeActive ? _homeLiveCancellation?.Token ?? CancellationToken.None : CancellationToken.None);
        var ct = linked.Token;
        SessionCatalogReadLease? flight = null;

        // 刷新开始即递增列表代际并暂停旧分页（隐藏旧游标、保留可见列表）：在途续页响应与该次
        // 刷新的旧首屏响应自此失效；仅当本次新首屏成功后才由 RestartSessionPagination 重建分页。
        var epoch = _sessionListEpoch;
        var homeReadAccepted = false;

        try
        {
            flight = await EnterSessionCatalogReadAsync(client, ct);
            if (flight is null || !OwnsCatalogRead()) return;
            epoch = BeginSessionRefresh();
            OpenCodeSessionsResponse response;
            try
            {
                response = await ReadLoadedSessionDepthAsync(client, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (OpenCodeApiException ex)
            {
                if (OwnsCatalogRead() && epoch == _sessionListEpoch)
                {
                    HandleApiException(ex, "会话列表");
                }

                return;
            }
            catch (OpenCodeTransportException)
            {
                if (OwnsCatalogRead() && epoch == _sessionListEpoch)
                {
                    SetConnectionState(ConnectionState.Failed);
                    ShowMessage(InfoBarSeverity.Error, "无法连接 OpenCode 服务", "会话列表加载失败；请确认服务地址与服务状态。");
                }

                return;
            }
            catch (OpenCodeTimeoutException)
            {
                if (OwnsCatalogRead() && epoch == _sessionListEpoch)
                {
                    SetConnectionState(ConnectionState.Failed);
                    ShowMessage(InfoBarSeverity.Error, "会话列表超时", "客户端 30 秒内未完成请求。");
                }

                return;
            }
            catch (OpenCodeProtocolException)
            {
                if (OwnsCatalogRead() && epoch == _sessionListEpoch)
                {
                    ShowMessage(InfoBarSeverity.Error, "响应不符合契约", "会话列表响应不符合已核实的 V2 契约。");
                }

                return;
            }

            // 并发刷新代际保护：页面/列表代际任一变化即丢弃本次响应，旧响应绝不覆盖新列表。
            if (ct.IsCancellationRequested || !OwnsCatalogRead() || epoch != _sessionListEpoch)
            {
                return;
            }

            SetConnectionState(ConnectionState.Connected);

            homeReadAccepted = true;
            var target = RebuildSessionList(response.Data ?? new List<OpenCodeSessionInfo>());
            AcceptHomeCatalogRefresh();
            _sessionCatalogStatusFlight = RefreshListedSessionStatusesAsync();
            RefreshSessionStateUi();
            // 新首屏成功：以本次响应的 cursor.next 重建分页；首屏空 data 视为正常结束
            // （即使携带 next 也不进入续页）。
            RestartSessionPagination((response.Data?.Count ?? 0) > 0 ? response.Cursor?.Next : null);
            if (target is not null)
            {
                await SwitchToSessionAsync(target);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (OwnsCatalogRead() && epoch == _sessionListEpoch)
            {
                ShowMessage(InfoBarSeverity.Error, "刷新会话失败", "发生未预期错误；请稍后重试。");
            }
        }
        finally
        {
            flight?.Dispose();
            completion.TrySetResult();
            if (ReferenceEquals(_sessionCatalogRefreshTask, completion.Task))
            {
                _sessionCatalogRefreshTask = null;
                _sessionCatalogRefreshSource = null;
                _sessionCatalogRefreshClient = null;
            }
            // Only the accepted refresh updates the Home projection.
            if (OwnsCatalogRead() && epoch == _sessionListEpoch)
            {
                _homeSessionsMessage = homeReadAccepted ? null : "会话列表暂未更新；已保留列表，稍后自动重试。";
                QueueHomeProjection();
                if (homeReadAccepted) TryResumeSessionTab();
            }
        }
    }

    /// <summary>
    /// 主会话（root）判定：session 与 Id 均非空，且 ParentId 严格为 null；
    /// 空字符串 ParentId 视为非法值，不当作 root（会话列表仅接纳 root）。
    /// </summary>
    private static bool IsRootSession(OpenCodeSessionInfo? session) =>
        session?.Id is { Length: > 0 } && session.ParentId is null;

    /// <summary>重建会话列表；返回需要切换到（并重新拉取消息）的会话 id（无则 null）。</summary>
    private string? RebuildSessionList(List<OpenCodeSessionInfo> sessions)
    {
        ApplySessionCatalogRead(sessions);
        OnSessionCatalogChanged();

        // A viewed session need not occur in the current catalog page.
        if (_selectedSessionId is { } selected)
            return !_homeActive && _sessionCts is null ? selected : null;

        if (!_homeActive && !_newSessionDraftActive && _reconnectActiveTabSessionId is null
            && _activeTabSessionId is null && !_draftRecoveryPending)
        {
            if (_sessionItems.Count > 0) return _sessionItems.Keys.First();
            ShowHomePage();
        }
        return null;
    }

    private void InsertSessionItemFirst(OpenCodeSessionInfo session)
    {
        if (!IsRootSession(session) || session.Id is not { Length: > 0 } id) return;
        AcceptArchivedSessionInfo(session);
        OnSessionCatalogChanged();
    }

    // Existing navigation callers may mirror an accepted root binding, never command a switch.
    private void SelectSessionItem(string sessionId)
    {
        if (_selectedSessionId == sessionId && TryGetSessionInfo(sessionId, out _))
            MirrorSessionSelection(sessionId, userInitiated: false);
    }

    private async Task SwitchToSessionAsync(string sessionId, SessionReturnTarget? returnTarget = null, Action? onBound = null, string? directory = null,
        bool forceDraftTransition = false)
    {
        if (!TryPrepareDraftSlotNavigation())
        {
            if (!forceDraftTransition) { RestoreDraftSlotTabSelection(); return; }
            ForceSuspendDraftSlot("会话已创建，但输入尚未完成同步。内容已只读保留，请先复制需要的内容；不会自动发送。");
        }
        if (string.IsNullOrWhiteSpace(directory)) directory = null;
        directory ??= KnownSessionDirectory(sessionId);
        if (IsSameMessageBinding(sessionId, directory) && _sessionCts is not null)
        {
            OnSessionContextSelected(sessionId);
            BindComposer();
            return;
        }

        var switchPerformance = BeginSessionSwitchPerformance();
        InvalidateViewAcknowledgement();
        ClearSessionReturnContext();
        _homeActive = false;
        _selectedSessionId = sessionId;
        _sessionMissing = false;
        _sessionGeneration++;
        BeginTranscriptSwitchMotion();
        BeginSessionMessageBinding(sessionId, directory);
        if (_conversationView.Children.Count > 0)
        {
            RevealTranscript(); // Retained window restored synchronously.
            QueueSessionSwitchFirstFrame();
        }
        BindComposer();
        onBound?.Invoke(); // Capture the new binding before refresh or externally observable callbacks.

        // 会话切换：view ACK 活动快照立即失效；新窗口 Apply 后再按新上下文重新尝试。
        InvalidateViewAcknowledgement();
        CancelSessionOperations();
        _sessionCts = new CancellationTokenSource();
        RestartSessionEventSync(sessionId);
        InstallSessionReturnContext(returnTarget);

        EnsureConversationImages();
        _interactionsView.ClearAll();
        // 切换会话即切换整会话恢复的归属：清除旧会话的提示、确认快照与确认面板（并复位面板忙碌态），
        // 防止旧确认残留被用于当前会话；即使面板异步回调迟到，也因快照绑定不符而不生效。
        _sessionProtectionHint = false;
        ConfigureAgentSelectorForSession(sessionId);
        _recoveryOrigin = null;
        _sessionRecoveryPanel.HideConfirm();
        _sessionRecoveryPanel.SetBusy(false, null);
        _mutationEpoch++;
        _interactionBusy = false;
        _pendingAckIds.Clear();
        PermissionBar.IsOpen = false;
        UpdateWaitingText();
        UpdateEmptyState();
        UpdateComposerButtons();
        UpdateInteractionsSection();

        RaiseSessionTracked(sessionId, OpenCodeSessionTrackReason.Selected);
        QueueChildInteractionDiscovery();
        RecordSessionSwitchPrelude(switchPerformance);
        await RefreshMessagesAsync(initial: true);
        if (!_firstMessagesLoading && IsCurrentSwitchPerformance(switchPerformance))
        {
            RevealTranscript(); // Loaded, failed or empty; a queued refresh reveals on accept.
            QueueSessionSwitchFirstFrame();
        }
    }

    private void CancelSessionOperations()
    {
        var cts = _sessionCts;
        _sessionCts = null;
        // 仅取消、不释放：在途操作可能仍持有该 token 的注册，取消后由 GC 回收。
        cts?.Cancel();
    }

    // ------------------------------------------------------------------
    // 消息刷新（定时 + 手动；不重叠、可取消、防旧响应污染）
    // ------------------------------------------------------------------

    private void StartPolling()
    {
        if (_pollTimer is null)
        {
            _pollTimer = DispatcherQueue.CreateTimer();
            _pollTimer.Interval = PollInterval;
            _pollTimer.IsRepeating = true;
            _pollTimer.Tick += PollTimer_Tick;
        }

        if (_hostWindowVisible) _pollTimer.Start();
    }

    private void PollTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        if (!_pageActive || !_hostWindowVisible || _isRefreshing)
        {
            return;
        }

        TryResumeSessionTab(); // A request can fail transiently even while the event feed stays healthy.
        // The public feed updates messages AND all listed sessions' activity. Reconnect refetches gaps.
        if (SourceReady && _eventCts is { IsCancellationRequested: false }
            && _eventReady?.Task.IsCompletedSuccessfully == true) return;

        QueueChildInteractionDiscovery();
        _ = RefreshMessagesAsync();
        _ = RefreshListedSessionStatusesAsync();
    }

    private async Task RefreshMessagesAsync(bool initial = false, bool forceFollow = false, bool explicitRefresh = false)
    {
        if (!SourceReady || _selectedSessionId is null || !_pageActive || _sessionMissing)
        {
            return;
        }

        var client = _client;
        if (client is null)
        {
            return;
        }

        if (_messageHistoryWorkflowOwner is not null) return; // No publication before the full send/handoff ends.
        if (_isRefreshing)
        {
            // 不重叠：标记一次补跑并保留本轮意图（首次加载/显式跟随不因排队丢失）。
            _refreshQueued = true;
            _refreshQueuedInitial |= initial;
            _refreshQueuedForceFollow |= forceFollow;
            _refreshQueuedExplicit |= explicitRefresh;
            return;
        }

        _isRefreshing = true;
        var generation = _sessionGeneration;
        var sessionId = _selectedSessionId;
        var historyRead = CaptureMessageHistoryRead(client, sessionId);
        var refreshOwner = new MessageRefreshOwner(historyRead);
        _messageRefreshOwner = refreshOwner;
        _messagesLoadError = null;
        if (!_messageWindowAccepted) _firstMessagesLoading = true;
        UpdateEmptyState();
        var ct = _sessionCts?.Token ?? CancellationToken.None;
        var reconciling = _eventReconciliationPending || _messageHistoryNeedsState;

        try
        {
            var eventReducer = _eventReducer;
            var eventVersion = eventReducer?.Version ?? 0;
            PrepareEventSnapshot(); // Buffered events drained here must win along with subsequent inflight events.
            OpenCodeSessionMessagesResponse response;
            Task<OpenCodeAuxiliarySnapshot?>? auxiliaryRead = null;
            int pageSize;
            try
            {
                // Start both reads in the same turn; state is still authoritative for publication.
                // A synchronous state correction may already invalidate the original read, in which
                // case only the corrected read below is sent. No network/state await precedes GET.
                using var speculativeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var boundaryRead = _messageHistoryNeedsState ? RefreshHistoryBoundaryAsync(historyRead, ct) : null;
                var messageRead = historyRead;
                pageSize = RefreshMessagePageSize(initial);
                var pendingMessages = IsCurrentMessageHistoryRead(messageRead)
                    ? StartMessageHistoryRead(messageRead,
                        new OpenCodeMessageQuery { Order = OpenCodeSessionOrders.Desc, Limit = pageSize }, speculativeCts.Token)
                    : null;
                auxiliaryRead = StartAuxiliaryRead(messageRead, ct);
                if (pendingMessages is not null)
                {
                    // State failure/correction can abandon this task. Observe late faults without
                    // awaiting a transport that ignores cancellation or touching the page/owner.
                    _ = pendingMessages.ContinueWith(static task => { _ = task.Exception; }, CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
                try
                {
                    if (boundaryRead is not null)
                    {
                        var refreshed = await boundaryRead;
                        if (refreshed is null) return;
                        historyRead = refreshed;
                        refreshOwner.Read = historyRead;
                        ct = _sessionCts?.Token ?? CancellationToken.None;
                    }
                    if (pendingMessages is null || messageRead != historyRead)
                    {
                        // Directory resolution/correction or rollback reset changes read identity.
                        // Never relabel an in-flight snapshot with the new directory/epoch.
                        speculativeCts.Cancel();
                        pageSize = RefreshMessagePageSize(initial); // The state read may have reset or restored rows.
                        pendingMessages = StartMessageHistoryRead(historyRead,
                            new OpenCodeMessageQuery { Order = OpenCodeSessionOrders.Desc, Limit = pageSize }, ct);
                        // Auxiliary endpoints take only sessionID, not directory. Resolving a
                        // formerly unknown directory does not change their source/epoch scope;
                        // an actual rollback/directory correction DOES retire that epoch.
                        if (auxiliaryRead is null || messageRead.Epoch != historyRead.Epoch)
                            auxiliaryRead = StartAuxiliaryRead(historyRead, ct);
                    }
                    response = await pendingMessages;
                }
                finally
                {
                    speculativeCts.Cancel();
                }
            }
            catch (OperationCanceledException)
            {
                SetMessageLoadFailure(refreshOwner);
                return;
            }
            catch (OpenCodeApiException ex)
            {
                SetMessageLoadFailure(refreshOwner);
                if (OwnsMessageRefresh(refreshOwner) && IsCurrentMessageHistoryRead(historyRead))
                {
                    OpenCodeSessionOpenLog.WriteRefreshFailure(ex, reconciling);
                    HandleApiException(ex, "消息刷新");
                }

                return;
            }
            catch (OpenCodeTransportException ex)
            {
                SetMessageLoadFailure(refreshOwner);
                if (OwnsMessageRefresh(refreshOwner) && IsCurrentMessageHistoryRead(historyRead))
                {
                    OpenCodeSessionOpenLog.WriteRefreshFailure(ex, reconciling);
                    SetConnectionState(ConnectionState.Failed);
                    ShowMessage(InfoBarSeverity.Error, "无法连接 OpenCode 服务", "消息刷新失败（本页会自动重试）。");
                }

                return;
            }
            catch (OpenCodeTimeoutException ex)
            {
                SetMessageLoadFailure(refreshOwner);
                if (OwnsMessageRefresh(refreshOwner) && IsCurrentMessageHistoryRead(historyRead))
                {
                    OpenCodeSessionOpenLog.WriteRefreshFailure(ex, reconciling);
                    SetConnectionState(ConnectionState.Failed);
                    ShowMessage(InfoBarSeverity.Error, "消息刷新超时", "客户端 30 秒内未完成本次请求（本页会自动重试）。");
                }

                return;
            }
            catch (OpenCodeProtocolException ex)
            {
                SetMessageLoadFailure(refreshOwner);
                if (OwnsMessageRefresh(refreshOwner) && IsCurrentMessageHistoryRead(historyRead))
                {
                    OpenCodeSessionOpenLog.WriteRefreshFailure(ex, reconciling);
                    ShowMessage(InfoBarSeverity.Error, "响应不符合契约", "消息响应不符合已核实的 V2 契约；已保留当前已渲染内容。");
                }

                return;
            }

            // 防旧 response 污染：会话已切换或页面已卸载时丢弃本次结果。
            if (!OwnsMessageRefresh(refreshOwner) || !IsCurrentMessageHistoryRead(historyRead))
            {
                return;
            }

            SetConnectionState(ConnectionState.Connected);
            var takenTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();

            // 阅读位置：以“追加前”的实时位置判定是否跟随（尊重用户在本次 await 期间的上翻）；
            // initial（会话首次完整加载）与 forceFollow（用户主动发送）显式定位底部；
            // 折叠工具/富文本、窗宽变化不经此路径，不触碰用户阅读位置。
            var atBottom = IsScrolledToBottom();
            var followBottom = initial || forceFollow || atBottom;
            var orderedMessages = OrderMessages(response.Data);
            // A same-session authoritative boundary read can reset the reducer without losing this
            // valid history read. Every event in that replacement reducer is newer than its reset.
            var mergeVersion = ReferenceEquals(eventReducer, _eventReducer) ? eventVersion : 0;
            orderedMessages = _eventReducer?.MergeSnapshot(orderedMessages, mergeVersion) ?? orderedMessages;
            ApplyRefreshedMessages(orderedMessages, response.Cursor?.Next, explicitRefresh, followBottom, forceFollow);
            if (!OwnsMessageRefresh(refreshOwner) || !IsCurrentMessageHistoryRead(historyRead)) return;
            // Kept rows were shown at the bottom when the switch began; a reader who has moved since is left there.
            if (_messageRefreshReconciled == true && !forceFollow && !atBottom && !_conversationView.IsFollowingBottom) followBottom = false;
            _firstMessagesLoading = false;
            _messagesResponseEmpty = response.Data is { Count: 0 } && orderedMessages.Count == 0;
            _messageWindowAccepted = true;
            _messagesLoadError = null;
            RecordMessageRefreshTiming(sessionId, initial, response.Timing, orderedMessages.Count, takenTimestamp,
                _messageRefreshApplyMs, DescribeKeptWindows(), _messageRefreshReconciled);
            RevealTranscript();
            QueueSessionSwitchFirstFrame();
            RetainHistoryChildEvidence(sessionId, MergeMessageHistory());
            var projectedWindow = ProjectMessageHistory(orderedMessages);
            ObserveExecutionState(sessionId, projectedWindow);

            // 最新窗口已成功 Apply（真实渲染窗口，非历史 prepend）：向 view ACK 入口提交该窗口与宿主
            // 用户注意（在屏且已激活）；按 (来源, 会话, 水位) 去重尝试一次，绝不额外 GET 水位。
            if (!OwnsMessageRefresh(refreshOwner) || !IsCurrentMessageHistoryRead(historyRead)) return;
            NotifyViewAcknowledgementRendered(projectedWindow, HostAttentionVisible);
            UpdateEmptyState();

            if (followBottom)
            {
                ScrollToBottom(animated: !(initial || forceFollow));
            }

            await TranscriptFirstFrame.ConfigureAwait(true);
            if (!OwnsMessageRefresh(refreshOwner) || !IsCurrentMessageHistoryRead(historyRead)) return;
            if (pageSize == FirstMessagePageSize) _ = LoadOlderMessagesAsync(grow: true); // Painted; now today's depth.
            if (initial) QueueTabPrefetch(); // And the other tabs, one at a time.
            if (auxiliaryRead is not null)
                await RefreshAuxiliaryAsync(auxiliaryRead, sessionId,
                    () => OwnsMessageRefresh(refreshOwner) && IsCurrentMessageHistoryRead(historyRead));
        }
        catch (Exception ex)
        {
            SetMessageLoadFailure(refreshOwner);
            if (OwnsMessageRefresh(refreshOwner) && IsCurrentMessageHistoryRead(historyRead))
            {
                OpenCodeSessionOpenLog.WriteRefreshFailure(ex, reconciling);
                ShowMessage(InfoBarSeverity.Error, "消息刷新失败", "发生未预期错误；已保留当前已渲染内容。");
            }
        }
        finally
        {
            if (ReferenceEquals(_messageRefreshOwner, refreshOwner))
            {
                _messageRefreshOwner = null;
                _isRefreshing = false;
                if (_refreshQueued)
                {
                    _refreshQueued = false;
                    var queuedInitial = _refreshQueuedInitial;
                    var queuedForceFollow = _refreshQueuedForceFollow;
                    var queuedExplicit = _refreshQueuedExplicit;
                    _refreshQueuedInitial = false;
                    _refreshQueuedForceFollow = false;
                    _refreshQueuedExplicit = false;
                    if (_pageActive && _selectedSessionId is not null && !_sessionMissing)
                    {
                        _ = RefreshMessagesAsync(queuedInitial, queuedForceFollow, queuedExplicit);
                    }
                }
            }
        }
    }

    /// <summary>待处理权限/表单卡片与 inbox 待投递跟踪；失败不影响消息刷新的连接状态。</summary>
    private Task<OpenCodeAuxiliarySnapshot?>? StartAuxiliaryRead(MessageHistoryRead read, CancellationToken ct)
    {
        Task<OpenCodeAuxiliarySnapshot?>? pending = null;
        read.Source?.TryExecute(ct, () =>
        {
            if (IsCurrentMessageHistoryRead(read)) pending = OpenCodeAuxiliarySnapshot.ReadAsync(read.Client, read.SessionId, ct);
        });
        // Boundary failure/correction can abandon these reads. Observe faults without awaiting
        // a stale transport or extending its authority to the replacement refresh.
        if (pending is not null)
            _ = pending.ContinueWith(static task => { _ = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return pending;
    }

    private async Task RefreshAuxiliaryAsync(Task<OpenCodeAuxiliarySnapshot?> pending, string sessionId, Func<bool> historyCurrent)
    {
        var snapshot = await pending;
        if (snapshot is null || !historyCurrent()) return;
        var permissions = snapshot.Permissions;
        var forms = snapshot.Forms;
        if (permissions is null)
        {
            // 获取失败：不推断“无等待”，保留现有卡片（提交前总会重新查询，陈旧展示不会导致误提交）。
            if (historyCurrent())
            {
                PermissionBar.IsOpen = false;
            }
        }

        if (!historyCurrent())
        {
            return;
        }

        if (permissions is not null)
        {
            // 待处理权限改由输入区遮罩逐个呈现（重设计 v3 §5）；提示条只保留给查询/提交错误。
            // 一次成功的查询仍关闭此前的错误提示（与原行为一致）。
            PermissionBar.IsOpen = false;
        }

        var externallyRemoved = _interactionsView.ApplyForSession(sessionId, permissions, forms);
        _ = externallyRemoved;
        if (_interactionBusy) _interactionsView.SetSubmitting(false, string.Empty, true, string.Empty);
        UpdateInteractionsSection();

        if (snapshot.Inbox is { } inbox)
        {
            if (!historyCurrent())
            {
                return;
            }

            // 排队条（重设计 v3 §9.1）：复用本次只读查询结果，不额外请求。
            _queuedInboxSessionId = sessionId;
            _queuedInbox = inbox;

            var stillPending = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in inbox)
            {
                if (item.Id is { Length: > 0 } id)
                {
                    stillPending.Add(id);
                }
            }

            // 已核实语义：条目仍出现在 inbox = 尚未投递；不再出现 = 已投递到时间线。
            _pendingAckIds.RemoveAll(id => !stillPending.Contains(id));
            UpdateWaitingText();
        }
    }

    /// <summary>把服务端返回的 order=desc（最新在前）反转为展示顺序（旧→新）。</summary>
    private static List<OpenCodeMessage> OrderMessages(List<OpenCodeMessage>? data)
    {
        var result = new List<OpenCodeMessage>();
        if (data is null)
        {
            return result;
        }

        for (var i = data.Count - 1; i >= 0; i--)
        {
            result.Add(data[i]);
        }

        return result;
    }

    // ------------------------------------------------------------------
    // 发送 / 停止
    // ------------------------------------------------------------------

    private async void SendStopButton_Click(object sender, RoutedEventArgs e)
    {
        // Flush observed input before choosing Send versus Stop, not merely in the send branch.
        // Clean empty drafts remain eligible for explicit Stop; held/composing input cannot route.
        if (!_pageActive || _composerView is null || !_composerView.PrepareSubmission() || HasPendingNativeAction()) return;
        // 单按钮：仅“无草稿且当前选中会话确有权威活动状态（包括其他终端）”执行停止；其余一律走发送
        // （空白输入由既有入口拒绝；Enter 路径同样不经过停止分支）。
        if (ShouldStopSelectedSession())
        {
            await InterruptSelectedSessionAsync();
            return;
        }

        RequestComposerSubmission();
    }

    /// <summary>
    /// 单按钮停止语义：无草稿、当前选中会话存在且处于本页已观察到的 Working（回合执行中）才成立；
    /// idle / Unknown / 无会话一律不成立——绝不凭推测假 Working，也绝不对非选中会话发起中断。
    /// </summary>
    private bool ShouldStopSelectedSession()
    {
        return _client is not null
            && !_sessionMissing
            && _pageActive
            && !_isSending
            && !_composerPickerPending
            && _messageHistoryWorkflowOwner is null
            && NativeSendStopDisplayAllowed()
            && _selectedSessionId is { } selected
            && _composerController is not null
            && !GetComposerSnapshot().HasDraft
            && !GetComposerSnapshot().IsBusy
            && IsComposerSessionWorking(selected);
    }


    /// <summary>
    /// 中断当前选中会话（单按钮停止分支）：只捕获点击时的选中会话 ID，绝不涉及根会话/家族/其他会话；
    /// 转述已核实的 interrupted 结果；回复丢失时读取一次前台执行状态，绝不自动重发。
    /// </summary>
    private async Task InterruptSelectedSessionAsync(bool childStop = false)
    {
        if (!SourceReady || _composerView is null || (childStop ? !CanStopChildSession()
            : !ShouldStopSelectedSession() || !_composerView.PrepareSubmission()))
        {
            return;
        }

        var client = _client;
        var binding = _composerBinding;
        if (client is null || binding is null || _composerController is null)
        {
            return;
        }

        var sessionId = binding.SessionId;
        if (!string.Equals(sessionId, _selectedSessionId, StringComparison.Ordinal)) return;
        var historyEpoch = _messageHistoryEpoch;
        var activityVersion = _liveStatusVersion;
        var submitted = _composerController.Snapshot.Token;
        var input = _composerView.InputEvidence;
        if (!childStop && !input.IsClean) return;
        using var cancellation = CreateOperationToken(binding.Source);
        var ct = cancellation.Token;
        _isSending = true;
        var owner = BeginLocalAgentSubmission();
        bool Owns() => OwnsComposerSubmission(binding, owner);
        bool CanStart() => Owns() && historyEpoch == _messageHistoryEpoch
            && _messageHistoryWorkflowOwner is null && IsComposerSessionWorking(sessionId);
        var operationId = Guid.NewGuid();
        var fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(sessionId + ":" + binding.Revision + ":" + historyEpoch)));
        SendStopButton.IsEnabled = false;
        RefreshChildStopButton();
        OpenCodeInteractionGate.Lease? interruptLease = null;
        try
        {
            var lease = interruptLease = await OpenCodeInteractionGate.Shared.EnterAsync(binding.Source.Identity, sessionId, ct);
            if (!CanStart() || !lease.CanControlSession()) return;
            Task<bool>? pending = null;
            binding.Source.TryExecute(ct, () =>
            {
                if (CanStart() && !HasPendingNativeAction() && (childStop ? IsChildComposerSession : _composerController.Snapshot.Token == submitted
                    && OpenCodeComposerInputEvidence.StillCurrent(input, _composerView.InputEvidence)
                    && !_composerController.Snapshot.HasDraft && !_isComposing)
                    && lease.CanControlSession())
                {
                    var protectedMutation = false;
                    BeginComposerInterruptProtection(lease, operationId, fingerprint, ref protectedMutation);
                    if (!protectedMutation) return;
                    pending = client.InterruptGuardedAsync(sessionId, start => { start(); return true; }, ct);
                }
            });
            if (pending is null) return;
            var interrupted = await pending;
            // A verified response settles its original source-owned operation, even if the page has moved.
            binding.Source.TryExecute(CancellationToken.None, () =>
            {
                lease.CompleteSessionControl(operationId, NotificationInteractionStatus.Succeeded);
            });
            lease.Dispose();
            interruptLease = null;
            if (!Owns() || binding.Source.IsRevoked)
            {
                return;
            }

            SetConnectionState(ConnectionState.Connected);

            // 只转述服务端已核实的返回语义，不推断执行状态。
            if (childStop) Motion.ActionFeedback.Success(ChildStopButton, interrupted ? "服务端确认已中断当前执行" : "服务端报告当前空闲");
            else Motion.ActionFeedback.Success(SendStopButton, interrupted ? "服务端确认已中断当前执行" : "服务端报告当前空闲");

            await RefreshMessagesAsync();
        }
        catch (OperationCanceledException)
        {
        }
        catch (OpenCodeSessionControlException ex)
        {
            if (ex.VerifiedPreEffect && interruptLease is { } lease)
            {
                binding.Source.TryExecute(CancellationToken.None, () =>
                {
                    if (lease.GetSessionControlProtection() is { } protection
                        && protection.OperationId == operationId && protection.Kind == SessionControlKind.Interrupt)
                        lease.CompleteSessionControl(operationId, NotificationInteractionStatus.Failed);
                });
            }
            if (ex.VerifiedPreEffect && Owns() && !binding.Source.IsRevoked)
                HandleApiException(new OpenCodeApiException(ex.StatusCode, null, null, "Session interrupt request failed."), "中断");
        }
        catch (OpenCodeApiException ex)
        {
            if (interruptLease?.GetSessionControlProtection() is null && Owns() && !binding.Source.IsRevoked)
            {
                HandleApiException(ex, "中断");
            }
        }
        catch (OpenCodeTransportException)
        {
            if (Owns() && !binding.Source.IsRevoked)
                SetConnectionState(ConnectionState.Failed);
        }
        catch (OpenCodeTimeoutException)
        {
        }
        catch (OpenCodeProtocolException)
        {
        }
        catch (Exception)
        {
            if (interruptLease?.GetSessionControlProtection() is null && Owns() && !binding.Source.IsRevoked)
            {
                ShowMessage(InfoBarSeverity.Error, "中断失败", "发生未预期错误。");
            }
        }
        finally
        {
            try
            {
                if (interruptLease is { } lease)
                {
                    var recovery = await SettleInterruptReplyAsync(lease, binding, operationId);
                    if (recovery is not null && Owns())
                        ShowSessionOperationRecovery(new(binding.Source, binding.Revision, sessionId, owner), recovery, activityVersion);
                }
            }
            finally
            {
                interruptLease?.Dispose();
                if (EndLocalAgentSubmission(owner))
                {
                    _isSending = false;
                    if (_pageActive) UpdateComposerButtons();
                }
            }
        }
    }

    // ------------------------------------------------------------------
    // 权限 / 表单交互（提交前重新查询、指纹校验；结果未知不自动重发）
    // ------------------------------------------------------------------

    /// <summary>捕获的会话上下文是否仍然有效：页面存活、会话代际未变、客户端实例未变。</summary>
    private bool IsCurrentSession(int generation, OpenCodeClient client)
        => _pageActive && generation == _sessionGeneration && ReferenceEquals(client, _client);

    /// <summary>action 内使用的纯字段比较：只比较本页捕获的字段，不访问 App、不取来源锁。</summary>
    private bool IsCurrentBindingFields(OpenCodePageSource source, long revision, int sourceGeneration,
        OpenCodeClient client, int sessionGeneration)
        => _pageActive
        && ReferenceEquals(source, _source)
        && revision == _sourceRevision
        && sourceGeneration == _sourceGeneration
        && ReferenceEquals(client, _client)
        && sessionGeneration == _sessionGeneration;

    /// <summary>完整绑定复核（含来源未撤销）；只允许在 action 之外调用。</summary>
    private bool IsCurrentBinding(OpenCodePageSource source, long revision, int sourceGeneration,
        OpenCodeClient client, int sessionGeneration)
        => IsCurrentBindingFields(source, revision, sourceGeneration, client, sessionGeneration) && !source.IsRevoked;

    /// <summary>await 后的统一复核：cancellation 或任一绑定分量变化即为丢失。</summary>
    private bool BindingLost(OpenCodePageSource source, long revision, int sourceGeneration,
        OpenCodeClient client, int sessionGeneration, CancellationToken ct)
        => ct.IsCancellationRequested || !IsCurrentBinding(source, revision, sourceGeneration, client, sessionGeneration);

    /// <summary>操作令牌：来源撤销 + 页面 + 会话；任一取消即取消（每入口独立创建并释放）。</summary>
    private CancellationTokenSource CreateOperationToken(OpenCodePageSource source)
        => CancellationTokenSource.CreateLinkedTokenSource(
            source.RevocationToken,
            _pageCts?.Token ?? CancellationToken.None,
            _sessionCts?.Token ?? CancellationToken.None);

    /// <summary>
    /// 经来源 TryExecute 起发一次读取（GET）：action 内复核捕获上下文后调用 read 并取得 Task；
    /// 返回 false 表示来源已撤销/已取消或上下文已变化——未起发任何请求。
    /// </summary>
    private bool TryStartRead<T>(OpenCodePageSource source, long revision, int sourceGeneration,
        OpenCodeClient client, int sessionGeneration, CancellationToken ct, Func<Task<T>> read, out Task<T>? task)
    {
        Task<T>? started = null;
        if (!source.TryExecute(ct, () =>
        {
            if (!IsCurrentBindingFields(source, revision, sourceGeneration, client, sessionGeneration))
            {
                return;
            }

            started = read();
        }))
        {
            task = null;
            return false;
        }

        task = started;
        return started is not null;
    }

    /// <summary>
    /// 单条未知解除（affectsSession:false，绝不动会话级保护）：经来源 TryExecute 原子化执行；
    /// 返回 false 表示未执行（来源已撤销/已取消/上下文变化或保护状态已变化）。
    /// </summary>
    private bool TryResolveUnknown(OpenCodePageSource source, long revision, int sourceGeneration,
        OpenCodeClient client, int sessionGeneration, CancellationToken ct,
        OpenCodeInteractionGate.Lease lease, string id, NotificationNavigationKind kind, bool allowRetry)
        => TryResolve(source, revision, sourceGeneration, client, sessionGeneration, ct,
            () => lease.ResolveUnknown(id, kind, allowRetry, affectsSession: false));

    /// <summary>整会话来源键解除：精确来源键 + Permission + 仍为 unknown 的校验由 gate 执行。</summary>
    private bool TryResolveSessionUnknown(OpenCodePageSource source, long revision, int sourceGeneration,
        OpenCodeClient client, int sessionGeneration, CancellationToken ct,
        OpenCodeInteractionGate.Lease lease, string id, NotificationNavigationKind kind, bool allowRetry)
        => TryResolve(source, revision, sourceGeneration, client, sessionGeneration, ct,
            () => lease.ResolveSessionUnknown(id, kind, allowRetry));

    private bool TryResolve(OpenCodePageSource source, long revision, int sourceGeneration,
        OpenCodeClient client, int sessionGeneration, CancellationToken ct, Action resolve)
    {
        try
        {
            return source.TryExecute(ct, () =>
            {
                if (!IsCurrentBindingFields(source, revision, sourceGeneration, client, sessionGeneration))
                {
                    return;
                }

                resolve();
            });
        }
        catch (InvalidOperationException)
        {
            // 保护状态已变化（如会话级保护需要整会话恢复）：未执行任何解除。
            ShowMessage(InfoBarSeverity.Warning, "保护状态已变化", "未执行解除；请重新核对当前状态后再试。");
            return false;
        }
    }

    /// <summary>
    /// 非 unknown 的 lease 结果写入（Expired / Failed / Succeeded）：仅在捕获来源的 TryExecute 私锁内、
    /// 且完整绑定字段一致时才调用 <c>lease.CompleteMutation</c>；返回 false 表示 action 未被调用、
    /// 绑定已失效或 gate 已拒绝写入——此时旧 lease 一律保持 OutcomeUnknown（绝不写
    /// Failed / Expired / Succeeded，绝不自动解锁）。completed 只在真正写入后为 true，action 早退不算写入。
    /// action 内不取 App 锁、不做 UI、不 await。
    /// </summary>
    private bool TryCompleteMutation(OpenCodePageSource source, long revision, int sourceGeneration,
        OpenCodeClient client, int sessionGeneration, CancellationToken ct,
        OpenCodeInteractionGate.Lease lease, NotificationInteractionStatus status)
    {
        var completed = false;
        try
        {
            source.TryExecute(ct, () =>
            {
                if (!IsCurrentBindingFields(source, revision, sourceGeneration, client, sessionGeneration))
                {
                    return;
                }

                lease.CompleteMutation(status);
                completed = true;
            });
        }
        catch (InvalidOperationException)
        {
            // gate 无进行中的 mutation 或状态已变化：未写入任何结果。
            return false;
        }

        return completed;
    }

    private static bool ContainsRequest(IReadOnlyList<OpenCodePermissionRequest> permissions, string requestId)
    {
        foreach (var permission in permissions)
        {
            if (string.Equals(permission?.Id, requestId, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>提交/查询忙碌态：同时作用于交互卡片与整会话恢复面板。</summary>
    private void SetInteractionBusy(bool isForm, string id, bool busy, string label)
    {
        _interactionsView.SetSubmitting(isForm, id, busy, label);
        _sessionRecoveryPanel.SetBusy(busy, label);
    }

    /// <summary>移除一个由本页操作结算的交互卡片（G1：正常完成回答/权限决定后不再显示瞬态“服务器已接收…”提示条；真正错误仍走 ShowMessage）。</summary>
    private void SettleInteraction(bool isForm, string id, string title, string message)
    {
        _ = title;
        _ = message;
        _interactionsView.RemoveSettled(isForm, id);
        UpdateInteractionsSection();
    }

    private void UpdateInteractionsSection()
    {
        RefreshComposerView(); // Shared gate has no change event; this path also runs after polling/settlement.
        // 权限请求改由输入区遮罩逐个呈现（重设计 v3 §5）；交互面板只统计其余条目（表单等）。
        var count = Math.Max(0, _interactionsView.Count - SyncComposerOverlays());
        RefreshChildComposerVisibility();
        InteractionsHeader.Text = count > 0 ? "待处理交互（" + count + "）" : "会话交互恢复";

        if (!_sessionRecoveryPanel.IsShowingConfirm)
        {
            // 入口不再常驻：仅在当前有效 source/session 下，向 gate 做一次只读探查（不创建状态、不阻塞）。
            // 探查成功才据实更新本地提示；探查失败（mutex 忙/标识非法）保留已有提示，绝不解释为“无保护”。
            // 因此切走再切回、或由 toast 产生的保护也能被重新发现，不依赖可能丢失的本地提示。
            if (SourceReady && _pageActive && _selectedSessionId is not null && !_sessionMissing)
            {
                var identity = _source!.Identity;
                var recoverySessionId = IsInteractionSession(_sessionRecoveryTargetId) ? _sessionRecoveryTargetId! : _selectedSessionId;
                if (OpenCodeInteractionGate.Shared.TryPeekSessionProtection(identity, recoverySessionId, out var protection))
                {
                    _sessionProtectionHint = protection is not null;
                    if (protection is null) _sessionRecoveryTargetId = null;
                }

                if (_sessionProtectionHint)
                {
                    _sessionRecoveryPanel.ShowEntry(
                        "此前有一次“拒绝”的结果未知，可能已影响本会话其他待处理请求。点击可核对并解除（不会自动重发）。");
                }
                else
                {
                    _sessionRecoveryPanel.HideEntry();
                }
            }
            else
            {
                _sessionRecoveryPanel.HideEntry();
            }
        }

        // 先完成入口显隐，再按最终 IsShowing 与卡片数统一决定父容器可见性（避免首次显示时祖先仍 Collapsed）。
        InteractionsSection.Visibility = count > 0 || _sessionRecoveryPanel.IsShowing
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    /// <summary>重新查询失败（非 404/409）：不发送任何提交，保留现有卡片。</summary>
    private void ShowQueryFailure(string operation, OpenCodeException ex)
    {
        if (ex is OpenCodeApiException api)
        {
            ShowMessage(InfoBarSeverity.Error, "重新查询失败", DescribeApiError(api, operation));
        }
        else if (ex is OpenCodeTimeoutException)
        {
            ShowMessage(InfoBarSeverity.Error, "重新查询超时", "客户端 30 秒内未完成重新查询；未发送后续提交。");
        }
        else if (ex is OpenCodeProtocolException)
        {
            ShowMessage(InfoBarSeverity.Error, "响应不符合契约", "重新查询响应不符合已核实的 V2 契约；未发送后续提交。");
        }
        else
        {
            ShowMessage(InfoBarSeverity.Error, "无法连接 OpenCode 服务", "重新查询失败；未发送后续提交。");
        }
    }

    private static string DecisionLabel(string decision) => decision switch
    {
        OpenCodePermissionDecisions.Once => "允许一次",
        OpenCodePermissionDecisions.Always => "始终允许",
        OpenCodePermissionDecisions.Reject => "拒绝",
        _ => decision,
    };

    private static string DecisionBusyLabel(string decision) => decision switch
    {
        OpenCodePermissionDecisions.Once => "正在提交“允许一次”…",
        OpenCodePermissionDecisions.Always => "正在提交“始终允许”…",
        OpenCodePermissionDecisions.Reject => "正在提交“拒绝”…",
        _ => "正在提交…",
    };

    /// <summary>
    /// 提交权限决定：先按 id 重新查询 pending，指纹不一致则不提交并刷新卡片；
    /// 仅服务端 204 视为成功；404/409 视为过期；400/401/403 视为被拒绝；
    /// 其余状态、超时、连接中断与非 204 的 2xx 一律按“结果未知”处理，绝不自动重发。
    /// 全流程绑定捕获的来源（引用 + Revision + 来源代际）与页面/会话代际；GET、Begin+起发与
    /// 结果应用都在捕获来源的 TryExecute 私锁内复核后执行，来源撤销先赢时零起发。
    /// </summary>
    private async Task SubmitPermissionDecisionAsync(OpenCodePermissionRequest displayed, string decision)
    {
        var source = _source;
        var client = _client;
        var sessionId = displayed.SessionId;
        if (source is null || client is null || sessionId is null || !_pageActive || _sessionMissing
            || _interactionBusy || source.IsRevoked)
        {
            return;
        }

        var requestId = displayed.Id ?? string.Empty;
        if (requestId.Length == 0
            || !IsInteractionSession(sessionId)
            || decision is not (OpenCodePermissionDecisions.Once
                or OpenCodePermissionDecisions.Always
                or OpenCodePermissionDecisions.Reject))
        {
            return;
        }

        var revision = _sourceRevision;
        var sourceGeneration = _sourceGeneration;
        var generation = _sessionGeneration;
        var epoch = _mutationEpoch;
        using var operationCts = CreateOperationToken(source);
        var ct = operationCts.Token;
        var isReject = decision == OpenCodePermissionDecisions.Reject;

        _interactionBusy = true;
        SetInteractionBusy(false, requestId, true, DecisionBusyLabel(decision));
        OpenCodeInteractionGate.Lease? lease = null;
        try
        {
            var gate = await EnterGateAsync(source, revision, sourceGeneration, client, sessionId, generation, ct);
            if (gate.Cancelled)
            {
                return;
            }

            lease = gate.Lease;
            if (!gate.Ok || lease is null)
            {
                ShowMessage(InfoBarSeverity.Error, "共享仲裁不可用", gate.Error ?? "无法进入共享交互仲裁；未提交。");
                return;
            }

            var activeLease = lease!;

            if (activeLease.GetProtectionStatus(requestId, NotificationNavigationKind.Permission) is { } protection)
            {
                HandleProtectedPermissionAtSubmit(requestId, protection, activeLease.GetSessionProtection() is not null);
                return;
            }

            if (!TryStartRead(source, revision, sourceGeneration, client, generation, ct,
                    () => client.GetPendingPermissionAsync(sessionId, requestId, ct), out var freshTask))
            {
                // 来源已撤销/已取消或上下文已变化：未起发任何请求。
                return;
            }

            OpenCodePermissionRequest fresh;
            try
            {
                // 提交前重新查询 pending：绝不把旧快照当作授权依据。
                fresh = await freshTask!;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (OpenCodeApiException ex) when (ex.StatusCode is 404 or 409)
            {
                if (IsCurrentBinding(source, revision, sourceGeneration, client, generation))
                {
                    SettleInteraction(false, requestId, "权限请求已过期",
                        "该权限请求已不存在或已处理（HTTP " + ex.StatusCode + "）；已从列表移除，未发送决定。");
                }

                return;
            }
            catch (OpenCodeException ex)
            {
                if (IsCurrentBinding(source, revision, sourceGeneration, client, generation))
                {
                    ShowQueryFailure("权限重新查询", ex);
                }

                return;
            }

            if (BindingLost(source, revision, sourceGeneration, client, generation, ct))
            {
                return;
            }

            if (!string.Equals(
                    OpenCodeInteractionFingerprint.ForPermission(fresh),
                    OpenCodeInteractionFingerprint.ForPermission(displayed),
                    StringComparison.Ordinal))
            {
                // 范围变化：不提交旧决定，刷新卡片让用户重新确认。
                _interactionsView.ReplacePermission(fresh);
                ShowMessage(InfoBarSeverity.Warning, "权限请求已变化",
                    "服务端返回的权限范围与显示时不同；已刷新卡片，请核对后重新决定。");
                return;
            }

            // 唯一一次 mutation：action 内复核捕获上下文 → BeginMutation → 仅“起发”客户端调用；
            // 退出 source 私锁后才 await（Revoke 与起发同锁线性化）。
            Task? mutationTask = null;
            var began = false;
            var started = false;
            try
            {
                var executed = source.TryExecute(ct, () =>
                {
                    if (!IsCurrentBindingFields(source, revision, sourceGeneration, client, generation))
                    {
                        return;
                    }

                    // Reject 会结算同会话其他 pending：整个会话进入未知保护，直至显式整会话恢复。
                    activeLease.BeginMutation(requestId, NotificationNavigationKind.Permission, affectsSession: isReject);
                    began = true;
                    mutationTask = client.ReplyPermissionAsync(sessionId, fresh, decision, message: null, cancellationToken: ct);
                    started = true;
                });

                if (!executed || !started || mutationTask is null)
                {
                    // 来源已撤销/已取消或上下文已变化：未起发 mutation，也绝不调用 CompleteMutation。
                    return;
                }
            }
            catch (InvalidOperationException)
            {
                // 与通知入口竞争：保护已生效，绝不重发。
                _interactionsView.MarkPermissionBlocked(requestId,
                    "共享仲裁保护已生效（另一入口正在处理或结果未知）；未发送决定，请点击“重新查询状态”核实。");
                ShowMessage(InfoBarSeverity.Warning, "共享仲裁保护生效", "另一入口正在处理该请求或结果未知；本页未提交。");
                return;
            }

            try
            {
                // 使用刚查询的 DTO；成功仅当 204（客户端强制），绝不自动重试。
                await mutationTask;
            }
            catch (OperationCanceledException)
            {
                if (began)
                {
                    // 决定可能已送出：保留 OutcomeUnknown 保护，绝不自动重发。
                    activeLease.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown);
                    HandleUnknownPermissionOutcome(source, revision, sourceGeneration, client, generation,
                        requestId, decision, "已取消（决定可能已送出）");
                }

                return;
            }
            catch (OpenCodeApiException ex)
            {
                if (ex.StatusCode is not (404 or 409 or 400 or 401 or 403))
                {
                    // 其他状态无法确认是否已应用：按“结果未知”处理，不自动重发。
                    if (began)
                    {
                        activeLease.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown);
                    }

                    HandleUnknownPermissionOutcome(source, revision, sourceGeneration, client, generation,
                        requestId, decision, "HTTP " + ex.StatusCode);
                    return;
                }

                // 明确结局（过期 / 被拒绝）：仅在捕获绑定仍完整一致时写入；绑定失效、来源撤销或取消
                // 一律不写 Failed/Expired，旧 lease 保持 OutcomeUnknown（绝不误删记录、绝不误清会话保护）。
                var completed = began && TryCompleteMutation(source, revision, sourceGeneration, client, generation, ct,
                    activeLease, ex.StatusCode is 404 or 409
                        ? NotificationInteractionStatus.Expired
                        : NotificationInteractionStatus.Failed);
                if (!completed)
                {
                    return;
                }

                if (ex.StatusCode is 404 or 409)
                {
                    if (isReject)
                    {
                        // 明确结局已清除会话保护标记：同步移除恢复入口。
                        _sessionProtectionHint = false;
                    }

                    SettleInteraction(false, requestId, "权限请求已过期",
                        "该权限请求已不存在或已处理（HTTP " + ex.StatusCode + "）；决定未提交。");
                    UpdateInteractionsSection();
                }
                else
                {
                    if (isReject)
                    {
                        _sessionProtectionHint = false;
                        UpdateInteractionsSection();
                    }

                    ShowMessage(InfoBarSeverity.Error, "权限决定被拒绝",
                        DescribeApiError(ex, "权限决定") + "决定未提交，可核对后重试。");
                }

                return;
            }
            catch (OpenCodeTransportException)
            {
                if (began)
                {
                    activeLease.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown);
                }

                HandleUnknownPermissionOutcome(source, revision, sourceGeneration, client, generation,
                    requestId, decision, "连接中断");
                return;
            }
            catch (OpenCodeTimeoutException)
            {
                if (began)
                {
                    activeLease.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown);
                }

                HandleUnknownPermissionOutcome(source, revision, sourceGeneration, client, generation,
                    requestId, decision, "超时");
                return;
            }
            catch (OpenCodeProtocolException)
            {
                // 非 204 的 2xx：服务端已响应但未按契约明确成功，结果不可确认。
                if (began)
                {
                    activeLease.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown);
                }

                HandleUnknownPermissionOutcome(source, revision, sourceGeneration, client, generation,
                    requestId, decision, "响应不符合契约");
                return;
            }

            if (!began || !TryCompleteMutation(source, revision, sourceGeneration, client, generation, ct,
                    activeLease, NotificationInteractionStatus.Succeeded))
            {
                // 提交期间来源换代/会话切换/来源撤销：结果不归属当前代际；旧 lease 保持 OutcomeUnknown，
                // 不更新 UI、绝不自动重发。
                return;
            }

            SettleInteraction(false, requestId, "权限决定已提交",
                "服务端已明确接受（HTTP 204）：" + DecisionLabel(decision) + "。");
            if (isReject)
            {
                // 拒绝会连带处理本会话其他 pending：其消失不再单独提示（是否仍在待处理以重新查询为准）。
                _sessionProtectionHint = false;
                UpdateInteractionsSection();
                HandleRejectSideEffects(generation, client, requestId, invalidateOthers: false, owningSessionId: sessionId);
            }

            await RefreshMessagesAsync();
        }
        catch (Exception)
        {
            if (IsCurrentBinding(source, revision, sourceGeneration, client, generation))
            {
                ShowMessage(InfoBarSeverity.Error, "权限操作失败", "发生未预期错误；未自动重发。");
            }
        }
        finally
        {
            // 已 Begin 但未 Complete 的 mutation 由 gate 保留为 OutcomeUnknown（绝不自动解锁）。
            lease?.Dispose();
            if (epoch == _mutationEpoch)
            {
                _interactionBusy = false;
                SetInteractionBusy(false, requestId, false, string.Empty);
            }
        }
    }

    /// <summary>
    /// 进入共享交互仲裁：返回 (Ok, Cancelled, Lease, Error)。
    /// <para>一律 fail-closed：等待租约期间来源（引用 + Revision + 来源代际）/ 会话 / client 任一变化，
    /// 均返回 <c>Ok=false</c> 且 <c>Lease=null</c>——绝不返回 <c>Ok=true</c> 且 <c>Lease=null</c>，
    /// 从而杜绝“无租约即允许 POST/DELETE”。身份取自捕获来源的 <see cref="OpenCodePageSource.Identity"/>；
    /// 静态身份提示（旧 SetTrustedEndpointIdentity）绝不参与授权。</para>
    /// </summary>
    private async Task<(bool Ok, bool Cancelled, OpenCodeInteractionGate.Lease? Lease, string? Error)> EnterGateAsync(
        OpenCodePageSource source, long revision, int sourceGeneration, OpenCodeClient client,
        string sessionId, int generation, CancellationToken cancellationToken)
    {
        OpenCodeInteractionGate.Lease lease;
        try
        {
            lease = await OpenCodeInteractionGate.Shared.EnterAsync(source.Identity, sessionId, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return (false, true, null, null);
        }
        catch (ArgumentException)
        {
            return (false, false, null, "来源或会话标识非法；未进入共享仲裁。");
        }
        catch (InvalidOperationException)
        {
            return (false, false, null, "共享仲裁容量已满（fail-closed）；请在应用侧处理后重试。");
        }

        // 等待租约期间来源可能撤销/换代、页面可能切换会话或重建客户端：任一变化一律拒绝提交。
        if (sessionId != _selectedSessionId)
        {
            try
            {
                if (!IsInteractionSession(sessionId) || _selectedSessionId is not { } selected
                    || !TryStartRead(source, revision, sourceGeneration, client, generation, cancellationToken,
                        () => OpenCodeSessionAncestry.IsAncestorAsync(client, sessionId, selected, cancellationToken), out var ancestry)
                    || !await ancestry!)
                {
                    lease.Dispose();
                    return (false, false, null, "无法确认交互请求属于当前会话的子会话；未发送任何决定。");
                }
            }
            catch (OperationCanceledException)
            {
                lease.Dispose();
                return (false, true, null, null);
            }
        }
        if (!IsCurrentBinding(source, revision, sourceGeneration, client, generation))
        {
            lease.Dispose();
            return (false, false, null, "等待共享仲裁期间来源或会话已变化；已拒绝提交（fail-closed），未发送任何请求。");
        }

        return (true, false, lease, null);
    }

    /// <summary>提交时发现该权限请求已受共享保护：绝不重复提交，按保护状态给出明确处置。</summary>
    private void HandleProtectedPermissionAtSubmit(string requestId, NotificationInteractionStatus protection, bool sessionProtected)
    {
        switch (protection)
        {
            case NotificationInteractionStatus.OutcomeUnknown:
                if (sessionProtected)
                {
                    // 整会话保护（拒绝结果未知）：单卡入口不适用，指向专门恢复入口。
                    _sessionRecoveryTargetId = GetInteractionSession(false, requestId);
                    _sessionProtectionHint = true;
                    UpdateInteractionsSection();
                    _interactionsView.MarkPermissionBlocked(requestId,
                        "共享仲裁保护：本会话存在“拒绝结果未知”的整会话保护；未重复提交，请在“整会话恢复”中核对处理。");
                    ShowMessage(InfoBarSeverity.Warning, "本会话受整会话保护",
                        "此前“拒绝”的结果未知，本会话其他请求暂不能提交；请在“整会话恢复”入口核对处理。");
                }
                else
                {
                    _interactionsView.MarkPermissionBlocked(requestId,
                        "共享仲裁保护：结果未知（可能已由通知入口提交，或此前提交结果不确定）；未重复提交，请点击“重新查询状态”核实。");
                    ShowMessage(InfoBarSeverity.Warning, "该请求受共享保护",
                        "另一入口可能已提交该决定或结果未知；本页未重复提交，请点击“重新查询状态”核实。");
                }

                _ = RefreshMessagesAsync();
                break;
            case NotificationInteractionStatus.Duplicate:
            case NotificationInteractionStatus.Expired:
                _interactionsView.Suppress(false, requestId);
                UpdateInteractionsSection();
                break;
            default:
                _interactionsView.MarkPermissionBlocked(requestId,
                    "共享仲裁保护生效（" + protection + "）；未提交，请在应用侧核实后重试。");
                ShowMessage(InfoBarSeverity.Warning, "共享仲裁保护生效", "未提交该决定。");
                break;
        }
    }

    /// <summary>提交时发现该表单已受共享保护：绝不重复提交，按保护状态给出明确处置。</summary>
    private void HandleProtectedFormAtSubmit(string formId, NotificationInteractionStatus protection, bool sessionProtected)
    {
        switch (protection)
        {
            case NotificationInteractionStatus.OutcomeUnknown:
                if (sessionProtected)
                {
                    // 整会话保护（拒绝结果未知）：单卡入口不适用，指向专门恢复入口。
                    _sessionRecoveryTargetId = GetInteractionSession(true, formId);
                    _sessionProtectionHint = true;
                    UpdateInteractionsSection();
                    _interactionsView.MarkFormBlocked(formId,
                        "共享仲裁保护：本会话存在“拒绝结果未知”的整会话保护；未重复提交，请在“整会话恢复”中核对处理。");
                    ShowMessage(InfoBarSeverity.Warning, "本会话受整会话保护",
                        "此前“拒绝”的结果未知，本会话其他请求暂不能提交；请在“整会话恢复”入口核对处理。");
                }
                else
                {
                    _interactionsView.MarkFormBlocked(formId,
                        "共享仲裁保护：结果未知（可能已由通知入口提交，或此前提交结果不确定）；未重复提交，请点击“重新查询状态”核实。");
                    ShowMessage(InfoBarSeverity.Warning, "该表单受共享保护",
                        "另一入口可能已提交该表单或结果未知；本页未重复提交，请点击“重新查询状态”核实。");
                }

                _ = RefreshMessagesAsync();
                break;
            case NotificationInteractionStatus.Duplicate:
            case NotificationInteractionStatus.Expired:
                _interactionsView.Suppress(true, formId);
                UpdateInteractionsSection();
                break;
            default:
                _interactionsView.MarkFormBlocked(formId,
                    "共享仲裁保护生效（" + protection + "）；未提交，请在应用侧核实后重试。");
                ShowMessage(InfoBarSeverity.Warning, "共享仲裁保护生效", "未提交该表单。");
                break;
        }
    }

    private void HandleUnknownPermissionOutcome(OpenCodePageSource source, long revision, int sourceGeneration,
        OpenCodeClient client, int sessionGeneration, string requestId, string decision, string reason)
    {
        if (!IsCurrentBinding(source, revision, sourceGeneration, client, sessionGeneration))
        {
            return;
        }

        _interactionsView.MarkPermissionBlocked(requestId,
            "结果未知（" + reason + "）：服务端可能已应用该决定；不会自动重发。请点击“重新查询状态”核实后再决定。");
        ShowMessage(InfoBarSeverity.Error, "权限决定结果未知",
            "提交过程中" + reason + "，无法确认决定是否已生效；本页不会自动重发。");
        if (decision == OpenCodePermissionDecisions.Reject)
        {
            // 拒绝的未知结果同时保护整个会话：显示专门的整会话恢复入口。
            _sessionRecoveryTargetId = GetInteractionSession(false, requestId);
            _sessionProtectionHint = true;
            UpdateInteractionsSection();
            HandleRejectSideEffects(sessionGeneration, client, requestId, invalidateOthers: true);
        }

        _ = RefreshMessagesAsync();
    }

    private void HandleRejectSideEffects(int generation, OpenCodeClient client, string requestId, bool invalidateOthers, string? owningSessionId = null)
    {
        if (!IsCurrentSession(generation, client))
        {
            return;
        }

        // 拒绝会拒绝同会话其他 pending（即使结果未知也保守处理）：
        // 其他条目的消失不再单独提示；结果未知时其操作入口一并作废，等待重新查询。
        _interactionsView.MarkOtherPermissionsSettled(requestId, owningSessionId);
        if (invalidateOthers)
        {
            _interactionsView.InvalidateOtherPermissions(requestId,
                "本会话的“拒绝”操作可能已处理本请求（即使结果未知）；不会自动重发。请点击“重新查询状态”核实后再决定。", owningSessionId);
        }
    }

    /// <summary>
    /// 提交表单回答：先 GetFormAsync 重新查询，状态必须仍为 pending 且指纹未变化；
    /// 使用刚查询的 DTO 调用客户端；成功仅当 204；其余按过期/被拒绝/结果未知分别处理。
    /// 全流程绑定捕获的来源（引用 + Revision + 来源代际）与页面/会话代际；GET、Begin+起发与
    /// 结果应用都在捕获来源的 TryExecute 私锁内复核后执行，来源撤销先赢时零起发。
    /// </summary>
    private async Task SubmitFormAnswerAsync(OpenCodeFormInfo displayed, IReadOnlyDictionary<string, JsonElement> answer)
    {
        var source = _source;
        var client = _client;
        var sessionId = displayed.SessionId;
        if (source is null || client is null || sessionId is null || !_pageActive || _sessionMissing
            || _interactionBusy || source.IsRevoked)
        {
            return;
        }

        var formId = displayed.Id ?? string.Empty;
        if (formId.Length == 0
            || !IsInteractionSession(sessionId))
        {
            return;
        }

        var revision = _sourceRevision;
        var sourceGeneration = _sourceGeneration;
        var generation = _sessionGeneration;
        var epoch = _mutationEpoch;
        using var operationCts = CreateOperationToken(source);
        var ct = operationCts.Token;

        _interactionBusy = true;
        SetInteractionBusy(true, formId, true, "正在提交回答…");
        OpenCodeInteractionGate.Lease? lease = null;
        try
        {
            var gate = await EnterGateAsync(source, revision, sourceGeneration, client, sessionId, generation, ct);
            if (gate.Cancelled)
            {
                return;
            }

            lease = gate.Lease;
            if (!gate.Ok || lease is null)
            {
                ShowMessage(InfoBarSeverity.Error, "共享仲裁不可用", gate.Error ?? "无法进入共享交互仲裁；未提交。");
                return;
            }

            var activeLease = lease!;

            if (activeLease.GetProtectionStatus(formId, NotificationNavigationKind.Form) is { } protection)
            {
                HandleProtectedFormAtSubmit(formId, protection, activeLease.GetSessionProtection() is not null);
                return;
            }

            if (!TryStartRead(source, revision, sourceGeneration, client, generation, ct,
                    () => client.GetFormAsync(sessionId, formId, ct), out var freshTask))
            {
                return;
            }

            OpenCodeFormDetail fresh;
            try
            {
                fresh = await freshTask!;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (OpenCodeApiException ex) when (ex.StatusCode is 404 or 409)
            {
                if (IsCurrentBinding(source, revision, sourceGeneration, client, generation))
                {
                    SettleInteraction(true, formId, "表单已过期",
                        "该表单已不存在或已处理（HTTP " + ex.StatusCode + "）；已从列表移除，未发送回答。");
                }

                return;
            }
            catch (OpenCodeException ex)
            {
                if (IsCurrentBinding(source, revision, sourceGeneration, client, generation))
                {
                    ShowQueryFailure("表单重新查询", ex);
                }

                return;
            }

            if (BindingLost(source, revision, sourceGeneration, client, generation, ct))
            {
                return;
            }

            if (fresh.State?.Status != OpenCodeFormStatuses.Pending)
            {
                SettleInteraction(true, formId, "表单已结算",
                    "该表单状态已不是 pending（" + (fresh.State?.Status ?? "未知") + "）；未发送回答。");
                return;
            }

            if (!string.Equals(
                    OpenCodeInteractionFingerprint.ForForm(fresh),
                    OpenCodeInteractionFingerprint.ForForm(displayed),
                    StringComparison.Ordinal))
            {
                _interactionsView.ReplaceForm(fresh);
                ShowMessage(InfoBarSeverity.Warning, "表单已变化",
                    "服务端返回的表单字段与显示时不同；已重置卡片输入，请重新填写确认后再提交。");
                return;
            }

            // 唯一一次 mutation：action 内复核捕获上下文 → BeginMutation → 仅“起发”客户端调用；
            // 退出 source 私锁后才 await（Revoke 与起发同锁线性化）。
            Task? mutationTask = null;
            var began = false;
            var started = false;
            try
            {
                var executed = source.TryExecute(ct, () =>
                {
                    if (!IsCurrentBindingFields(source, revision, sourceGeneration, client, generation))
                    {
                        return;
                    }

                    activeLease.BeginMutation(formId, NotificationNavigationKind.Form);
                    began = true;
                    mutationTask = client.ReplyFormAsync(sessionId, fresh, answer, ct);
                    started = true;
                });

                if (!executed || !started || mutationTask is null)
                {
                    // 来源已撤销/已取消或上下文已变化：未起发 mutation，也绝不调用 CompleteMutation。
                    return;
                }
            }
            catch (InvalidOperationException)
            {
                _interactionsView.MarkFormBlocked(formId,
                    "共享仲裁保护已生效（另一入口正在处理或结果未知）；未发送回答，请点击“重新查询状态”核实。");
                ShowMessage(InfoBarSeverity.Warning, "共享仲裁保护生效", "另一入口正在处理该表单或结果未知；本页未提交。");
                return;
            }

            try
            {
                await mutationTask;
            }
            catch (OperationCanceledException)
            {
                if (began)
                {
                    activeLease.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown);
                    HandleUnknownFormOutcome(source, revision, sourceGeneration, client, generation, formId,
                        "已取消（回答可能已送出）");
                }

                return;
            }
            catch (OpenCodeApiException ex)
            {
                if (ex.StatusCode is not (404 or 409 or 400 or 401 or 403))
                {
                    // 其他状态无法确认是否已应用：按“结果未知”处理，不自动重发。
                    if (began)
                    {
                        activeLease.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown);
                    }

                    HandleUnknownFormOutcome(source, revision, sourceGeneration, client, generation, formId,
                        "HTTP " + ex.StatusCode);
                    return;
                }

                // 明确结局（过期 / 被拒绝）：仅在捕获绑定仍完整一致时写入；绑定失效、来源撤销或取消
                // 一律不写 Failed/Expired，旧 lease 保持 OutcomeUnknown。
                var completed = began && TryCompleteMutation(source, revision, sourceGeneration, client, generation, ct,
                    activeLease, ex.StatusCode is 404 or 409
                        ? NotificationInteractionStatus.Expired
                        : NotificationInteractionStatus.Failed);
                if (!completed)
                {
                    return;
                }

                if (ex.StatusCode is 404 or 409)
                {
                    SettleInteraction(true, formId, "表单已过期",
                        "该表单已不存在或已处理（HTTP " + ex.StatusCode + "）；回答未提交。");
                }
                else
                {
                    ShowMessage(InfoBarSeverity.Error, "回答被拒绝",
                        DescribeApiError(ex, "表单回答") + "可修正后重试（服务端仍是最终校验者）。");
                }

                return;
            }
            catch (OpenCodeTransportException)
            {
                if (began)
                {
                    activeLease.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown);
                }

                HandleUnknownFormOutcome(source, revision, sourceGeneration, client, generation, formId, "连接中断");
                return;
            }
            catch (OpenCodeTimeoutException)
            {
                if (began)
                {
                    activeLease.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown);
                }

                HandleUnknownFormOutcome(source, revision, sourceGeneration, client, generation, formId, "超时");
                return;
            }
            catch (OpenCodeProtocolException)
            {
                if (began)
                {
                    activeLease.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown);
                }

                HandleUnknownFormOutcome(source, revision, sourceGeneration, client, generation, formId, "响应不符合契约");
                return;
            }

            if (!began || !TryCompleteMutation(source, revision, sourceGeneration, client, generation, ct,
                    activeLease, NotificationInteractionStatus.Succeeded))
            {
                // 提交期间来源换代/会话切换/来源撤销：结果不归属当前代际；旧 lease 保持 OutcomeUnknown，
                // 不更新 UI、绝不自动重发。
                return;
            }

            SettleInteraction(true, formId, "表单回答已提交", "服务端已明确接受（HTTP 204）。");
            await RefreshMessagesAsync();
        }
        catch (Exception)
        {
            if (IsCurrentBinding(source, revision, sourceGeneration, client, generation))
            {
                ShowMessage(InfoBarSeverity.Error, "表单操作失败", "发生未预期错误；未自动重发。");
            }
        }
        finally
        {
            lease?.Dispose();
            if (epoch == _mutationEpoch)
            {
                _interactionBusy = false;
                SetInteractionBusy(true, formId, false, string.Empty);
            }
        }
    }

    /// <summary>
    /// 取消表单：先重新查询且状态必须仍为 pending（取消与字段内容无关，不做指纹比对），
    /// 使用刚查询的 DTO 调用 DELETE；成功仅当 204。
    /// 全流程绑定捕获的来源（引用 + Revision + 来源代际）与页面/会话代际；GET、Begin+起发与
    /// 结果应用都在捕获来源的 TryExecute 私锁内复核后执行，来源撤销先赢时零起发。
    /// </summary>
    private async Task SubmitFormCancelAsync(OpenCodeFormInfo displayed)
    {
        var source = _source;
        var client = _client;
        var sessionId = displayed.SessionId;
        if (source is null || client is null || sessionId is null || !_pageActive || _sessionMissing
            || _interactionBusy || source.IsRevoked)
        {
            return;
        }

        var formId = displayed.Id ?? string.Empty;
        if (formId.Length == 0
            || !IsInteractionSession(sessionId))
        {
            return;
        }

        var revision = _sourceRevision;
        var sourceGeneration = _sourceGeneration;
        var generation = _sessionGeneration;
        var epoch = _mutationEpoch;
        using var operationCts = CreateOperationToken(source);
        var ct = operationCts.Token;

        _interactionBusy = true;
        SetInteractionBusy(true, formId, true, "正在取消表单…");
        OpenCodeInteractionGate.Lease? lease = null;
        try
        {
            var gate = await EnterGateAsync(source, revision, sourceGeneration, client, sessionId, generation, ct);
            if (gate.Cancelled)
            {
                return;
            }

            lease = gate.Lease;
            if (!gate.Ok || lease is null)
            {
                ShowMessage(InfoBarSeverity.Error, "共享仲裁不可用", gate.Error ?? "无法进入共享交互仲裁；未提交。");
                return;
            }

            var activeLease = lease!;

            if (activeLease.GetProtectionStatus(formId, NotificationNavigationKind.Form) is { } protection)
            {
                HandleProtectedFormAtSubmit(formId, protection, activeLease.GetSessionProtection() is not null);
                return;
            }

            if (!TryStartRead(source, revision, sourceGeneration, client, generation, ct,
                    () => client.GetFormAsync(sessionId, formId, ct), out var freshTask))
            {
                return;
            }

            OpenCodeFormDetail fresh;
            try
            {
                fresh = await freshTask!;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (OpenCodeApiException ex) when (ex.StatusCode is 404 or 409)
            {
                if (IsCurrentBinding(source, revision, sourceGeneration, client, generation))
                {
                    SettleInteraction(true, formId, "表单已过期",
                        "该表单已不存在或已处理（HTTP " + ex.StatusCode + "）；已从列表移除，未发送取消。");
                }

                return;
            }
            catch (OpenCodeException ex)
            {
                if (IsCurrentBinding(source, revision, sourceGeneration, client, generation))
                {
                    ShowQueryFailure("表单重新查询", ex);
                }

                return;
            }

            if (BindingLost(source, revision, sourceGeneration, client, generation, ct))
            {
                return;
            }

            if (fresh.State?.Status != OpenCodeFormStatuses.Pending)
            {
                SettleInteraction(true, formId, "表单已结算",
                    "该表单状态已不是 pending（" + (fresh.State?.Status ?? "未知") + "）；未发送取消。");
                return;
            }

            // 唯一一次 mutation：action 内复核捕获上下文 → BeginMutation → 仅“起发”客户端调用；
            // 退出 source 私锁后才 await（Revoke 与起发同锁线性化）。
            Task? mutationTask = null;
            var began = false;
            var started = false;
            try
            {
                var executed = source.TryExecute(ct, () =>
                {
                    if (!IsCurrentBindingFields(source, revision, sourceGeneration, client, generation))
                    {
                        return;
                    }

                    activeLease.BeginMutation(formId, NotificationNavigationKind.Form);
                    began = true;
                    mutationTask = client.CancelFormAsync(sessionId, fresh, message: null, cancellationToken: ct);
                    started = true;
                });

                if (!executed || !started || mutationTask is null)
                {
                    // 来源已撤销/已取消或上下文已变化：未起发 mutation，也绝不调用 CompleteMutation。
                    return;
                }
            }
            catch (InvalidOperationException)
            {
                _interactionsView.MarkFormBlocked(formId,
                    "共享仲裁保护已生效（另一入口正在处理或结果未知）；未发送取消，请点击“重新查询状态”核实。");
                ShowMessage(InfoBarSeverity.Warning, "共享仲裁保护生效", "另一入口正在处理该表单或结果未知；本页未提交。");
                return;
            }

            try
            {
                await mutationTask;
            }
            catch (OperationCanceledException)
            {
                if (began)
                {
                    activeLease.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown);
                    HandleUnknownFormOutcome(source, revision, sourceGeneration, client, generation, formId,
                        "已取消（取消可能已送出）");
                }

                return;
            }
            catch (OpenCodeApiException ex)
            {
                if (ex.StatusCode is not (404 or 409 or 400 or 401 or 403))
                {
                    // 其他状态无法确认是否已应用：按“结果未知”处理，不自动重发。
                    if (began)
                    {
                        activeLease.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown);
                    }

                    HandleUnknownFormOutcome(source, revision, sourceGeneration, client, generation, formId,
                        "HTTP " + ex.StatusCode);
                    return;
                }

                // 明确结局（过期 / 被拒绝）：仅在捕获绑定仍完整一致时写入；绑定失效、来源撤销或取消
                // 一律不写 Failed/Expired，旧 lease 保持 OutcomeUnknown。
                var completed = began && TryCompleteMutation(source, revision, sourceGeneration, client, generation, ct,
                    activeLease, ex.StatusCode is 404 or 409
                        ? NotificationInteractionStatus.Expired
                        : NotificationInteractionStatus.Failed);
                if (!completed)
                {
                    return;
                }

                if (ex.StatusCode is 404 or 409)
                {
                    SettleInteraction(true, formId, "表单已过期",
                        "该表单已不存在或已处理（HTTP " + ex.StatusCode + "）；取消未提交。");
                }
                else
                {
                    ShowMessage(InfoBarSeverity.Error, "取消表单被拒绝", DescribeApiError(ex, "取消表单"));
                }

                return;
            }
            catch (OpenCodeTransportException)
            {
                if (began)
                {
                    activeLease.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown);
                }

                HandleUnknownFormOutcome(source, revision, sourceGeneration, client, generation, formId, "连接中断");
                return;
            }
            catch (OpenCodeTimeoutException)
            {
                if (began)
                {
                    activeLease.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown);
                }

                HandleUnknownFormOutcome(source, revision, sourceGeneration, client, generation, formId, "超时");
                return;
            }
            catch (OpenCodeProtocolException)
            {
                if (began)
                {
                    activeLease.CompleteMutation(NotificationInteractionStatus.OutcomeUnknown);
                }

                HandleUnknownFormOutcome(source, revision, sourceGeneration, client, generation, formId, "响应不符合契约");
                return;
            }

            if (!began || !TryCompleteMutation(source, revision, sourceGeneration, client, generation, ct,
                    activeLease, NotificationInteractionStatus.Succeeded))
            {
                // 提交期间来源换代/会话切换/来源撤销：结果不归属当前代际；旧 lease 保持 OutcomeUnknown，
                // 不更新 UI、绝不自动重发。
                return;
            }

            SettleInteraction(true, formId, "表单已取消", "服务端已明确接受取消（HTTP 204）。");
            await RefreshMessagesAsync();
        }
        catch (Exception)
        {
            if (IsCurrentBinding(source, revision, sourceGeneration, client, generation))
            {
                ShowMessage(InfoBarSeverity.Error, "表单操作失败", "发生未预期错误；未自动重发。");
            }
        }
        finally
        {
            lease?.Dispose();
            if (epoch == _mutationEpoch)
            {
                _interactionBusy = false;
                SetInteractionBusy(true, formId, false, string.Empty);
            }
        }
    }

    private void HandleUnknownFormOutcome(OpenCodePageSource source, long revision, int sourceGeneration,
        OpenCodeClient client, int sessionGeneration, string formId, string reason)
    {
        if (!IsCurrentBinding(source, revision, sourceGeneration, client, sessionGeneration))
        {
            return;
        }

        _interactionsView.MarkFormBlocked(formId,
            "结果未知（" + reason + "）：服务端可能已应用该操作；不会自动重发。请点击“重新查询状态”核实后再决定。");
        ShowMessage(InfoBarSeverity.Error, "表单操作结果未知",
            "提交过程中" + reason + "，无法确认是否已生效；本页不会自动重发。");
        _ = RefreshMessagesAsync();
    }

    /// <summary>显式重新查询权限状态（阻断态恢复入口）；共享保护与指纹一并核对。
    /// 存在整会话保护时转交“整会话恢复”入口（绝不在此误清会话级保护）。</summary>
    private async Task RecheckPermissionAsync(string requestId)
    {
        var sessionId = GetInteractionSession(false, requestId);
        if (await RecheckPermissionCoreAsync(requestId))
        {
            await BeginSessionRecoveryAsync(sessionId);
        }
    }

    private async Task<bool> RecheckPermissionCoreAsync(string requestId)
    {
        var source = _source;
        var client = _client;
        var sessionId = GetInteractionSession(false, requestId);
        if (source is null || client is null || sessionId is null || !_pageActive || _sessionMissing
            || _interactionBusy || source.IsRevoked || string.IsNullOrEmpty(requestId))
        {
            return false;
        }

        var revision = _sourceRevision;
        var sourceGeneration = _sourceGeneration;
        var generation = _sessionGeneration;
        var epoch = _mutationEpoch;
        using var operationCts = CreateOperationToken(source);
        var ct = operationCts.Token;

        _interactionBusy = true;
        SetInteractionBusy(false, requestId, true, "正在重新查询…");
        OpenCodeInteractionGate.Lease? lease = null;
        try
        {
            var gate = await EnterGateAsync(source, revision, sourceGeneration, client, sessionId, generation, ct);
            if (gate.Cancelled)
            {
                return false;
            }

            lease = gate.Lease;
            if (!gate.Ok || lease is null)
            {
                ShowMessage(InfoBarSeverity.Error, "共享仲裁不可用", gate.Error ?? "无法进入共享交互仲裁；未重新查询。");
                return false;
            }

            var activeLease = lease!;

            if (activeLease.GetSessionProtection() is not null)
            {
                // 整会话保护：本入口不处理单卡，转交专门恢复（含整会话影响确认）。
                _sessionRecoveryTargetId = sessionId;
                _sessionProtectionHint = true;
                UpdateInteractionsSection();
                return true;
            }

            var protection = activeLease.GetProtectionStatus(requestId, NotificationNavigationKind.Permission);
            if (protection is NotificationInteractionStatus.Duplicate or NotificationInteractionStatus.Expired)
            {
                _interactionsView.Suppress(false, requestId);
                UpdateInteractionsSection();
                ShowMessage(InfoBarSeverity.Informational, "权限请求已结算",
                    protection == NotificationInteractionStatus.Duplicate
                        ? "共享仲裁显示该请求此前已被接受（HTTP 204）；已从列表移除。"
                        : "共享仲裁显示该请求已结算或过期；已从列表移除。");
                return false;
            }

            if (protection == NotificationInteractionStatus.NeedsApp)
            {
                _interactionsView.MarkPermissionBlocked(requestId,
                    "共享仲裁容量已满（fail-closed）；未重新查询，请在应用侧处理后重试。");
                ShowMessage(InfoBarSeverity.Warning, "共享仲裁容量已满", "未重新查询；请在应用侧处理后重试。");
                return false;
            }

            if (!TryStartRead(source, revision, sourceGeneration, client, generation, ct,
                    () => client.GetPendingPermissionAsync(sessionId, requestId, ct), out var freshTask))
            {
                return false;
            }

            OpenCodePermissionRequest fresh;
            try
            {
                fresh = await freshTask!;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (OpenCodeApiException ex) when (ex.StatusCode is 404 or 409)
            {
                if (IsCurrentBinding(source, revision, sourceGeneration, client, generation))
                {
                    SettleInteraction(false, requestId, "权限请求已过期",
                        "该权限请求已不存在或已处理（HTTP " + ex.StatusCode + "）；已从列表移除。");
                }

                return false;
            }
            catch (OpenCodeException ex)
            {
                if (IsCurrentBinding(source, revision, sourceGeneration, client, generation))
                {
                    ShowQueryFailure("权限重新查询", ex);
                }

                return false;
            }

            if (BindingLost(source, revision, sourceGeneration, client, generation, ct))
            {
                return false;
            }

            if (protection == NotificationInteractionStatus.OutcomeUnknown)
            {
                // 此前结果未知且服务端仍待处理：必须由用户显式确认后才能解除保护（绝不自动重发）。
                _interactionsView.ReplacePermission(fresh);
                if (_interactionsView.ShowResolutionConfirm(false, requestId,
                    "该权限请求仍待处理，但此前提交结果未知（可能已生效）。重新决定可能导致重复生效；" +
                    "请选择“仍要重新决定”或“视为已结算”。"))
                {
                    ShowMessage(InfoBarSeverity.Warning, "需要显式确认",
                        "该请求仍待处理且此前结果未知；本页不会自动重发，请在卡片内确认后再决定。");
                }
                else
                {
                    ShowMessage(InfoBarSeverity.Warning, "需要显式确认",
                        "该请求仍待处理且此前结果未知；卡片已不可用，请刷新后重试（本页不会自动重发）。");
                }

                return false;
            }

            var changed = _interactionsView.ApplyRecheckedPermission(fresh);
            if (changed) ShowMessage(InfoBarSeverity.Warning, "权限范围已变化", "该权限请求仍待处理；请核对刷新后的卡片再重新决定。");
            else Motion.ActionFeedback.Announce(_interactionsView, "已重新核实权限请求，可继续处理");
            _ = RefreshMessagesAsync();
            return false;
        }
        catch (Exception)
        {
            if (IsCurrentBinding(source, revision, sourceGeneration, client, generation))
            {
                ShowMessage(InfoBarSeverity.Error, "重新查询失败", "发生未预期错误。");
            }

            return false;
        }
        finally
        {
            lease?.Dispose();
            if (epoch == _mutationEpoch)
            {
                _interactionBusy = false;
                SetInteractionBusy(false, requestId, false, string.Empty);
            }
        }
    }

    /// <summary>显式重新查询表单状态（阻断态恢复入口）；共享保护与指纹一并核对。
    /// 存在整会话保护时转交“整会话恢复”入口（绝不在此误清会话级保护）。</summary>
    private async Task RecheckFormAsync(string formId)
    {
        var sessionId = GetInteractionSession(true, formId);
        if (await RecheckFormCoreAsync(formId))
        {
            await BeginSessionRecoveryAsync(sessionId);
        }
    }

    private async Task<bool> RecheckFormCoreAsync(string formId)
    {
        var source = _source;
        var client = _client;
        var sessionId = GetInteractionSession(true, formId);
        if (source is null || client is null || sessionId is null || !_pageActive || _sessionMissing
            || _interactionBusy || source.IsRevoked || string.IsNullOrEmpty(formId))
        {
            return false;
        }

        var revision = _sourceRevision;
        var sourceGeneration = _sourceGeneration;
        var generation = _sessionGeneration;
        var epoch = _mutationEpoch;
        using var operationCts = CreateOperationToken(source);
        var ct = operationCts.Token;

        _interactionBusy = true;
        SetInteractionBusy(true, formId, true, "正在重新查询…");
        OpenCodeInteractionGate.Lease? lease = null;
        try
        {
            var gate = await EnterGateAsync(source, revision, sourceGeneration, client, sessionId, generation, ct);
            if (gate.Cancelled)
            {
                return false;
            }

            lease = gate.Lease;
            if (!gate.Ok || lease is null)
            {
                ShowMessage(InfoBarSeverity.Error, "共享仲裁不可用", gate.Error ?? "无法进入共享交互仲裁；未重新查询。");
                return false;
            }

            var activeLease = lease!;

            if (activeLease.GetSessionProtection() is not null)
            {
                // 整会话保护：本入口不处理单卡，转交专门恢复（含整会话影响确认）。
                _sessionRecoveryTargetId = sessionId;
                _sessionProtectionHint = true;
                UpdateInteractionsSection();
                return true;
            }

            var protection = activeLease.GetProtectionStatus(formId, NotificationNavigationKind.Form);
            if (protection is NotificationInteractionStatus.Duplicate or NotificationInteractionStatus.Expired)
            {
                _interactionsView.Suppress(true, formId);
                UpdateInteractionsSection();
                ShowMessage(InfoBarSeverity.Informational, "表单已结算",
                    protection == NotificationInteractionStatus.Duplicate
                        ? "共享仲裁显示该表单此前已被接受（HTTP 204）；已从列表移除。"
                        : "共享仲裁显示该表单已结算或过期；已从列表移除。");
                return false;
            }

            if (protection == NotificationInteractionStatus.NeedsApp)
            {
                _interactionsView.MarkFormBlocked(formId,
                    "共享仲裁容量已满（fail-closed）；未重新查询，请在应用侧处理后重试。");
                ShowMessage(InfoBarSeverity.Warning, "共享仲裁容量已满", "未重新查询；请在应用侧处理后重试。");
                return false;
            }

            if (!TryStartRead(source, revision, sourceGeneration, client, generation, ct,
                    () => client.GetFormAsync(sessionId, formId, ct), out var freshTask))
            {
                return false;
            }

            OpenCodeFormDetail fresh;
            try
            {
                fresh = await freshTask!;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (OpenCodeApiException ex) when (ex.StatusCode is 404 or 409)
            {
                if (IsCurrentBinding(source, revision, sourceGeneration, client, generation))
                {
                    SettleInteraction(true, formId, "表单已过期",
                        "该表单已不存在或已处理（HTTP " + ex.StatusCode + "）；已从列表移除。");
                }

                return false;
            }
            catch (OpenCodeException ex)
            {
                if (IsCurrentBinding(source, revision, sourceGeneration, client, generation))
                {
                    ShowQueryFailure("表单重新查询", ex);
                }

                return false;
            }

            if (BindingLost(source, revision, sourceGeneration, client, generation, ct))
            {
                return false;
            }

            if (fresh.State?.Status != OpenCodeFormStatuses.Pending)
            {
                SettleInteraction(true, formId, "表单已结算",
                    "该表单状态已不是 pending（" + (fresh.State?.Status ?? "未知") + "）；已从列表移除。");
                return false;
            }

            if (protection == NotificationInteractionStatus.OutcomeUnknown)
            {
                // 此前结果未知且服务端仍 pending：必须由用户显式确认后才能解除保护（绝不自动重发）。
                _interactionsView.ReplaceForm(fresh);
                if (_interactionsView.ShowResolutionConfirm(true, formId,
                    "该表单仍待处理，但此前提交结果未知（可能已生效）。重新提交可能导致重复生效；" +
                    "请选择“仍要重新决定”或“视为已结算”。"))
                {
                    ShowMessage(InfoBarSeverity.Warning, "需要显式确认",
                        "该表单仍待处理且此前结果未知；本页不会自动重发，请在卡片内确认后再处理。");
                }
                else
                {
                    ShowMessage(InfoBarSeverity.Warning, "需要显式确认",
                        "该表单仍待处理且此前结果未知；卡片已不可用，请刷新后重试（本页不会自动重发）。");
                }

                return false;
            }

            var changed = _interactionsView.ApplyRecheckedForm(fresh);
            if (changed) ShowMessage(InfoBarSeverity.Warning, "表单内容已变化", "输入已重置，请重新填写确认后再提交。");
            else Motion.ActionFeedback.Announce(_interactionsView, "已重新核实表单，可继续填写或提交");
            _ = RefreshMessagesAsync();
            return false;
        }
        catch (Exception)
        {
            if (IsCurrentBinding(source, revision, sourceGeneration, client, generation))
            {
                ShowMessage(InfoBarSeverity.Error, "重新查询失败", "发生未预期错误。");
            }

            return false;
        }
        finally
        {
            lease?.Dispose();
            if (epoch == _mutationEpoch)
            {
                _interactionBusy = false;
                SetInteractionBusy(true, formId, false, string.Empty);
            }
        }
    }

    /// <summary>
    /// 阻断态“必要确认”的执行：用户显式选择“仍要重新决定”(retry=true) 或“视为已结算”(retry=false)。
    /// 先在共享租约内做整会话权威重读；无整会话保护时按精确来源键解除单条未知（affectsSession:false，
    /// 绝不误清会话级保护）；存在整会话保护（拒绝结果未知）时转交“整会话恢复”入口。
    /// 绝不自动重发，绝不自动批准。
    /// </summary>
    private async Task ResolveInteractionAsync(bool isForm, string id, bool retry)
    {
        var sessionId = GetInteractionSession(isForm, id);
        if (await ResolveInteractionCoreAsync(isForm, id, retry))
        {
            await BeginSessionRecoveryAsync(sessionId);
        }
    }

    private async Task<bool> ResolveInteractionCoreAsync(bool isForm, string id, bool retry)
    {
        var source = _source;
        var client = _client;
        var sessionId = GetInteractionSession(isForm, id);
        if (source is null || client is null || sessionId is null || !_pageActive || _sessionMissing
            || _interactionBusy || source.IsRevoked || string.IsNullOrEmpty(id))
        {
            return false;
        }

        var revision = _sourceRevision;
        var sourceGeneration = _sourceGeneration;
        var generation = _sessionGeneration;
        var epoch = _mutationEpoch;
        var kind = isForm ? NotificationNavigationKind.Form : NotificationNavigationKind.Permission;
        using var operationCts = CreateOperationToken(source);
        var ct = operationCts.Token;

        _interactionBusy = true;
        SetInteractionBusy(isForm, id, true, retry ? "正在解除保护…" : "正在标记为已结算…");
        OpenCodeInteractionGate.Lease? lease = null;
        try
        {
            var gate = await EnterGateAsync(source, revision, sourceGeneration, client, sessionId, generation, ct);
            if (gate.Cancelled)
            {
                return false;
            }

            lease = gate.Lease;
            if (!gate.Ok || lease is null)
            {
                ShowMessage(InfoBarSeverity.Error, "共享仲裁不可用", gate.Error ?? "无法进入共享交互仲裁；保护未解除。");
                return false;
            }

            var activeLease = lease!;

            if (activeLease.GetSessionProtection() is not null)
            {
                // 整会话保护存在：转交专门恢复（其自带“整会话影响”确认），绝不在此误清会话级保护。
                _sessionRecoveryTargetId = sessionId;
                _sessionProtectionHint = true;
                UpdateInteractionsSection();
                return true;
            }

            // 整会话权威重读：确认目标是否仍待处理（不依赖单条 id 的既有假设）。
            OpenCodePermissionRequest? freshPermission = null;
            OpenCodeFormDetail? freshForm = null;
            try
            {
                if (isForm)
                {
                    if (!TryStartRead(source, revision, sourceGeneration, client, generation, ct,
                            () => client.GetPendingFormsAsync(sessionId, ct), out var formsTask))
                    {
                        return false;
                    }

                    var forms = await formsTask!;
                    if (BindingLost(source, revision, sourceGeneration, client, generation, ct))
                    {
                        return false;
                    }

                    foreach (var form in forms)
                    {
                        if (string.Equals(form?.Id, id, StringComparison.Ordinal))
                        {
                            if (!TryStartRead(source, revision, sourceGeneration, client, generation, ct,
                                    () => client.GetFormAsync(sessionId, id, ct), out var detailTask))
                            {
                                return false;
                            }

                            freshForm = await detailTask!;
                            break;
                        }
                    }
                }
                else
                {
                    if (!TryStartRead(source, revision, sourceGeneration, client, generation, ct,
                            () => client.GetPendingPermissionsAsync(sessionId, ct), out var permissionsTask))
                    {
                        return false;
                    }

                    var permissions = await permissionsTask!;
                    foreach (var permission in permissions)
                    {
                        if (string.Equals(permission?.Id, id, StringComparison.Ordinal))
                        {
                            freshPermission = permission;
                            break;
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (OpenCodeApiException ex) when (ex.StatusCode is 404 or 409)
            {
                if (IsCurrentBinding(source, revision, sourceGeneration, client, generation))
                {
                    SettleInteraction(isForm, id, isForm ? "表单已过期" : "权限请求已过期",
                        "该请求已不存在或已处理（HTTP " + ex.StatusCode + "）；已从列表移除。");
                }

                return false;
            }
            catch (OpenCodeException ex)
            {
                if (IsCurrentBinding(source, revision, sourceGeneration, client, generation))
                {
                    ShowQueryFailure(isForm ? "表单整会话重新查询" : "权限整会话重新查询", ex);
                }

                return false;
            }

            if (BindingLost(source, revision, sourceGeneration, client, generation, ct))
            {
                return false;
            }

            if (freshForm is not null && freshForm.State?.Status != OpenCodeFormStatuses.Pending)
            {
                // 表单已不是 pending：按“不再待处理”处理（其保护记录若存在，走下方精确结算）。
                freshForm = null;
            }

            var protection = activeLease.GetProtectionStatus(id, kind);

            if (freshPermission is null && freshForm is null)
            {
                // 目标已不再待处理：绝不声称保护“自动消失”。仅在确有单条未知记录且用户已显式确认时，
                // 经来源 TryExecute 按精确来源键记录为“已结算”（allowRetry:false），否则仅移除卡片。
                if (protection == NotificationInteractionStatus.OutcomeUnknown)
                {
                    if (!TryResolveUnknown(source, revision, sourceGeneration, client, generation, ct,
                            activeLease, id, kind, allowRetry: false))
                    {
                        return false;
                    }

                    if (BindingLost(source, revision, sourceGeneration, client, generation, ct))
                    {
                        return false;
                    }

                    _interactionsView.Suppress(isForm, id);
                    UpdateInteractionsSection();
                    ShowMessage(InfoBarSeverity.Informational, "请求已不再待处理",
                        "整会话重新查询显示该请求已不在待处理列表；已按“已结算”记录（不会自动重发）。");
                    return false;
                }

                if (protection is NotificationInteractionStatus.Duplicate or NotificationInteractionStatus.Expired)
                {
                    _interactionsView.Suppress(isForm, id);
                    UpdateInteractionsSection();
                    ShowMessage(InfoBarSeverity.Informational, "请求已结算",
                        "共享仲裁显示该请求已结算或已被接受；已从列表移除。");
                    return false;
                }

                SettleInteraction(isForm, id, isForm ? "表单已结算" : "权限请求已结算",
                    "整会话重新查询显示该请求已不再待处理；已从列表移除（未写入任何保护记录）。");
                return false;
            }

            if (protection is NotificationInteractionStatus.Duplicate or NotificationInteractionStatus.Expired)
            {
                _interactionsView.Suppress(isForm, id);
                UpdateInteractionsSection();
                ShowMessage(InfoBarSeverity.Informational, "请求已结算",
                    "共享仲裁显示该请求已结算或已被接受；已从列表移除。");
                return false;
            }

            if (protection == NotificationInteractionStatus.OutcomeUnknown)
            {
                // 单条未知：整会话已核对且用户已显式确认；按精确来源键解除（affectsSession:false）。
                if (!TryResolveUnknown(source, revision, sourceGeneration, client, generation, ct,
                        activeLease, id, kind, allowRetry: retry))
                {
                    return false;
                }

                if (BindingLost(source, revision, sourceGeneration, client, generation, ct))
                {
                    return false;
                }

                if (retry)
                {
                    if (isForm && freshForm is not null)
                    {
                        _interactionsView.ApplyRecheckedForm(freshForm);
                    }
                    else if (!isForm && freshPermission is not null)
                    {
                        _interactionsView.ApplyRecheckedPermission(freshPermission);
                    }

                    ShowMessage(InfoBarSeverity.Warning, "已解除保护",
                        "该请求仍待处理，请核对后重新决定（可能重复生效）。本页不会自动重发。");
                }
                else
                {
                    _interactionsView.Suppress(isForm, id);
                    UpdateInteractionsSection();
                    ShowMessage(InfoBarSeverity.Informational, "已视为结算",
                        "该请求已按已结算处理，不再提交；若服务端仍返回，请以重新查询结果为准。");
                }

                _ = RefreshMessagesAsync();
                return false;
            }

            // 无共享未知记录：纯本地阻断态恢复；用户选择“视为已结算”时仅移除卡片，不写保护记录。
            if (retry)
            {
                if (isForm && freshForm is not null)
                {
                    _interactionsView.ApplyRecheckedForm(freshForm);
                }
                else if (!isForm && freshPermission is not null)
                {
                    _interactionsView.ApplyRecheckedPermission(freshPermission);
                }

                Motion.ActionFeedback.Announce(_interactionsView, "已重新核实请求，可继续处理");
            }
            else
            {
                _interactionsView.Suppress(isForm, id);
                UpdateInteractionsSection();
                ShowMessage(InfoBarSeverity.Informational, "已从列表移除",
                    "该请求仍待处理但已从本页移除；未写入任何共享保护记录。");
            }

            return false;
        }
        catch (Exception)
        {
            if (IsCurrentBinding(source, revision, sourceGeneration, client, generation))
            {
                ShowMessage(InfoBarSeverity.Error, "解除保护失败", "发生未预期错误；保护状态未被解除。");
            }

            return false;
        }
        finally
        {
            lease?.Dispose();
            if (epoch == _mutationEpoch)
            {
                _interactionBusy = false;
                SetInteractionBusy(isForm, id, false, string.Empty);
            }
        }
    }

    // ------------------------------------------------------------------
    // 整会话恢复（显式用户入口；拒绝结果未知的专用闭环）
    // ------------------------------------------------------------------

    /// <summary>
    /// 整会话恢复（第一步，显式用户入口；入口在会话有效时常驻显示，不依赖 pending 或提示）：
    /// 在共享租约内读取整会话保护来源（GetSessionProtection），再读取完整权威 pending 权限集合
    /// （列表端点无分页游标 → 单次 GET 即完整集合，不猜测分页），最后展示“整会话影响”确认并保存
    /// 绑定快照（来源引用 + Revision + 来源代际 + 会话 + 会话代际 + 精确来源键）。
    /// 不发送任何 mutation；没有保护时如实提示；每 await 后复核绑定与取消。
    /// </summary>
    private async Task BeginSessionRecoveryAsync(string? interactionSessionId = null)
    {
        var source = _source;
        var client = _client;
        var sessionId = interactionSessionId ?? _selectedSessionId;
        if (source is null || client is null || sessionId is null || !_pageActive || _sessionMissing
            || _interactionBusy || source.IsRevoked || !IsInteractionSession(sessionId))
        {
            return;
        }

        var revision = _sourceRevision;
        var sourceGeneration = _sourceGeneration;
        var generation = _sessionGeneration;
        var epoch = _mutationEpoch;
        using var operationCts = CreateOperationToken(source);
        var ct = operationCts.Token;

        _interactionBusy = true;
        SetInteractionBusy(false, string.Empty, true, "正在核对整会话状态…");
        OpenCodeInteractionGate.Lease? lease = null;
        try
        {
            var gate = await EnterGateAsync(source, revision, sourceGeneration, client, sessionId, generation, ct);
            if (gate.Cancelled)
            {
                return;
            }

            lease = gate.Lease;
            if (!gate.Ok || lease is null)
            {
                ShowMessage(InfoBarSeverity.Error, "共享仲裁不可用", gate.Error ?? "无法进入共享交互仲裁；未执行任何解除。");
                return;
            }

            var activeLease = lease!;

            var origin = activeLease.GetSessionProtection();
            if (origin is null)
            {
                _sessionProtectionHint = false;
                _recoveryOrigin = null;
                _sessionRecoveryPanel.HideConfirm();
                UpdateInteractionsSection();
                ShowMessage(InfoBarSeverity.Informational, "无需整会话恢复",
                    "当前没有“拒绝结果未知”的整会话保护；如单张卡片阻断，请使用卡片上的“重新查询状态”。");
                return;
            }

            var originValue = origin.Value;
            _sessionRecoveryTargetId = sessionId;
            _sessionProtectionHint = true;

            if (!TryStartRead(source, revision, sourceGeneration, client, generation, ct,
                    () => client.GetPendingPermissionsAsync(sessionId, ct), out var permissionsTask))
            {
                return;
            }

            IReadOnlyList<OpenCodePermissionRequest> permissions;
            try
            {
                permissions = await permissionsTask!;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (OpenCodeException ex)
            {
                if (IsCurrentBinding(source, revision, sourceGeneration, client, generation))
                {
                    ShowQueryFailure("整会话权限核对", ex);
                }

                return;
            }

            if (BindingLost(source, revision, sourceGeneration, client, generation, ct))
            {
                return;
            }

            var originStillPending = ContainsRequest(permissions, originValue.RequestId);
            // 确认快照：绑定（来源引用 + Revision + 来源代际 + 会话 + 会话代际）与精确来源键；
            // 第二步执行前逐项复核，任何一项变化都必须重新核对并再次确认。
            _recoveryOrigin = new SessionRecoveryOrigin(source, revision, sourceGeneration, sessionId, generation,
                originValue.RequestId, originValue.Kind);
            _sessionRecoveryPanel.ShowConfirm(
                originStillPending
                    ? "核对结果：此前“拒绝”的原始请求仍待处理，提交可能已生效；解除本会话保护后可重新决定（可能重复生效）。本页不会自动重发。"
                    : "核对结果：此前“拒绝”的原始请求已不再待处理（可能已处理）。解除本会话保护后将按“已结算”记录，不可重试。",
                allowRetry: originStillPending);
            UpdateInteractionsSection();
            ShowMessage(InfoBarSeverity.Informational, "请确认整会话影响",
                "该操作影响整个会话的共享保护，请在确认区选择后继续（不会自动重发）。");
        }
        catch (Exception)
        {
            if (IsCurrentBinding(source, revision, sourceGeneration, client, generation))
            {
                ShowMessage(InfoBarSeverity.Error, "整会话核对失败", "发生未预期错误；未执行任何解除。");
            }
        }
        finally
        {
            lease?.Dispose();
            if (epoch == _mutationEpoch)
            {
                _interactionBusy = false;
                SetInteractionBusy(false, string.Empty, false, string.Empty);
            }
        }
    }

    /// <summary>
    /// 整会话恢复（第二步，用户显式确认后）：在同一租约内重新读取保护来源与完整权威 pending 集合；
    /// 仅当确认快照（完整绑定 + 精确来源键）与实时状态逐项一致时，经捕获来源的 TryExecute 调用
    /// ResolveSessionUnknown（精确来源键 + Permission + 仍为未知的校验由 gate 执行）；任何不一致都不执行
    /// 解除、重新核对并再次确认（旧确认绝不复活）。allowRetry 仅在用户显式接受“可能重复生效”
    /// 且原请求仍待处理时为 true；来源已消失一律 allowRetry:false（已结算、不可重试）。
    /// </summary>
    private async Task CompleteSessionRecoveryAsync(bool allowRetry)
    {
        var source = _source;
        var client = _client;
        var sessionId = _recoveryOrigin?.SessionId ?? _selectedSessionId;
        if (source is null || client is null || sessionId is null || !_pageActive || _sessionMissing
            || _interactionBusy || source.IsRevoked || !IsInteractionSession(sessionId))
        {
            return;
        }

        var revision = _sourceRevision;
        var sourceGeneration = _sourceGeneration;
        var generation = _sessionGeneration;
        var epoch = _mutationEpoch;
        var snapshot = _recoveryOrigin;
        using var operationCts = CreateOperationToken(source);
        var ct = operationCts.Token;

        _interactionBusy = true;
        SetInteractionBusy(false, string.Empty, true, "正在解除整会话保护…");
        OpenCodeInteractionGate.Lease? lease = null;
        var requeueConfirm = false;
        try
        {
            var gate = await EnterGateAsync(source, revision, sourceGeneration, client, sessionId, generation, ct);
            if (gate.Cancelled)
            {
                return;
            }

            lease = gate.Lease;
            if (!gate.Ok || lease is null)
            {
                ShowMessage(InfoBarSeverity.Error, "共享仲裁不可用", gate.Error ?? "无法进入共享交互仲裁；保护未解除。");
                return;
            }

            var activeLease = lease!;

            var origin = activeLease.GetSessionProtection();
            if (origin is null)
            {
                _sessionProtectionHint = false;
                _recoveryOrigin = null;
                _sessionRecoveryPanel.HideConfirm();
                UpdateInteractionsSection();
                ShowMessage(InfoBarSeverity.Informational, "保护已解除",
                    "整会话保护已不存在（可能已由其他入口处理）；未执行任何写入。");
                return;
            }

            var originValue = origin.Value;

            // 第二阶段必须同时匹配：确认快照的完整绑定（来源引用 + Revision + 来源代际 + 会话 + 会话代际）
            // 与实时精确来源键（RequestId + Kind）。任一不符（含会话已切换、来源已换代、快照已被清除）
            // 都不执行解除、重新核对并再次确认——旧确认绝不复活。
            if (snapshot is not { } expected
                || !ReferenceEquals(expected.Source, source)
                || expected.Revision != revision
                || expected.SourceGeneration != sourceGeneration
                || !string.Equals(expected.SessionId, sessionId, StringComparison.Ordinal)
                || expected.SessionGeneration != generation
                || !string.Equals(expected.RequestId, originValue.RequestId, StringComparison.Ordinal)
                || expected.Kind != originValue.Kind)
            {
                requeueConfirm = true;
                return;
            }

            if (!TryStartRead(source, revision, sourceGeneration, client, generation, ct,
                    () => client.GetPendingPermissionsAsync(sessionId, ct), out var permissionsTask))
            {
                return;
            }

            IReadOnlyList<OpenCodePermissionRequest> permissions;
            try
            {
                permissions = await permissionsTask!;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (OpenCodeException ex)
            {
                if (IsCurrentBinding(source, revision, sourceGeneration, client, generation))
                {
                    ShowQueryFailure("整会话权限核对", ex);
                }

                return;
            }

            if (BindingLost(source, revision, sourceGeneration, client, generation, ct))
            {
                return;
            }

            var originStillPending = ContainsRequest(permissions, originValue.RequestId);
            var effectiveRetry = allowRetry && originStillPending;

            if (!TryResolveSessionUnknown(source, revision, sourceGeneration, client, generation, ct,
                    activeLease, originValue.RequestId, originValue.Kind, effectiveRetry))
            {
                // 保护状态已变化：不写入；重新核对。
                requeueConfirm = true;
                return;
            }

            if (BindingLost(source, revision, sourceGeneration, client, generation, ct))
            {
                return;
            }

            _sessionProtectionHint = false;
            _recoveryOrigin = null;
            _sessionRecoveryPanel.HideConfirm();
            _interactionsView.Suppress(false, originValue.RequestId);
            UpdateInteractionsSection();
            ShowMessage(InfoBarSeverity.Informational,
                effectiveRetry ? "已解除整会话保护" : "已按已结算处理",
                effectiveRetry
                    ? "本会话保护已解除；原“拒绝”请求仍待处理，请核对后重新决定（可能重复生效）。本页不会自动重发。"
                    : "本会话保护已解除，并按“已结算”记录（不可重试、不会自动重发）。");
            _ = RefreshMessagesAsync();
        }
        catch (Exception)
        {
            if (IsCurrentBinding(source, revision, sourceGeneration, client, generation))
            {
                ShowMessage(InfoBarSeverity.Error, "解除整会话保护失败", "发生未预期错误；保护状态未被解除。");
            }
        }
        finally
        {
            lease?.Dispose();
            if (epoch == _mutationEpoch)
            {
                _interactionBusy = false;
                SetInteractionBusy(false, string.Empty, false, string.Empty);
            }
        }

        if (requeueConfirm)
        {
            ShowMessage(InfoBarSeverity.Warning, "保护状态已变化",
                "整会话保护来源或确认绑定与确认时不同；未执行解除，请重新核对后再确认。");
            await BeginSessionRecoveryAsync(sessionId);
        }
    }

    // ------------------------------------------------------------------
    // 输入框：Enter 发送 / Shift+Enter 换行 / IME 组合不误发
    // ------------------------------------------------------------------

    private bool _compositionEndedWithEnter;

    private void Composer_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Shift)
        {
            _shiftDown = true;
            return;
        }

        // 兜底：若 PreviewKeyDown 路径未接管（框架差异），仍在 KeyDown 阶段执行同一判定。
        TryHandleComposerEnter(e);
    }

    /// <summary>
    /// 隧道阶段拦截（先于原生 TextBox 的 AcceptsReturn 换行处理）：Enter 发送不会被原生换行抢先。
    /// </summary>
    private void Composer_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // RichEdit/IME may consume a key-up. Only a real fresh press can recover a missed release.
        if (e.Key == VirtualKey.Enter && e.KeyStatus.RepeatCount > 0 && !e.KeyStatus.WasKeyDown)
            _enterDown = false;
        if (e.Key == VirtualKey.Escape) _composerView?.CancelDeferredCompositionSubmit();
        TryHandleComposerEnter(e);
    }

    /// <summary>
    /// Enter 发送统一判定（PreviewKeyDown 主路径与 KeyDown 兜底共用；重复触发幂等，不会重复提交）：
    /// Shift+Enter 和 IME 预编辑交给原生编辑器；已结束组合的确认键不再产生换行。
    /// </summary>
    private void TryHandleComposerEnter(KeyRoutedEventArgs e)
    {
        if (!_pageActive || _composerView is null || e.Handled) return;
        var fullScreen = FullScreenComposerActive;
        var settling = _composerView.IsCompositionSettling;
        var shift = IsShiftDown();
        if (e.Key == VirtualKey.Enter && shift) return;
        var sinceEnded = _compositionEndedWithEnter ? DateTimeOffset.UtcNow - _lastCompositionEndedAt : TimeSpan.MaxValue;
        if (fullScreen && !_composerView.IsAutocompleteVisible && !_isComposing && !settling)
        {
            if (e.Key == VirtualKey.Escape) { e.Handled = true; CloseFullScreenComposer(focus: true); return; }
            if (e.Key == VirtualKey.Enter && sinceEnded >= OpenCodeComposerInputPolicy.ImeEnterGuard && !FullScreenControlDown) return;
        }
        var held = _enterDown || (e.Key == VirtualKey.Enter && e.KeyStatus.WasKeyDown);
        var busy = _isSending || _composerPickerPending;
        if (settling && e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            if (!_compositionEndedWithEnter && !held && !busy && (!fullScreen || FullScreenControlDown)
                && _composerView.TryDeferCompositionSubmit(() =>
                {
                    if (!_pageActive || FullScreenComposerActive != fullScreen) return;
                    if (fullScreen) SubmitFullScreenComposer();
                    else RequestComposerSubmission();
                }))
                _enterDown = true;
            return;
        }
        var decision = _composerView.HandleEditorKey(e, shift, _isComposing, sinceEnded, held, busy);
        if (decision.LatchEnter) _enterDown = true;
        if (decision.Action == OpenCodeComposerKeyAction.Submit)
        {
            if (FullScreenComposerActive) SubmitFullScreenComposer();
            else RequestComposerSubmission();
        }
    }

    /// <summary>
    /// 焦点离开：组合与修饰键状态不可能继续成立，清除跟踪值，避免事件缺失导致的粘滞误判。
    /// </summary>
    private void Composer_LostFocus(object sender, RoutedEventArgs e)
    {
        _composerView?.CancelDeferredCompositionSubmit();
        // The view releases composition only after native commit callbacks have drained.
        _isComposing = _composerView?.InputEvidence.Composing == true;
        _shiftDown = false;
        _enterDown = false;
        QueueDeferredComposerOverlayRefresh();
    }

    private void Composer_KeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Shift)
        {
            _shiftDown = false;
            return;
        }

        if (e.Key == VirtualKey.Enter)
        {
            _enterDown = false;
        }
    }

    private void Composer_TextCompositionStarted(RichEditBox sender, TextCompositionStartedEventArgs args)
    {
        _compositionEndedWithEnter = false;
        _isComposing = true;
    }

    private void Composer_TextCompositionEnded(RichEditBox sender, TextCompositionEndedEventArgs args)
    {
        _compositionEndedWithEnter = IsEnterKeyDown();
        _lastCompositionEndedAt = _compositionEndedWithEnter ? DateTimeOffset.UtcNow : DateTimeOffset.MinValue;
        // CompositionSettled resumes overlays/layout. Disabling/focusing here can terminate TSF's
        // still-pending final commit and leave the next Chinese composition unable to start.
    }

    private static bool IsEnterKeyDown()
    {
        try
        {
            return (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Enter) & CoreVirtualKeyStates.Down) != 0;
        }
        catch
        {
            return true; // If the physical key state is unknown, do not turn an IME confirmation into a send.
        }
    }

    private bool IsShiftDown()
    {
        try
        {
            // 物理状态优先（元数据已核实存在：Microsoft.InteractiveExperiences 投影 / Microsoft.UI.winmd）。
            var state = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift);
            return (state & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
        }
        catch
        {
            // 极端情况下 API 不可用：回退到 KeyDown/KeyUp 跟踪值。
            return _shiftDown;
        }
    }

    private void Composer_TextChanged()
    {
        _composerView?.NotifyEditorTextChanged();
        // 草稿变化直接决定单按钮模式（发送 / 停止 / 禁用）。
        UpdateComposerButtons();
    }

    // ------------------------------------------------------------------
    // 滚动
    // ------------------------------------------------------------------

    private bool IsScrolledToBottom()
    {
        return MessageScroll.ScrollableHeight - MessageScroll.VerticalOffset <= ScrollBottomThreshold;
    }

    /// <summary>
    /// The conversation owns bottom-follow and measurement corrections. Capture the page/session/
    /// history origin here so a queued correction cannot act after a binding/workflow change.
    /// </summary>
    private void ScrollToBottom(bool animated)
    {
        var pageGeneration = _pageGeneration;
        var sessionGeneration = _sessionGeneration;
        var sessionId = _selectedSessionId;
        var historyEpoch = _messageHistoryEpoch;
        _conversationView.FollowToBottom(MessageScroll,
            () => IsScrollContextCurrent(pageGeneration, sessionGeneration, sessionId) && historyEpoch == _messageHistoryEpoch, animated);
    }

    /// <summary>滚动原点是否仍有效：页面存活、页面/会话代际未变、且仍是同一选中会话。</summary>
    private bool IsScrollContextCurrent(int pageGeneration, int sessionGeneration, string? sessionId)
    {
        return _pageActive
            && pageGeneration == _pageGeneration
            && sessionGeneration == _sessionGeneration
            && string.Equals(sessionId, _selectedSessionId, StringComparison.Ordinal);
    }

    private void MessageScroll_ViewChanged(ScrollView sender, object e)
    {
        UpdateScrollToBottomButton();
    }

    private void UpdateScrollToBottomButton()
    {
        var hasContent = _conversationView.Children.Count > 0;
        var atBottom = IsScrolledToBottom();
        SetScrollToBottomVisible(hasContent && !atBottom);
    }

    private void ScrollToBottomButton_Click(object sender, RoutedEventArgs e)
    {
        ScrollToBottom(animated: ShouldAnimateJumpToBottom());
    }

    // ------------------------------------------------------------------
    // 状态与提示
    // ------------------------------------------------------------------

    private void HandleApiException(OpenCodeApiException ex, string operation)
    {
        // HTTP 错误响应说明服务可达：只陈述“请求被拒绝”，不改写为连接失败。
        SetConnectionState(ConnectionState.Connected);
        if (ex.StatusCode == 404)
        {
            InvalidateViewAcknowledgement();
            _sessionMissing = true;
            BindComposer();
            ClearAgentSelector();
            UpdateEmptyState();
            UpdateComposerButtons();
            UpdateInteractionsSection();
        }

        ShowMessage(InfoBarSeverity.Error, operation + "被拒绝", DescribeApiError(ex, operation));
    }

    private static string DescribeApiError(OpenCodeApiException ex, string operation)
    {
        var hint = ex.StatusCode switch
        {
            400 => "请求未通过服务端校验",
            401 => "未授权（服务要求有效的部署凭据，或凭据无效）",
            404 => "会话不存在（可能已在服务端被删除）",
            409 => "冲突（会话可能正忙）",
            _ => "服务端拒绝",
        };
        return operation + "请求返回 HTTP " + ex.StatusCode + "（" + hint + "）。";
    }

    private void ShowMessage(InfoBarSeverity severity, string title, string message)
    {
        if (IsRuntimeNoticeDismissed(title, message)) return;
        // Success is already visible in place (transcript chips, composer, toolbar); no banner.
        if (severity == InfoBarSeverity.Success) return;
        MessageBar.ActionButton = null; // 撤回“复制内容”等一次性操作按钮不跨消息残留。
        MessageBar.Severity = severity;
        MessageBar.Title = OpenCodeDisplayText.ErrorSummary(title);
        MessageBar.Message = OpenCodeDisplayText.ErrorPreview(message);
        MessageBar.IsOpen = true;
    }

    private void ShowNotConfigured(string title, string detail)
    {
        NotConfiguredTitle.Text = title;
        NotConfiguredDetail.Text = detail;
        NotConfiguredPanel.Visibility = _draftRecoveryPending ? Visibility.Collapsed : Visibility.Visible;
        WorkspaceGrid.Visibility = _draftRecoveryPending ? Visibility.Visible : Visibility.Collapsed;
        if (_draftRecoveryPending)
        {
            _homeActive = false; _newSessionDraftActive = false;
            VisualStateManager.GoToState(this, "NewSessionLayout", false);
            SetBlankComposerPlacement(true); // Existing editor, readonly/copyable; no second recovery surface.
        }
        SetConnectionState(ConnectionState.NotConfigured);
        UpdateComposerButtons();
    }

    private void ShowWorkspace()
    {
        NotConfiguredPanel.Visibility = Visibility.Collapsed;
        WorkspaceGrid.Visibility = Visibility.Visible;
        if (_connection == ConnectionState.NotConfigured)
        {
            SetConnectionState(ConnectionState.Unknown);
        }

        UpdateComposerButtons();
    }

    private void SetConnectionState(ConnectionState state)
    {
        if (_connection == state)
        {
            return;
        }

        _connection = state;
        UpdateConnectionStatus();
        ShowWaitingTabs(noAnswer: state == ConnectionState.Failed); // Restored tabs the server has not confirmed yet.
    }

    private FluentCode.Services.OpenCode.Connection.OpenCodeConnectionStatus? _shownSshAlert;

    private void UpdateConnectionStatus()
    {
        RefreshWslQuickAccess();
        string text;
        string brushKey;
        string tooltip;

        switch (_connection)
        {
            case ConnectionState.NotConfigured:
                text = "尚未就绪";
                brushKey = "TextFillColorTertiaryBrush";
                tooltip = "等待应用提供 OpenCode 连接（不会使用匿名回退）";
                break;
            case ConnectionState.Connected:
                text = "已连接";
                brushKey = "SystemFillColorSuccessBrush";
                tooltip = "最近一次请求已收到服务响应（不代表执行完成）";
                break;
            case ConnectionState.Failed:
                text = "连接失败";
                brushKey = "SystemFillColorCriticalBrush";
                tooltip = "最近一次请求失败；详情见提示条";
                break;
            default:
                text = "尚未连接";
                brushKey = "TextFillColorTertiaryBrush";
                tooltip = "已配置，但尚无收到服务响应的请求";
                break;
        }

        var recoveryStatus = (Application.Current as App)?.OpenCodeRecoveryStatus;
        if (recoveryStatus is not null)
        {
            // 顶栏只放短状态；完整步骤 / 原因进入提示与连接浮层（_connectionStatusDetail）。
            text = recoveryStatus.Label;
            tooltip = recoveryStatus.Detail;
            brushKey = recoveryStatus.Failed ? "SystemFillColorCriticalBrush"
                : recoveryStatus.Warning ? "SystemFillColorCautionBrush" : "TextFillColorSecondaryBrush";
        }
        // 独立、可关闭的非模态安全提示，不被普通请求结果覆盖；同一状态不反复打开。
        if (_shownSshAlert != recoveryStatus)
        {
            _shownSshAlert = recoveryStatus;
            ShowSshAlert(recoveryStatus);
        }
        ConnectionStatusText.Text = text;
        // ThemeResource 样式（XamlReader 构造、按键缓存）：主题切换时由框架重取，不是一次性画刷。
        if (OpenCodeInsightsTheme.Dot(brushKey) is { } dotStyle)
        {
            ConnectionDot.Style = dotStyle;
        }

        _connectionStatusDetail = tooltip;
        tooltip = text;
        ToolTipService.SetToolTip(ConnectionStatusButton, tooltip);
        AutomationProperties.SetName(ConnectionStatusButton, "连接状态：" + text);
        RenderConnectionFlyoutIfOpen();
    }

    private void UpdateComposerButtons()
    {
        UpdateArchivedSessionBanner();
        RefreshChildStopButton();
        if (_composerController is null) return;
        var hasClient = _client is not null;
        // The blank "新会话" tab has no session yet; its Send creates one first (no Stop: never Working).
        var hasSession = _pageActive && hasClient && (_selectedSessionId is not null || _newSessionDraftActive) && !_sessionMissing;
        var snapshot = GetComposerSnapshot();
        var isWorking = hasSession && _selectedSessionId is { } selected && IsComposerSessionWorking(selected);
        ObserveRollbackRun(isWorking);

        // 权限遮罩盖住输入区时输入框仍留在可视树中（保留草稿/输入法状态），仅禁用（重设计 v3 §5）。
        Composer.IsEnabled = _pageActive && (_draftRecoveryPending || hasClient && !ComposerCoveredByOverlay);

        // 单按钮禁用矩阵：有草稿 → 发送（发送中禁用防重复提交）；无草稿且当前选中会话
        // 处于本页已观察到的 Working → 停止；idle / Unknown / 无会话 / 会话缺失一律禁用。
        var route = OpenCodeComposerInputPolicy.Route(snapshot.SelectedCommand is not null, snapshot.Attachments.Count, snapshot.Text);
        var buttons = OpenCodeComposerInputPolicy.Buttons(hasSession && snapshot.IsActive, snapshot.HasDraft,
            isWorking, _isSending, snapshot.IsBusy, route, snapshot.CanSubmit);
        SendStopButton.IsEnabled = (buttons.CanSend || buttons.CanStop) && NativeSendStopDisplayAllowed()
            && !ComposerCoveredByOverlay;
        SendProgress.IsActive = buttons.ShowProgress;
        var progressStatus = OpenCodeAccessibilityText.SendProgressStatus(_isSending, isWorking, buttons.ShowProgress);
        AutomationProperties.SetName(SendProgress, progressStatus);
        AutomationProperties.SetItemStatus(SendProgress, progressStatus);
        // The legacy ring is collapsed; expose active progress on the existing visible button too.
        AutomationProperties.SetItemStatus(SendStopButton, _isSending || isWorking || buttons.ShowProgress ? progressStatus : string.Empty);
        SetSendStopMode(OpenCodeComposerSendPresentation.Map(buttons), snapshot.HasDraft);
        UpdateComposerSecondaryActions(isWorking, buttons.CanSend && SendStopButton.IsEnabled, snapshot);
    }

    private SessionSwitchPerformance? _deferredWarmSwitchMetadata;
    private bool WarmSwitchMetadataPending => _deferredWarmSwitchMetadata is { } sample
        && IsCurrentSwitchPerformance(sample) && SourceReady && !_sessionMissing && !_homeActive && !_newSessionDraftActive;

    partial void DeferWarmSwitchMetadata()
    {
        if (_sessionSwitchPerformance is not { } sample || !IsCurrentSwitchPerformance(sample)
            || sample.Frame.Task.IsCompleted || ReferenceEquals(_deferredWarmSwitchMetadata, sample)) return;
        _deferredWarmSwitchMetadata = sample;
        RunAfterTranscriptFirstFrame(() =>
        {
            if (!ReferenceEquals(_deferredWarmSwitchMetadata, sample)) return;
            _deferredWarmSwitchMetadata = null;
            if (IsCurrentSwitchPerformance(sample) && SourceReady) RefreshRightPanelMetadata();
        });
    }

    private void UpdateEmptyState()
    {
        RefreshRightPanelMetadata();
        RefreshWslQuickAccess();
        string? text = null;
        if (_selectedSessionId is null)
        {
            text = "请选择或新建会话。";
        }
        else if (_sessionMissing)
        {
            text = "该会话在服务端不存在（HTTP 404）；请从左侧选择其他会话。";
        }
        else if (_conversationView.Children.Count == 0)
        {
            text = _messagesLoadError ?? (_firstMessagesLoading ? MessagesLoadingText()
                : _messagesResponseEmpty ? "该会话暂无消息。"
                : IsSeekingRevertBoundary ? "正在读取更早的消息…"
                : "暂无可显示的消息");
        }

        EmptyStateText.Text = text ?? string.Empty;
        EmptyStateText.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateScrollToBottomButton();
    }

    private void UpdateWaitingText()
    {
        RefreshSessionStateUi();
        UpdateQueuedPrompts();
        // Queued prompts are listed above the composer (OpenCodeQueuedPromptsView); the side panel no longer repeats a count.
        WaitingText.Text = string.Empty;
        WaitingText.Visibility = Visibility.Collapsed;
    }

    private void RaiseSessionTracked(string sessionId, OpenCodeSessionTrackReason reason)
    {
        if (!_pageActive || string.IsNullOrEmpty(sessionId))
        {
            return;
        }

        var handler = SessionTracked;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(this, new OpenCodeSessionTrackedEventArgs(sessionId, reason));
        }
        catch
        {
            // 订阅者异常不影响本页（宿主负责其自身异常处理）。
        }
    }

    private void RaiseSessionRetired(OpenCodePageSource source, string sessionId)
    {
        try { SessionRetired?.Invoke(this, new(source, sessionId)); }
        catch { /* Host callback failures must not interrupt tab removal. */ }
    }

    /// <summary>输入已接纳并排程：回合进入 Working（绝非完成）。</summary>
    private void MarkWorking(string sessionId)
    {
        if (!_pageActive || string.IsNullOrEmpty(sessionId))
        {
            return;
        }

        _workingSessions.Add(sessionId);
        RaiseExecutionState(new OpenCodeExecutionStateChangedEventArgs(sessionId, OpenCodeExecutionState.Working, null));
    }

    /// <summary>
    /// 从消息投影读取回合级终态（仅 idle）：同一会话首次观察到的 idle 仅作基线（不报），
    /// 其后出现的新 idle id 且 outcome 已核实才报告终态；绝不把 prompt 回执当完成。
    /// </summary>
    private void ObserveExecutionState(string sessionId, IReadOnlyList<OpenCodeMessage> orderedMessages)
    {
        if (!_pageActive || string.IsNullOrEmpty(sessionId))
        {
            return;
        }

        var idle = OpenCodeExecutionStateReader.LatestIdle(orderedMessages);
        if (_historyExecutionRebaseline && sessionId == _selectedSessionId)
        {
            // Reset history is not a new terminal event. Preserve newly published Working until
            // the accepted user message is actually witnessed in authoritative server order.
            // Exact message identity only: no text/timestamp/lexical-ID correlation and no claim
            // that a later round-level idle is a per-prompt success response.
            var promptIndex = -1;
            var idleIndex = -1;
            for (var i = 0; i < orderedMessages.Count; i++)
            {
                if (_historyAcceptedPromptId is { } prompt && orderedMessages[i].Type == OpenCodeMessageTypes.User
                    && orderedMessages[i].Id == prompt) promptIndex = i;
                if (ReferenceEquals(orderedMessages[i], idle)) idleIndex = i;
            }
            if (!_workingSessions.Contains(sessionId) || promptIndex < 0 || idleIndex < promptIndex)
            {
                if (idle?.Id is { Length: > 0 } historical) _lastIdleBySession[sessionId] = historical;
                if (!_workingSessions.Contains(sessionId) || promptIndex >= 0)
                {
                    _historyExecutionRebaseline = false;
                    _historyAcceptedPromptId = null;
                }
                return;
            }
            // The first fresh window can already include the accepted user and its following
            // completed round. Do not discard that genuine terminal merely to seed a baseline.
            _historyExecutionRebaseline = false;
            _historyAcceptedPromptId = null;
            _lastIdleBySession.Remove(sessionId);
        }
        if (idle is null || idle.Id is not { Length: > 0 } idleId)
        {
            return;
        }

        _lastIdleBySession.TryGetValue(sessionId, out var previousIdleId);
        if (string.Equals(previousIdleId, idleId, StringComparison.Ordinal))
        {
            return;
        }

        var wasWorking = _workingSessions.Remove(sessionId);
        // Polling can observe the terminal after the send/interrupt handler's finally has
        // already rendered Stop. Recompute from the cleared flag, without settling any
        // submission protection or treating a receipt as completion.
        if (wasWorking && sessionId == _selectedSessionId) UpdateComposerButtons();
        var hadBaseline = previousIdleId is not null;
        _lastIdleBySession[sessionId] = idleId;

        var mapped = OpenCodeExecutionStateReader.MapOutcome(idle.Outcome);
        if (mapped is null || (!wasWorking && !hadBaseline))
        {
            // 未核实 outcome，或本页在该会话首次观察到的 idle（可能是历史终态）：不猜测、不报告。
            return;
        }

        RaiseExecutionState(new OpenCodeExecutionStateChangedEventArgs(sessionId, mapped.Value, idleId));
    }

    /// <summary>
    /// The first page of a switch can be shorter than the turn that is running, and then holds no finished run to
    /// compare the next one with. The older page supplies it: the last finished run of the loaded history becomes
    /// the baseline, as a longer first page would have made it. This records and never reports: with no baseline
    /// and the session not working, <see cref="ObserveExecutionState"/> takes the run as first seen. A working
    /// session is left alone, because there a first-seen run is reported and this one is history; so is a reset
    /// history that still waits for its accepted prompt.
    /// </summary>
    partial void OnMessageHistoryGrown(string sessionId)
    {
        if (sessionId == _selectedSessionId && !_lastIdleBySession.ContainsKey(sessionId)
            && !_workingSessions.Contains(sessionId) && !_historyExecutionRebaseline)
            ObserveExecutionState(sessionId, ProjectMessageHistory(MergeMessageHistory()));
    }

    private void RaiseExecutionState(OpenCodeExecutionStateChangedEventArgs args)
    {
        var handler = ExecutionStateChanged;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(this, args);
        }
        catch
        {
            // 订阅者异常不影响本页。
        }
    }

    // ------------------------------------------------------------------
    // 通知导航整合（App 来源 + 页面公开导航入口；入口只定位、绝不授权）
    // ------------------------------------------------------------------

    /// <summary>
    /// 兼容旧宿主的来源身份<strong>导航提示</strong>（由 MainWindow 注入的不透明代际，如 <c>ep-&lt;hex&gt;</c>）。
    /// 仅用于提示“可能已换代、可重读来源并重试排队导航”；<strong>绝不授权任何客户端、绝不参与来源绑定判断</strong>。
    /// 页面提交一律以 App 发布的 <see cref="OpenCodePageSource"/>（引用 + Revision）为准。
    /// </summary>
    public static string? TrustedEndpointIdentity
    {
        get { lock (NavigationSync) return _trustedEndpointIdentity; }
    }

    /// <summary>
    /// 由 App/MainWindow 注入当前来源身份提示（配置换代时同步更新；null/空白表示清除）。
    /// 仅记录提示值并触发一次“重读 App 来源 + 重试排队导航”；<strong>不切换后端、不发送任何请求、
    /// 不更新来源绑定、不授权任何客户端</strong>。非法（非不透明标识）身份抛出
    /// <see cref="ArgumentException"/>（不静默接受）。
    /// </summary>
    public static void SetTrustedEndpointIdentity(string? endpointIdentity)
    {
        var normalized = string.IsNullOrWhiteSpace(endpointIdentity) ? null : endpointIdentity;
        if (normalized is not null && !IsValidEndpointIdentity(normalized))
        {
            throw new ArgumentException(
                "可信来源身份必须是 1-128 个 ASCII 字母/数字/'.'/'_'/':'/'-' 的不透明标识，不能是 URL 或含凭据的字符串。",
                nameof(endpointIdentity));
        }

        bool changed;
        lock (NavigationSync)
        {
            changed = !string.Equals(_trustedEndpointIdentity, normalized, StringComparison.Ordinal);
            _trustedEndpointIdentity = normalized;
        }

        if (!changed)
        {
            return;
        }

        var handler = TrustedEndpointIdentityChanged;
        if (handler is null)
        {
            return;
        }

        foreach (EventHandler subscriber in handler.GetInvocationList())
        {
            try
            {
                subscriber(null, EventArgs.Empty);
            }
            catch
            {
                // 订阅者异常不影响身份切换。
            }
        }
    }

    private static bool IsValidEndpointIdentity(string identity)
    {
        if (identity.Length is < 1 or > 128)
        {
            return false;
        }

        foreach (var c in identity)
        {
            var ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
                || c == '.' || c == '_' || c == ':' || c == '-';
            if (!ok)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 通知导航入口：按目标定位会话并聚焦 Permission/Form 卡片（Completion 为滚动时间线）。
    /// 仅用于定位与聚焦，<strong>绝不授权、绝不 POST、绝不切换后端</strong>；来源身份不匹配则拒绝。
    /// 页面/身份未就绪时目标入队，待就绪后处理；结构化结果经 <see cref="NavigationHandled"/> 暴露。
    /// </summary>
    public Task NavigateToNotificationAsync(NotificationNavigationTarget target, NotificationInteractionResult? result = null)
    {
        ArgumentNullException.ThrowIfNull(target);

        if (target.Source != NotificationSource.OpenCode)
        {
            RaiseNavigationHandled(OpenCodeNavigationStatus.Refused, "非 OpenCode 来源的导航目标；已拒绝。", target);
            return Task.CompletedTask;
        }

        if (result is not null
            && ((result.EndpointIdentity is { } rid && !string.Equals(rid, target.EndpointIdentity, StringComparison.Ordinal))
                || (result.SessionId is { } rsid && !string.Equals(rsid, target.SessionId, StringComparison.Ordinal))
                || (result.RequestId is { } rrid && !string.Equals(rrid, target.RequestId, StringComparison.Ordinal))))
        {
            RaiseNavigationHandled(OpenCodeNavigationStatus.Refused, "导航结果与目标不一致；已拒绝，不定位、不提交。", target);
            return Task.CompletedTask;
        }

        var source = _source;
        if (source is { IsRevoked: false }
            && !string.Equals(source.Identity, target.EndpointIdentity, StringComparison.Ordinal))
        {
            RaiseNavigationHandled(OpenCodeNavigationStatus.Refused, "目标来源与当前连接来源不匹配（可能已换代）；已拒绝。", target);
            return Task.CompletedTask;
        }

        if (!_pageActive || !SourceReady)
        {
            if (EnqueueNavigation(target, result))
            {
                RaiseNavigationHandled(OpenCodeNavigationStatus.Queued,
                    "OpenCode 连接尚未就绪：导航目标已排队。", target);
            }
            else
            {
                RaiseNavigationHandled(OpenCodeNavigationStatus.NeedsApp, "导航队列已满；未排队，请稍后重试。", target);
            }

            return Task.CompletedTask;
        }

        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => _ = ProcessNavigationTargetAsync(target, result));
            return Task.CompletedTask;
        }

        return ProcessNavigationTargetAsync(target, result);
    }

    private static bool EnqueueNavigation(NotificationNavigationTarget target, NotificationInteractionResult? result)
    {
        lock (NavigationSync)
        {
            if (!QueuedNavigation.Add(target))
            {
                return true; // 相同目标已在队列/处理中。
            }

            if (PendingNavigation.Count >= 64)
            {
                QueuedNavigation.Remove(target);
                return false;
            }

            PendingNavigation.Enqueue((target, result));
            return true;
        }
    }

    private async Task TryDrainNavigationQueueAsync()
    {
        OpenHeldSessionLink();
        if (!_pageActive || !SourceReady)
        {
            return;
        }

        lock (NavigationSync)
        {
            if (_navigationDraining)
            {
                return;
            }

            _navigationDraining = true;
        }

        try
        {
            while (true)
            {
                (NotificationNavigationTarget Target, NotificationInteractionResult? Result) item;
                lock (NavigationSync)
                {
                    if (PendingNavigation.Count == 0 || !_pageActive || !SourceReady)
                    {
                        return;
                    }

                    item = PendingNavigation.Dequeue();
                    QueuedNavigation.Remove(item.Target);
                }

                await ProcessNavigationTargetAsync(item.Target, item.Result);
            }
        }
        finally
        {
            lock (NavigationSync)
            {
                _navigationDraining = false;
            }
        }
    }

    private async Task ProcessNavigationTargetAsync(NotificationNavigationTarget target, NotificationInteractionResult? result)
    {
        CancelSavedTabSelection(); // A notification's session outranks the saved selection.
        if (!_pageActive)
        {
            EnqueueNavigation(target, result);
            return;
        }

        var source = _source;
        if (source is null || source.IsRevoked)
        {
            // 来源未就绪：目标重新入队，待来源就绪后再处理。
            EnqueueNavigation(target, result);
            return;
        }

        if (!string.Equals(source.Identity, target.EndpointIdentity, StringComparison.Ordinal))
        {
            RaiseNavigationHandled(OpenCodeNavigationStatus.Refused, "目标来源与当前连接来源不匹配（可能已换代）；未定位。", target);
            return;
        }

        var client = _client;
        if (client is null)
        {
            RaiseNavigationHandled(OpenCodeNavigationStatus.NeedsApp, "本页连接尚未就绪：无法定位目标会话。", target);
            return;
        }

        var revision = _sourceRevision;
        var sourceGeneration = _sourceGeneration;
        var generation = _sessionGeneration;
        using var operationCts = CreateOperationToken(source);
        var ct = operationCts.Token;

        OpenCodeSessionInfo? located;
        try
        {
            located = await LocateSessionAsync(client, target.SessionId, ct);
        }
        catch (OperationCanceledException)
        {
            if (!_pageActive)
            {
                EnqueueNavigation(target, result);
            }

            return;
        }
        catch (OpenCodeException ex)
        {
            RaiseNavigationHandled(OpenCodeNavigationStatus.ReadFailed, DescribeNavigationReadFailure(ex), target);
            return;
        }

        if (BindingLost(source, revision, sourceGeneration, client, generation, ct))
        {
            EnqueueNavigation(target, result);
            return;
        }

        if (located is null)
        {
            RaiseNavigationHandled(OpenCodeNavigationStatus.Gap,
                "目标会话未在本次查找范围（有界分页）内找到；这不代表它一定不存在，请手动在会话列表中选择。", target);
            return;
        }

        var navigationPageGeneration = _pageGeneration;
        int navigationSessionGeneration;
        try
        {
            InsertSessionItemFirst(located); // Catalog metadata only; does not select a tab.
            navigationSessionGeneration = await NavigateToSessionAsync(
                target.SessionId,
                CreateVerifiedParentTarget(located, target.SessionId));
        }
        catch (OperationCanceledException)
        {
            if (!_pageActive)
            {
                EnqueueNavigation(target, result);
            }

            return;
        }
        catch (OpenCodeException ex)
        {
            RaiseNavigationHandled(OpenCodeNavigationStatus.ReadFailed, DescribeNavigationReadFailure(ex), target);
            return;
        }

        if (navigationSessionGeneration < 0) return; // Draft guard already showed the reason; no shell warning.

        // 本次导航的完整生效证明：页面代际、viewed 快照修订、返回的会话代际与来源/客户端绑定须全部匹配。
        if (navigationPageGeneration != _pageGeneration
            || !string.Equals(_selectedSessionId, target.SessionId, StringComparison.Ordinal)
            || !IsCurrentBinding(source, revision, sourceGeneration, client, navigationSessionGeneration))
        {
            return;
        }

        if (_sessionMissing)
        {
            RaiseNavigationHandled(OpenCodeNavigationStatus.ReadFailed, "目标会话在服务端不存在（HTTP 404）。", target);
            return;
        }

        if (target.Kind == NotificationNavigationKind.Completion)
        {
            ScrollToBottom(animated: false);
            ApplyNavigationResult(result, target);
            RaiseNavigationHandled(OpenCodeNavigationStatus.Succeeded, "已定位会话（Completion：仅定位，不代表完成）。", target);
            return;
        }

        var isForm = target.Kind == NotificationNavigationKind.Form;
        if (!_interactionsView.TryFocusCard(isForm, target.RequestId))
        {
            ApplyNavigationResult(result, target);
            RaiseNavigationHandled(OpenCodeNavigationStatus.TargetNotFound,
                isForm
                    ? "目标表单当前不处于待处理状态（可能已结算）；未提交任何回答。"
                    : "目标权限请求当前不处于待处理状态（可能已结算）；未提交任何决定。", target);
            return;
        }

        ApplyNavigationResult(result, target);
        RaiseNavigationHandled(OpenCodeNavigationStatus.Succeeded,
            isForm ? "已定位并聚焦表单卡片。" : "已定位并聚焦权限卡片。", target);
    }

    /// <summary>
    /// 按目标会话定位：先取最近一页，再沿 cursor.next 分页（有界：初始一页 + 至多 8 页 × 100），
    /// 不依赖“前 50 条”。预算耗尽或列表到底均返回 null，由调用方按“未在本次查找范围找到、请手动选择”提示。
    /// </summary>
    private static async Task<OpenCodeSessionInfo?> LocateSessionAsync(
        OpenCodeClient client, string sessionId, CancellationToken ct)
    {
        var page = await client.ListSessionsAsync(
            new OpenCodeSessionListQuery { Order = OpenCodeSessionOrders.Desc, Limit = 100 }, ct);

        for (var pages = 1; ; pages++)
        {
            foreach (var session in page.Data ?? new List<OpenCodeSessionInfo>())
            {
                if (string.Equals(session?.Id, sessionId, StringComparison.Ordinal))
                {
                    return session;
                }
            }

            var cursor = page.Cursor?.Next;
            if (string.IsNullOrEmpty(cursor) || pages >= 8)
            {
                return null;
            }

            page = await client.ListSessionsAsync(new OpenCodeSessionListQuery { Cursor = cursor, Limit = 100 }, ct);
        }
    }

    /// <summary>导航用会话切换：保存当前输入草稿后，切换会话并刷新消息与卡片。</summary>
    private async Task<int> NavigateToSessionAsync(string sessionId, SessionReturnTarget? returnTarget = null)
    {
        if (!TryPrepareDraftSlotNavigation()) return -1;

        InvalidateViewAcknowledgement();
        ClearSessionReturnContext();
        _homeActive = false;
        _newSessionDraftActive = false;
        _activeBlankSlotId = null;
        _selectedSessionId = sessionId;
        _sessionMissing = false;
        _sessionGeneration++;
        BeginSessionMessageBinding(sessionId, KnownSessionDirectory(sessionId));
        BindComposer();

        // 通知/子会话导航的强制切换同样使 view ACK 活动快照立即失效（新窗口 Apply 后再尝试）。
        InvalidateViewAcknowledgement();
        CancelSessionOperations();
        _sessionCts = new CancellationTokenSource();
        InstallSessionReturnContext(returnTarget);
        var sessionGeneration = _sessionGeneration;
        SelectSessionItem(sessionId);

        EnsureConversationImages();
        _interactionsView.ClearAll();
        // 同 SwitchToSessionAsync：切换会话即清除旧会话的恢复提示、确认快照与确认面板。
        _sessionProtectionHint = false;
        ConfigureAgentSelectorForSession(sessionId);
        _recoveryOrigin = null;
        _sessionRecoveryPanel.HideConfirm();
        _sessionRecoveryPanel.SetBusy(false, null);
        _mutationEpoch++;
        _interactionBusy = false;
        _pendingAckIds.Clear();
        PermissionBar.IsOpen = false;
        UpdateWaitingText();
        UpdateEmptyState();
        UpdateComposerButtons();
        UpdateInteractionsSection();

        RaiseSessionTracked(sessionId, OpenCodeSessionTrackReason.Selected);
        await RefreshMessagesAsync(initial: true);
        return sessionGeneration;
    }

    private static string DescribeNavigationReadFailure(OpenCodeException ex) => ex switch
    {
        OpenCodeTimeoutException => "定位目标会话超时（客户端 30 秒内未完成）；未定位。",
        OpenCodeProtocolException => "定位响应不符合已核实的 V2 契约；未定位。",
        OpenCodeApiException api => "定位请求被拒绝（HTTP " + api.StatusCode + "）；未定位。",
        _ => "无法连接 OpenCode 服务；未定位。",
    };

    /// <summary>
    /// 应用随导航传入的通知入口结果：<see cref="NotificationInteractionStatus.Succeeded"/> 只表示
    /// 服务器已接受该决定（HTTP 204），<strong>绝不是 AI 完成</strong>；未知结果保持保护、绝不自动重发。
    /// </summary>
    private void ApplyNavigationResult(NotificationInteractionResult? result, NotificationNavigationTarget target)
    {
        if (result is null)
        {
            return;
        }

        var isForm = target.Kind == NotificationNavigationKind.Form;
        switch (result.Status)
        {
            case NotificationInteractionStatus.Succeeded:
            case NotificationInteractionStatus.Expired:
            case NotificationInteractionStatus.Duplicate:
                _interactionsView.Suppress(isForm, target.RequestId);
                UpdateInteractionsSection();
                break;
            case NotificationInteractionStatus.OutcomeUnknown:
                if (isForm)
                {
                    _interactionsView.MarkFormBlocked(target.RequestId,
                        "共享仲裁保护：结果未知（可能已提交）；不会自动重发，请点击“重新查询状态”核实。");
                }
                else if (target.Kind == NotificationNavigationKind.Permission)
                {
                    _interactionsView.MarkPermissionBlocked(target.RequestId,
                        "共享仲裁保护：结果未知（可能已提交）；不会自动重发，请点击“重新查询状态”核实。");
                }

                ShowMessage(InfoBarSeverity.Warning, "提交结果未知",
                    "通知入口的提交结果未知；本页不会自动重发，请在卡片中“重新查询状态”核实。");
                break;
            case NotificationInteractionStatus.NeedsApp:
                ShowMessage(InfoBarSeverity.Informational, "请在应用内处理",
                    "通知入口未能处理该交互（NeedsApp）；请在本页卡片中核对后处理。");
                break;
            case NotificationInteractionStatus.Failed:
            case NotificationInteractionStatus.InvalidInput:
            case NotificationInteractionStatus.Cancelled:
            case NotificationInteractionStatus.Unavailable:
                ShowMessage(InfoBarSeverity.Informational, "通知入口未提交",
                    "通知入口未完成该交互（" + result.Status + "）；请在卡片中核对后处理。");
                break;
            default:
                // Prepared / Submitted / Navigate 等：仅提示，绝不据此推断成功或自动提交。
                ShowMessage(InfoBarSeverity.Informational, "通知入口状态",
                    "通知入口状态：" + result.Status + "；本页未自动提交。");
                break;
        }
    }

    private void RaiseNavigationHandled(OpenCodeNavigationStatus status, string detail, NotificationNavigationTarget? target)
    {
        var handler = NavigationHandled;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(this, new OpenCodeNavigationResultEventArgs(status, detail, target));
        }
        catch
        {
            // 订阅者异常不影响本页。
        }
    }

    private void OpenCodePage_TrustedEndpointIdentityChanged(object? sender, EventArgs e)
    {
        // 兼容旧宿主注入的导航提示：只重读 App 当前来源并重试排队导航；
        // 该静态身份绝不用于授权任何客户端、绝不更新本页来源绑定。
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_pageActive)
            {
                return;
            }

            ApplyCurrentSource();
            _ = TryDrainNavigationQueueAsync();
        });
    }

    private void SettingsRequestButton_Click(object sender, RoutedEventArgs e)
    {
        var handler = SettingsRequested;
        if (handler is null)
        {
            ShowMessage(
                InfoBarSeverity.Informational,
                "设置入口尚未接入",
                "宿主可通过 OpenCodePage.SettingsRequested 事件接线到设置界面；当前请直接编辑 settings.json 中的 openCode.baseUrl。");
            return;
        }

        handler(this, EventArgs.Empty);
    }

}
