using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Models;
using FluentCode.Pages.OpenCode;
using FluentCode.Pages.Settings;
using FluentCode.Services.Appearance;
using FluentCode.Services.Configuration;
using FluentCode.Services.OpenCode;
using FluentCode.Services.OpenCode.Connection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace FluentCode.Pages.Account;

/// <summary>唯一 OpenCode 连接表单（设置 › 账号与连接、首次运行欢迎页）。秘密仅留在密码控件/内存中；离开即清空，不自动兑换或重试。</summary>
/// <remarks>
/// 视觉层级（仅原生控件 + 主题画刷）：当前连接卡片 → 连接方式（原生 RadioButtons，一眼可见）→ 所选方式的表单
/// → 唯一主操作“连接 OpenCode”（强调色按钮）→ 状态条（失败 / 待保存 / 成功按 InfoBar 语义着色，并配图标，不只靠颜色）。
/// 说明文字一律使用次要 Caption 样式降低密度；滚动交给 ContentDialog 自带的滚动视图（不再嵌套第二个 ScrollViewer）。
/// </remarks>
public sealed class OpenCodeConnectionView : UserControl
{
    private readonly SettingsService _settings;
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _dispatcher;
    private readonly OpenCodeConnectionCommitter _committer;
    private readonly WslOpenCodeServiceLocator _locator = new(new WslOpenCodeCommandRunner());
    private readonly RadioButtons _flow = new() { Header = "连接方式", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _distributions = new() { Header = "WSL 发行版", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _refresh = new() { Content = "刷新 WSL 发行版" };
    private const string SshHostPlaceholder = "选择或输入，如 myserver、user@host:22";
    private static readonly string SshClientMissingText = new SshOpenCodeException(SshFailureKind.MissingOpenSsh).Message;
    private readonly ComboBox _sshHost = new() { Header = "SSH 主机", IsEditable = true, PlaceholderText = SshHostPlaceholder, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _refreshSsh = new() { Content = "刷新 SSH 主机" };
    // 字段自带说明（原生 Description），提示与字段成组，而不是另起一段；原生模板不留上间距，补 4px。
    private readonly TextBox _sshCommand = new() { Header = "远程 opencode 路径（可选）", PlaceholderText = "默认 opencode",
        Description = FieldHint("远程找不到 opencode 时再填写，例如 ~/.local/bin/opencode") };
    private readonly TextBox _address = new() { Header = "远程地址（绝对 http/https URL）", PlaceholderText = "https://服务器" };
    private readonly TextBox _username = new() { Header = "用户名" };
    private readonly PasswordBox _password = new() { Header = "密码（不回显已保存凭据）", PasswordRevealMode = PasswordRevealMode.Hidden };
    private readonly PasswordBox _pairLink = new() { Header = "远程配对链接", PlaceholderText = "https://服务器/auth/connect/…", PasswordRevealMode = PasswordRevealMode.Hidden };
    private readonly TextBlock _summary = Text(string.Empty, OpenCodeInteractionUi.BodyStrongStyleKey);
    // 状态分两种呈现：进行中 / 提示 = 无底色的一行（图标或进度环 + 次要正文）；结果（成功 / 警告 / 失败）= 原生 InfoBar。
    private readonly TextBlock _status = Text(string.Empty, OpenCodeInteractionUi.BodySubtleStyleKey);
    private readonly FontIcon _statusIcon = new() { Glyph = "\uE946", FontSize = 16, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
    private readonly ProgressRing _progress = new() { Width = 16, Height = 16, MinWidth = 0, MinHeight = 0, IsActive = false, Visibility = Visibility.Collapsed,
        VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
    private readonly Grid _statusRow = new() { ColumnSpacing = 8, Visibility = Visibility.Collapsed };
    private readonly InfoBar _result = new() { IsClosable = false, IsOpen = false, Visibility = Visibility.Collapsed };
    private readonly Button _statusAction = new();
    private Func<Task>? _statusActionHandler;
    private bool _busyVisual;
    private readonly TextBlock _pairHint = Hint("一次性链接只在点击连接时兑换；失败不自动重试。兑换成功后可在本窗口重试验证与保存，不再兑换。");
    // 待保存提示：原生 InfoBar Warning（语义色 + 图标 + 描边，Light / Dark / 高对比度由控件自身处理），
    // 不再手工给 Border 涂注意色；关闭按钮不显示，避免用户误以为可以“忽略待保存结果”。
    private readonly InfoBar _pairPending = new() { IsClosable = false, Severity = InfoBarSeverity.Warning, IsOpen = false, Visibility = Visibility.Collapsed };
    private readonly Button _connect = new() { Content = "连接 OpenCode", MinWidth = 120, Style = OpenCodeInteractionUi.TryStyle("AccentButtonStyle") };
    private readonly Button _discardPair = new() { Content = "放弃配对结果", Visibility = Visibility.Collapsed };
    private readonly Button _cancel = new() { Content = "取消操作", Visibility = Visibility.Collapsed };
    private readonly StackPanel _wsl = new() { Spacing = 12 };
    private readonly StackPanel _remote = new() { Spacing = 12 };
    private readonly StackPanel _pairing = new() { Spacing = 12 };
    private readonly StackPanel _ssh = new() { Spacing = 12 };
    private CancellationTokenSource? _operation;
    private OpenCodePairingResult? _pairingResult;
    private bool _closed;
    private bool _loaded;
    private bool _sshHostsLoaded;
    private bool _distributionsLoaded;
    private bool _hostKeyDeclined;
    private ContentDialog? _hostKeyDialog;

    public bool IsBusy => _operation is not null;

    /// <param name="showCurrentConnection">欢迎页（尚未添加任何 OpenCode）不显示“当前配置”卡片。</param>
    public OpenCodeConnectionView(SettingsService settings, DpapiSecretStore secrets, bool showCurrentConnection = true)
    {
        _settings = settings;
        _dispatcher = DispatcherQueue;
        _committer = new(OpenCodeConnectionCommitter.VerifyWithOpenCodeAsync, secrets.SetAsync,
            settings.UpdateAsync, async (id, ct) => { await secrets.RemoveAsync(id, ct); });
        AutomationProperties.SetAutomationId(this, "AccountOpenCodeConnection");
        AutomationProperties.SetAutomationId(_flow, "AccountOpenCodeFlow");
        AutomationProperties.SetAutomationId(_distributions, "AccountOpenCodeDistribution");
        AutomationProperties.SetAutomationId(_address, "AccountOpenCodeAddress");
        AutomationProperties.SetAutomationId(_username, "AccountOpenCodeUsername");
        AutomationProperties.SetAutomationId(_password, "AccountOpenCodePassword");
        AutomationProperties.SetAutomationId(_pairLink, "AccountOpenCodePairLink");
        AutomationProperties.SetAutomationId(_sshHost, "AccountOpenCodeSshHost");
        AutomationProperties.SetAutomationId(_sshCommand, "AccountOpenCodeSshCommand");
        AutomationProperties.SetAutomationId(_refreshSsh, "AccountOpenCodeSshRefresh");
        AutomationProperties.SetAutomationId(_connect, "AccountOpenCodeConnect");
        AutomationProperties.SetAutomationId(_status, "AccountOpenCodeStatus");
        AutomationProperties.SetAutomationId(_result, "AccountOpenCodeResult");
        AutomationProperties.SetAutomationId(_statusAction, "AccountOpenCodeResultAction");
        AutomationProperties.SetName(_progress, "正在处理");
        // 进度只在状态行里变化：设为实时区域，讲述人才能听到（SetStatus 中触发 LiveRegionChanged）；结果 InfoBar 打开时自行播报。
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);

        foreach (string name in new[] { "WSL 自动发现", "远程地址 + 用户名 + 密码", "远程配对链接", "SSH 自动发现" }) _flow.Items.Add(name);

        // ① WSL：发行版选择与刷新同一行（刷新按钮与输入框底边对齐），说明为次要 Caption。
        _wsl.Children.Add(Hint("通过所选发行版中的 opencode 命令连接当前后台服务，不启动或修改 OpenCode。"));
        var distributionRow = new Grid { ColumnSpacing = 8 };
        distributionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        distributionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _refresh.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(_refresh, 1);
        distributionRow.Children.Add(_distributions);
        distributionRow.Children.Add(_refresh);
        _wsl.Children.Add(distributionRow);

        // ② 远程密码。
        _remote.Children.Add(_address);
        _remote.Children.Add(_username);
        _remote.Children.Add(_password);
        _remote.Children.Add(Hint("密码仅以 Windows DPAPI 密文保存；推荐 HTTPS。HTTP 不加密网络传输。"));

        // ③ 配对链接：平时为次要说明（无底色）；“已兑换、待保存”时换成原生 InfoBar 警告条，
        // 唯一操作“放弃配对结果”作为该提示条自己的 ActionButton，不再是孤立在下方的一个按钮。
        _pairPending.ActionButton = _discardPair;
        _pairing.Children.Add(_pairLink);
        _pairing.Children.Add(_pairHint);
        _pairing.Children.Add(_pairPending);

        // ④ SSH：沿用 WSL 的原生选择框 + 刷新行与同样的 12px 字段间距；不新增视觉样式。
        // 节奏：方式说明 → 12 → 主机行 → 12 → 路径（说明贴字段 4）→ 12 → 一组脚注（段间 4，读作同一块）。
        _ssh.Children.Add(Hint("用本机的 SSH 配置和密钥连接；远程 OpenCode 未运行时会自动启动。"));
        var sshRow = new Grid { ColumnSpacing = 8 };
        sshRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sshRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _refreshSsh.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(_refreshSsh, 1);
        sshRow.Children.Add(_sshHost);
        sshRow.Children.Add(_refreshSsh);
        _ssh.Children.Add(sshRow);
        _ssh.Children.Add(_sshCommand);
        var sshNotes = new StackPanel { Spacing = 4 };
        // BatchMode=yes：不会弹出 SSH 密码 / 密码短语输入，必须事先说明，而不是等认证失败。
        sshNotes.Children.Add(Hint("只支持密钥登录，不能在这里输入 SSH 密码；带密码的密钥请先用 ssh-add 加载。首次连接新主机时需核对指纹。"));
        sshNotes.Children.Add(Hint("通过 SSH 获取的 OpenCode 服务密码仅在内存中使用，不会保存。"));
        _ssh.Children.Add(sshNotes);

        // 当前连接（B11）：本视图同时用于设置页与欢迎页，且已由宿主包在卡片中，这里若是工具包 SettingsCard
        // 就会形成“卡片套卡片”。因此保留内层卡片形态，但圆角改用主题资源 ControlCornerRadius（原来写死 4），
        // 画刷仍来自主题（高对比度正确）。
        var currentPanel = new StackPanel { Spacing = 4 };
        currentPanel.Children.Add(_summary);
        currentPanel.Children.Add(Hint("连接成功后会替换当前连接；失败时保留原连接。"));
        var currentCard = new Border { Child = currentPanel, BorderThickness = new Thickness(1), Padding = new Thickness(12, 10, 12, 10) };
        currentCard.CornerRadius = SettingsCards.ControlRadius;
        OpenCodeToolTheme.Apply(currentCard, OpenCodeToolTheme.Border("CardBackgroundFillColorDefaultBrush", OpenCodeToolTheme.CardStroke));
        AutomationProperties.SetAutomationId(currentCard, "AccountOpenCodeCurrentConnection");

        // 唯一主操作（强调色）在左，取消跟随其后；进度环放在状态行里，与它描述的步骤文字同处一行。
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(_connect);
        actions.Children.Add(_cancel);

        // 进行中 / 提示：图标（或进度环）+ 次要正文，无底色，与表单说明同一层级。
        _statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        AutomationProperties.SetAccessibilityView(_statusIcon, AccessibilityView.Raw);
        OpenCodeToolTheme.Apply(_statusIcon, OpenCodeToolTheme.Icon(OpenCodeToolTheme.TextSecondary));
        Grid.SetColumn(_status, 1);
        _statusRow.Children.Add(_statusIcon);
        _statusRow.Children.Add(_progress);
        _statusRow.Children.Add(_status);
        // 结果：原生 InfoBar（语义底色 + 描边 + 图标，Light / Dark / 高对比度由控件自身处理）；需要用户处理的错误带操作按钮。
        _statusAction.Click += async (_, _) =>
        {
            if (_statusActionHandler is not { } action) return;
            try { await action(); }
            catch (Exception) { SetStatus("无法执行此操作，请在终端或 Windows 设置中手动处理。", StatusTone.Warning); }
        };
        // 两种状态共用一个宿主：任一时刻只显示其一，空状态整体折叠，不在表单底部留下多余间距。
        var statusHost = new Grid();
        statusHost.Children.Add(_statusRow);
        statusHost.Children.Add(_result);

        var body = new StackPanel { Spacing = 16, MaxWidth = 520 };
        if (showCurrentConnection) body.Children.Add(currentCard);
        body.Children.Add(_flow);
        body.Children.Add(_wsl);
        body.Children.Add(_remote);
        body.Children.Add(_pairing);
        body.Children.Add(_ssh);
        body.Children.Add(actions);
        body.Children.Add(statusHost);
        // 宿主（设置分类滚动区 / 欢迎页滚动区）负责纵向滚动，不出现嵌套滚动条。
        Content = body;

        _flow.SelectionChanged += (_, _) => UpdateFlow();
        _refresh.Click += async (_, _) => await RunAsync(async ct =>
        {
            FluentCode.Motion.ActionFeedback.Busy(_refresh);
            try
            {
                await RefreshDistributionsAsync(ct);
                if (!_closed) FluentCode.Motion.ActionFeedback.Success(_refresh, "已刷新 WSL 发行版");
            }
            catch (Exception)
            {
                if (!_closed) FluentCode.Motion.ActionFeedback.Failure(_refresh, "刷新失败");
                throw;
            }
        });
        _connect.Click += async (_, _) => await RunAsync(ConnectAsync);
        _refreshSsh.Click += async (_, _) => await RunAsync(async ct =>
        {
            FluentCode.Motion.ActionFeedback.Busy(_refreshSsh);
            try
            {
                await RefreshSshHostsAsync(ct);
                if (!_closed) FluentCode.Motion.ActionFeedback.Success(_refreshSsh, "已刷新 SSH 主机");
            }
            catch (Exception)
            {
                if (!_closed) FluentCode.Motion.ActionFeedback.Failure(_refreshSsh, "刷新失败");
                throw;
            }
        });
        _cancel.Click += (_, _) => _operation?.Cancel();
        _discardPair.Click += (_, _) => { _pairingResult = null; UpdatePairing(); SetStatus("已放弃配对结果；继续配对需要新链接。"); };
        _flow.SelectedIndex = 0;
        Loaded += async (_, _) =>
        {
            if (_loaded) return;
            _loaded = true;
            await RunAsync(async ct =>
            {
                var current = await _settings.LoadAsync(ct);
                ShowSummary(current.OpenCode);
                _address.Text = SafeAddress(current.OpenCode.BaseUrl);
                _username.Text = current.OpenCode.Username ?? string.Empty;
                _sshHost.Text = current.OpenCode.SshHost ?? string.Empty;
                _sshCommand.Text = current.OpenCode.SshCommand ?? string.Empty;
                // 只加载当前方式需要的列表；另一种方式在首次切换时再读取（UpdateFlow）。
                if (current.OpenCode.Kind == OpenCodeConnectionKind.Ssh)
                {
                    await RefreshSshHostsAsync(ct);
                    _flow.SelectedIndex = 3;
                }
                else await RefreshDistributionsAsync(ct);
            });
        };
    }

    private static TextBlock Text(string value, string styleKey)
    {
        var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap };
        if (OpenCodeInteractionUi.TryStyle(styleKey) is { } style) text.Style = style;
        return text;
    }

    /// <summary>说明文字：次要 Caption（主题次要文字色，Light / Dark 均 ≥ 4.5:1；高对比度下为系统文字色）。</summary>
    private static TextBlock Hint(string value) => Text(value, OpenCodeInteractionUi.CaptionSubtleStyleKey);

    /// <summary>字段说明（TextBox.Description）：原生说明区紧贴输入框底边，补 4px 与 Fluent 字段说明间距一致。</summary>
    private static TextBlock FieldHint(string value)
    {
        var hint = Hint(value);
        hint.Margin = new Thickness(0, 4, 0, 0);
        return hint;
    }

    private enum StatusTone { Neutral, Success, Warning, Error }

    /// <summary>
    /// 仅视觉：Neutral（进行中 / 提示）= 无底色的一行，忙碌时图标换成 16px 进度环；Success / Warning / Error = 原生 InfoBar
    /// （语义色图标，不只靠颜色），可带标题与一个操作按钮。空文本隐藏状态区。
    /// </summary>
    private void SetStatus(string text, StatusTone tone = StatusTone.Neutral, string? actionText = null, Func<Task>? action = null, string? title = null)
    {
        bool empty = string.IsNullOrEmpty(text);
        _statusActionHandler = action;
        if (tone == StatusTone.Neutral || empty)
        {
            _result.IsOpen = false;
            _result.Visibility = Visibility.Collapsed;
            _result.ActionButton = null;
            _status.Text = text;
            UpdateProgressSlot();
            if (!empty)
                (FrameworkElementAutomationPeer.FromElement(_status) ?? FrameworkElementAutomationPeer.CreatePeerForElement(_status))
                    ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            return;
        }

        _status.Text = string.Empty;
        _statusRow.Visibility = Visibility.Collapsed;
        _result.Severity = tone switch
        {
            StatusTone.Success => InfoBarSeverity.Success,
            StatusTone.Warning => InfoBarSeverity.Warning,
            _ => InfoBarSeverity.Error,
        };
        _result.Title = title ?? string.Empty;
        _result.Message = text;
        _statusAction.Content = actionText;
        _result.ActionButton = action is null ? null : _statusAction;
        // 先关后开：同一 InfoBar 内容替换时也会重新播报（InfoBar 打开时按严重度发出通知）。
        _result.IsOpen = false;
        _result.Visibility = Visibility.Visible;
        _result.IsOpen = true;
        // 结果出现在表单底部：滚动宿主中自动带入视野，避免在矮窗口里看不到。
        if (_result.IsLoaded)
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _result.StartBringIntoView());
    }

    private void UpdateProgressSlot()
    {
        _progress.IsActive = _busyVisual;
        _progress.Visibility = _busyVisual ? Visibility.Visible : Visibility.Collapsed;
        _statusIcon.Visibility = _busyVisual ? Visibility.Collapsed : Visibility.Visible;
        // 忙碌时即使步骤文字尚未到达，也显示进度环（原先位于按钮旁）；结果 InfoBar 显示时不叠加。
        _statusRow.Visibility = _result.Visibility == Visibility.Collapsed && (_busyVisual || _status.Text.Length > 0)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string SafeAddress(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) ? url! : string.Empty;

    private void ShowSummary(OpenCodeSettings settings)
    {
        var summary = OpenCodeConnectionProfile.Describe(settings);
        _summary.Text = "当前配置：" + summary.DisplayText + (summary.IsLegacy ? "（兼容旧配置，未改写）" : string.Empty);
    }

    private void UpdateFlow()
    {
        _wsl.Visibility = _flow.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        _remote.Visibility = _flow.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        _pairing.Visibility = _flow.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        _ssh.Visibility = _flow.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
        SetStatus(string.Empty);
        _connect.IsEnabled = !IsBusy && !SshBlocked;
        if (_flow.SelectedIndex == 3)
        {
            // 与 WSL “未找到发行版”一致：缺少前提时先给出警告与修复路径，而不是连接后报通用错误。
            if (SshBlocked) { ShowSshFailure(new(SshFailureKind.MissingOpenSsh)); return; }
            if (_loaded && !_sshHostsLoaded && !IsBusy) _ = RunAsync(RefreshSshHostsAsync);
        }
        else if (_flow.SelectedIndex == 0 && _loaded && !_distributionsLoaded && !IsBusy) _ = RunAsync(RefreshDistributionsAsync);
    }

    private static bool SshClientMissing => !File.Exists(SshCommandBuilder.Executable());
    private bool SshBlocked => _flow.SelectedIndex == 3 && SshClientMissing;

    private void UpdatePairing()
    {
        _pairLink.IsEnabled = _pairingResult is null;
        bool pending = _pairingResult is not null;
        // 待保存：原生警告条（正文字号）+ 条内“放弃配对结果”；平时：无底色的次要说明。
        _pairHint.Text = pending
            ? string.Empty
            : "一次性链接只在点击连接时兑换；不会自动重试。取消、超时或网络失败可能已耗码，需获取新链接。";
        _pairHint.Visibility = pending ? Visibility.Collapsed : Visibility.Visible;
        _pairPending.Message = "配对已兑换但尚未保存。点击“连接 OpenCode”仅重试验证与保存，不会再次兑换；关闭窗口将丢弃此结果。";
        _pairPending.IsOpen = pending;
        _pairPending.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
        _discardPair.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (IsBusy || _closed) return;
        using var cts = new CancellationTokenSource();
        _operation = cts;
        SetBusy(true);
        try { await action(cts.Token); }
        catch (OperationCanceledException) { if (!_closed) SetStatus("操作已取消；不会自动重试。"); }
        catch (Exception ex) { if (!_closed) SetStatus("操作失败：" + OpenCodeConnectionCommitter.Describe(ex), StatusTone.Error); }
        finally
        {
            _operation = null;
            if (!_closed) { SetBusy(false); UpdatePairing(); }
        }
    }

    private void SetBusy(bool busy)
    {
        _flow.IsEnabled = !busy;
        foreach (var control in new Control[] { _distributions, _refresh, _address, _username, _password, _pairLink, _discardPair, _sshHost, _sshCommand, _refreshSsh })
            control.IsEnabled = !busy;
        _connect.IsEnabled = !busy && !SshBlocked;
        _cancel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        _busyVisual = busy;
        // 新操作开始时收起上一次的结果条，进度环与新步骤取而代之。
        if (busy && _result.Visibility == Visibility.Visible) SetStatus(string.Empty);
        UpdateProgressSlot();
    }

    private async Task RefreshDistributionsAsync(CancellationToken ct)
    {
        SetStatus("正在枚举 WSL 发行版…");
        var items = await Task.Run(async () =>
        {
            var list = await WslDistributionCatalog.CreateDefault().ListAsync(ct);
            return await Task.WhenAll(list.Select(async d => (Distribution: d, NixOS: await _locator.IsNixOSAsync(d, ct))));
        }, ct);
        ct.ThrowIfCancellationRequested();
        if (_closed) return;
        _distributions.Items.Clear();
        foreach (var item in items)
            _distributions.Items.Add(new ComboBoxItem { Content = item.Distribution.Name + (item.NixOS ? " · NixOS" : string.Empty) + (item.Distribution.IsDefault ? " · 默认" : string.Empty), Tag = item.Distribution });
        if (items.Length > 0) _distributions.SelectedIndex = 0;
        _distributionsLoaded = true;
        if (items.Length == 0) SetStatus("未找到可用的 WSL 发行版。请确认 WSL 已安装，或使用远程连接。", StatusTone.Warning);
        else SetStatus("选择发行版后点击“连接 OpenCode”，将自动发现并验证服务。");
    }

    private async Task ConnectAsync(CancellationToken ct)
    {
        if (_flow.SelectedIndex == 3) { await ConnectSshAsync(ct); return; }
        OpenCodeClientOptions options;
        WslOpenCodeService? discovered = null;
        string? distribution = null;
        bool pairing = _flow.SelectedIndex == 2;
        var kind = _flow.SelectedIndex == 0 ? OpenCodeConnectionKind.Wsl : OpenCodeConnectionKind.Remote;
        if (kind == OpenCodeConnectionKind.Wsl)
        {
            if (_distributions.SelectedItem is not ComboBoxItem { Tag: WslDistributionInfo distro })
            { SetStatus("请先选择可用的 WSL 发行版。", StatusTone.Warning); return; }
            distribution = distro.Name;
            SetStatus("正在通过 WSL 中的 opencode 命令连接后台服务…");
            var selected = await _locator.DiscoverAsync(distro, ct);
            discovered = selected;
            ct.ThrowIfCancellationRequested();
            if (_closed) return;
            options = selected.ToClientOptions();
        }
        else if (pairing)
        {
            if (_pairingResult is null)
            {
                // Parse before clearing: invalid local input can be corrected without consuming a code.
                var link = OpenCodePairingService.Parse(_pairLink.Password.Trim());
                _pairLink.Password = string.Empty;
                SetStatus("正在单次兑换配对链接（不会自动重试）…");
                using var service = new OpenCodePairingService();
                try { _pairingResult = await service.ExchangeAsync(link, ct); }
                catch { if (!_closed) SetStatus("兑换失败或取消；兑换码可能已消耗，请获取新链接。", StatusTone.Error); throw; }
                if (_closed) { _pairingResult = null; return; }
                UpdatePairing();
            }
            options = _pairingResult.ToClientOptions();
        }
        else
        {
            options = new OpenCodeClientOptions { BaseUrl = _address.Text.Trim(), AuthenticationMode = OpenCodeAuthenticationMode.Basic, Username = _username.Text.Trim(), Secret = _password.Password };
        }

        SetStatus("正在验证后端并安全保存（成功后替换当前唯一连接）…");
        var outcome = await _committer.CommitAsync(kind, options, distribution, ct);
        if (discovered is not null && outcome.RefreshDiscovery)
            await _locator.InvalidateAsync(discovered);
        if (_closed) return;
        if (!outcome.Succeeded)
        {
            SetStatus(outcome.Message + (pairing && _pairingResult is not null ? " 配对结果已保留；可点击连接重试验证与保存，不会再次兑换。" : string.Empty), StatusTone.Error);
            return;
        }

        SetStatus(string.Empty);
        FluentCode.Motion.ActionFeedback.Success(_connect, "已保存并连接 OpenCode");
        _password.Password = string.Empty;
        _pairingResult = null;
        _pairLink.Password = string.Empty;
        if (_settings.Current is { } current) ShowSummary(current.OpenCode);
        // The new credential reference causes the existing App settings owner to reconnect exactly once.
    }

    private async Task RefreshSshHostsAsync(CancellationToken ct)
    {
        string text = _sshHost.Text;
        SetStatus("正在读取 SSH 配置中的主机…");
        var hosts = await Task.Run(SshConfigHostCatalog.ReadDefault, ct);
        ct.ThrowIfCancellationRequested();
        if (_closed) return;
        _sshHost.Items.Clear();
        foreach (string host in hosts) _sshHost.Items.Add(host);
        _sshHost.Text = text;
        _sshHostsLoaded = true;
        _sshHost.PlaceholderText = hosts.Count == 0 ? "输入 user@host 或 user@host:端口" : SshHostPlaceholder;
        SetStatus(hosts.Count == 0 ? "SSH 配置中没有主机别名，可直接输入 user@host。"
            : $"找到 {hosts.Count} 个 SSH 主机。选择主机后点击“连接 OpenCode”。");
    }

    private void ShowSshFailure(SshOpenCodeException error)
    {
        if (error.Kind == SshFailureKind.MissingOpenSsh)
            SetStatus(SshClientMissingText, StatusTone.Warning, "打开“可选功能”", async () =>
            {
                if (!await Launcher.LaunchUriAsync(new Uri("ms-settings:optionalfeatures")))
                    SetStatus("无法打开“可选功能”。请在 Windows 设置中手动添加 OpenSSH 客户端。", StatusTone.Warning);
            });
        else if (error.Kind == SshFailureKind.ChangedHostKey && error.HostKeyRemovalCommand is { } command)
            SetStatus(error.Message, StatusTone.Error, "复制删除旧记录的命令", () =>
            {
                CopyText(command);
                FluentCode.Motion.ActionFeedback.Success(_statusAction, "已复制命令；请核对新指纹和 known_hosts 路径后再运行");
                return Task.CompletedTask;
            });
        else SetStatus(error.Message, StatusTone.Error);
    }

    private static void CopyText(string text)
    {
        var data = new DataPackage();
        data.SetText(text);
        Clipboard.SetContent(data);
    }

    private async Task ConnectSshAsync(CancellationToken ct)
    {
        string host = _sshHost.Text.Trim();
        string? command = string.IsNullOrWhiteSpace(_sshCommand.Text) ? null : _sshCommand.Text.Trim();
        // 与 WSL “请先选择发行版”一致：本地可判断的问题用警告提示，不进入连接流程。
        if (host.Length == 0) { SetStatus("请先选择或输入 SSH 主机。", StatusTone.Warning); return; }
        if (!SshConnectionTarget.TryParse(host, out _))
        { SetStatus("主机格式不对。请填 SSH 配置中的别名，或 user@host、user@host:端口。", StatusTone.Warning); return; }
        if (!SshConnectionTarget.IsValidCommand(command))
        { SetStatus("路径只能是 opencode 程序名或路径，不能带参数或符号。", StatusTone.Warning); return; }
        if (SshClientMissing) { ShowSshFailure(new(SshFailureKind.MissingOpenSsh)); return; }
        var settings = new OpenCodeSettings { Kind = OpenCodeConnectionKind.Ssh, SshHost = host, SshCommand = command };
        // 进度环在状态行里：第一步文字立即出现，不让上一条提示陪着进度环转。
        SetStatus("正在连接 " + host + "…");
        _hostKeyDeclined = false;
        SshOpenCodeConnection opened;
        try
        {
            opened = await new SshOpenCodeConnector().ConnectAsync(settings, ConfirmSshHostKeyAsync,
                text => _dispatcher.TryEnqueue(() => { if (!_closed && !ct.IsCancellationRequested) SetStatus(text); }), ct);
        }
        catch (OperationCanceledException) when (_hostKeyDeclined && !_closed && !ct.IsCancellationRequested)
        { SetStatus("未信任此主机，已取消连接。"); return; }
        catch (SshOpenCodeException ex) when (!_closed)
        { ShowSshFailure(ex); return; }
        catch (OpenCodeConfigurationException ex) when (!_closed)
        { SetStatus(ex.Message, StatusTone.Error); return; }
        using var connection = opened;
        ct.ThrowIfCancellationRequested();
        if (_closed) return;
        SetStatus("正在保存连接…");
        var outcome = await _committer.CommitAsync(OpenCodeConnectionKind.Ssh, connection.ToClientOptions(), null, ct, host, command);
        if (_closed) return;
        if (!outcome.Succeeded) { SetStatus(outcome.Message, StatusTone.Error); return; }
        _password.Password = string.Empty;
        _pairLink.Password = string.Empty;
        _pairingResult = null;
        ShowSummary(_settings.Current!.OpenCode);
        ShowSshSuccess(host, outcome.Message, outcome.Warning);
        FluentCode.Motion.ActionFeedback.Success(_connect, "已保存并连接 OpenCode");
        // The app settings owner opens its own tunnel; this preflight tunnel is always disposed, including failures.
    }

    /// <summary>D2：仅 SSH 显示成功条。标题给出结果，正文放“关闭不会停止远程 OpenCode”与保存说明；安全提示时转为警告色。</summary>
    private void ShowSshSuccess(string host, string saved, string? warning)
    {
        string message = "关闭 FluentCode 不会停止远程 OpenCode。" + saved + (warning is null ? string.Empty : "\n" + warning);
        SetStatus(message, warning is null ? StatusTone.Success : StatusTone.Warning, title: "已连接 " + host);
    }

    private Task<bool> ConfirmSshHostKeyAsync(SshHostKeyConfirmation confirmation, CancellationToken ct)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dispatcher.TryEnqueue(async () =>
        {
            try
            {
                if (_closed || ct.IsCancellationRequested || XamlRoot is null) { answer.TrySetResult(false); return; }
                var dialog = ThemeResources.CreateDialog(XamlRoot, this);
                dialog.Title = "核对主机指纹";
                dialog.Content = HostKeyBody(confirmation);
                dialog.PrimaryButtonText = "一致，信任并连接";
                dialog.CloseButtonText = "取消";
                dialog.DefaultButton = ContentDialogButton.Close;
                dialog.Style = OpenCodeInteractionUi.TryStyle("DefaultContentDialogStyle");
                AutomationProperties.SetAutomationId(dialog, "AccountOpenCodeSshHostKeyConfirmation");
                var dispatcher = DispatcherQueue;
                var closed = false;
                using var registration = ct.Register(() => dispatcher.TryEnqueue(() =>
                {
                    if (closed) return;
                    try { dialog.Hide(); } catch (Exception) { }
                }));
                _hostKeyDialog = dialog;
                ContentDialogResult result;
                try
                {
                    if (ct.IsCancellationRequested) { answer.TrySetResult(false); return; }
                    result = await dialog.ShowAsync();
                }
                finally { closed = true; _hostKeyDialog = null; }
                bool accepted = result == ContentDialogResult.Primary && !_closed && !ct.IsCancellationRequested;
                // 仅用户主动拒绝时给出专门文案；“取消操作”/关闭窗口仍走通用取消。
                if (!accepted && !ct.IsCancellationRequested) _hostKeyDeclined = true;
                answer.TrySetResult(accepted);
            }
            catch (Exception) { answer.TrySetResult(false); }
        })) answer.TrySetResult(false);
        return answer.Task;
    }

    /// <summary>
    /// 指纹对话框：说明 → 主机 / 实际地址（标签-值两列）→ 每个公钥一张卡片（算法为次要说明，指纹为等宽、可选择文本）→ 记住后果。
    /// 等宽字体区分 l / I / 1 与 O / 0；完整 “SHA256:…” 保持一行（约 50 字符，ContentDialog 内约 420 epx），复制即为标准格式。
    /// </summary>
    private static StackPanel HostKeyBody(SshHostKeyConfirmation confirmation)
    {
        int count = confirmation.Fingerprints.Count;
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(Text("这是第一次连接 " + confirmation.Host + "。请向服务器管理员核对下面的"
            + (count > 1 ? "全部 " + count + " 个" : string.Empty) + "指纹，完全一致再继续。", OpenCodeInteractionUi.BodyStyleKey));

        var facts = new Grid { ColumnSpacing = 16, RowSpacing = 4 };
        facts.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        facts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        void Fact(string label, string value)
        {
            int row = facts.RowDefinitions.Count;
            facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var key = Hint(label);
            // 标签（Caption 12/16）与值（Body 14/20）首行对齐：顶对齐 + 2px，值换行时标签仍贴第一行。
            key.VerticalAlignment = VerticalAlignment.Top;
            key.Margin = new Thickness(0, 2, 0, 0);
            var text = Text(value, OpenCodeInteractionUi.BodyStyleKey);
            text.IsTextSelectionEnabled = true;
            AutomationProperties.SetName(text, label + "：" + value);
            Grid.SetRow(key, row); Grid.SetRow(text, row); Grid.SetColumn(text, 1);
            facts.Children.Add(key); facts.Children.Add(text);
        }
        Fact("主机", confirmation.Host);
        if (confirmation.ResolvedHost is { Length: > 0 } resolved) Fact("实际地址", resolved);
        if (confirmation.HostKeyAlias is { Length: > 0 } alias) Fact("密钥别名", alias);
        body.Children.Add(facts);

        var prints = new StackPanel { Spacing = 8 };
        prints.Children.Add(Hint("主机指纹"));
        foreach (var fingerprint in confirmation.Fingerprints)
        {
            string algorithm = fingerprint.Algorithm;
            string value = fingerprint.Sha256;
            // 卡片：左 12 与说明文字对齐；右 / 上下 8 让 32px 复制按钮贴边而不显得悬空。
            // 圆角取主题资源 ControlCornerRadius（原来是字面量 4）。
            var card = new Border { BorderThickness = new Thickness(1), CornerRadius = SettingsCards.ControlRadius, Padding = new Thickness(12, 8, 8, 8) };
            OpenCodeToolTheme.Apply(card, OpenCodeToolTheme.Border("CardBackgroundFillColorSecondaryBrush", OpenCodeToolTheme.CardStroke));
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var stack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(Hint(algorithm));
            // 等宽字体走用户设置（外观 › 等宽字体），不再写死族名；字号沿用正文字阶（原来是字面量 14）。
            var mono = new TextBlock { Text = value, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap };
            if (OpenCodeInteractionUi.TryStyle(OpenCodeInteractionUi.BodyStyleKey) is { } valueStyle) mono.Style = valueStyle;
            AppFonts.Apply(mono, AppFontSlot.Monospace);
            AutomationProperties.SetName(mono, algorithm + " 指纹：" + value);
            stack.Children.Add(mono);
            var copy = new Button { Content = new FontIcon { Glyph = "\uE8C8", FontSize = 16 }, Width = 32, Height = 32, Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center, Style = OpenCodeInteractionUi.TryStyle("SubtleButtonStyle") };
            AutomationProperties.SetName(copy, "复制 " + algorithm + " 指纹");
            ToolTipService.SetToolTip(copy, "复制指纹");
            copy.Click += (_, _) =>
            {
                try { CopyText(value); FluentCode.Motion.ActionFeedback.Success(copy, "已复制指纹"); }
                catch (Exception) { FluentCode.Motion.ActionFeedback.Failure(copy, "复制失败；可选择指纹后手动复制"); }
            };
            Grid.SetColumn(copy, 1);
            row.Children.Add(stack);
            row.Children.Add(copy);
            card.Child = row;
            prints.Children.Add(card);
        }
        body.Children.Add(prints);
        body.Children.Add(Hint("继续后会把此主机记入 known_hosts，以后不再询问。指纹不一致请选“取消”。"));
        return body;
    }

    // ---- Opt-in shell capture (FC_SHELL_CAPTURE_TEST, isolated startup-smoke profile only) ----
    internal int TestDistributionCount => _distributions.Items.Count;
    internal string TestStatusText => _result.Visibility == Visibility.Visible
        ? string.Join(" ", new[] { _result.Title, _result.Message }.Where(static s => !string.IsNullOrEmpty(s))) : _status.Text;
    internal void TestFillRemote(string address, string username, string password)
    {
        _flow.SelectedIndex = 1;
        _address.Text = address;
        _username.Text = username;
        _password.Password = password;
    }
    internal void TestSelectWsl() => _flow.SelectedIndex = 0;
    internal void TestSelectSsh() => _flow.SelectedIndex = 3;
    internal Task TestConnectAsync() => RunAsync(ConnectAsync);

    /// <summary>
    /// SSH 视觉取证（FC_SSH_CAPTURE_TEST）：用与生产相同的呈现路径摆出各状态，不发起任何 SSH / 网络 / 文件写入。
    /// 指纹与主机均为示例值。返回 false 表示状态名未知。
    /// </summary>
    internal bool TestShowSshState(string state)
    {
        _busyVisual = false;
        switch (state)
        {
            case "idle": _cancel.Visibility = Visibility.Collapsed; UpdateProgressSlot(); return true;
            case "progress":
                SetStatus("远程 OpenCode 未运行，正在启动（最多约 30 秒）…");
                _busyVisual = true;
                _cancel.Visibility = Visibility.Visible;
                UpdateProgressSlot();
                return true;
            case "error-auth": _cancel.Visibility = Visibility.Collapsed; ShowSshFailure(new(SshFailureKind.Authentication)); return true;
            case "error-changed-key":
                _cancel.Visibility = Visibility.Collapsed;
                ShowSshFailure(new(SshFailureKind.ChangedHostKey, "myserver", @"C:\Users\me\.ssh\known_hosts"));
                return true;
            case "warning-missing-ssh": _cancel.Visibility = Visibility.Collapsed; ShowSshFailure(new(SshFailureKind.MissingOpenSsh)); return true;
            case "success":
                _cancel.Visibility = Visibility.Collapsed;
                ShowSshSuccess("myserver", "已保存 SSH 连接设置；服务密码仅在内存中使用，未持久化。", null);
                return true;
            default: return false;
        }
    }

    internal static SshHostKeyConfirmation TestHostKeyConfirmation => new("myserver",
        new[]
        {
            new SshHostKeyFingerprint("ED25519", "SHA256:u8Jm0Il1OoQ3x7c2PbVqKzR9tYwX4eF6hN5sLdGaAkE"),
            new SshHostKeyFingerprint("ECDSA", "SHA256:Z0oO1lIi9bQ8Wm3Kx7vNcR2tFy5PdLsH4gJeA6uTqYw"),
        }, ResolvedHost: "203.0.113.24:22");

    /// <summary>以生产对话框路径打开指纹确认；取消 <paramref name="ct"/> 即关闭（不会被记为“用户拒绝”）。</summary>
    internal Task<bool> TestShowHostKeyDialogAsync(CancellationToken ct) => ConfirmSshHostKeyAsync(TestHostKeyConfirmation, ct);
    internal ContentDialog? TestHostKeyDialog => _hostKeyDialog;

    public void Close()
    {
        _closed = true;
        _operation?.Cancel();
        _pairingResult = null;
        _password.Password = string.Empty;
        _pairLink.Password = string.Empty;
    }
}
