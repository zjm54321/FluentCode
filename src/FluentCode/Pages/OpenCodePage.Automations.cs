using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.Appearance;
using FluentCode.Services.Background;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode.Pages;

public sealed partial class OpenCodePage
{
    private OpenCodeAutomationsView? _automationsView;
    private bool _automationBusy;
    private bool _automationReading;
    private bool _automationAvailable = true;
    private string? _automationMessage;
    private OpenCodeClient? _automationClient;
    private IReadOnlyList<OpenCodeAutomationInfo> _automationItems = Array.Empty<OpenCodeAutomationInfo>();

    private OpenCodeInsightsBinding? _sessionAutomationOwner;
    private OpenCodeInsightsBinding? _sessionAutomationFlight;
    private IReadOnlyList<OpenCodeAutomationInfo> _sessionAutomationItems = Array.Empty<OpenCodeAutomationInfo>();
    private bool _sessionAutomationsLoaded;
    private bool _sessionAutomationsUnsupported;
    private DateTimeOffset _sessionAutomationsNextRead;

    private readonly OpenCodeAutomationEditorDialog _automationEditor = new();
    private readonly OpenCodeAutomationDetailDialog _automationDetail = new();
    private ContentDialog? _automationConfirm;
    private DispatcherQueueTimer? _automationTimer;
    private App? _automationApp;
    private bool _automationInitialized;

    internal void ShowHomeAutomations()
    {
        if (!_pageActive) return;
        InitializeAutomations();
        RevealSessionSurface();
        ShowHomePage();
        _homeView.SelectAutomations(notify: false);
        UpdateAutomationVisibility();
        _ = RefreshAutomationsAsync();
    }

    private void InitializeAutomations()
    {
        if (_automationInitialized) return;
        _automationInitialized = true;
        _automationsView = new();
        _automationsView.RefreshRequested += () => _ = RefreshAutomationsAsync();
        _automationsView.CreateRequested += () => _ = CreateAutomationAsync();
        _automationsView.WakeSettingsRequested += ShowSettingsTab;
        _automationsView.DetailRequested += item => _ = ShowAutomationDetailAsync(item);
        _automationsView.OperationRequested += (item, operation) => _ = HandleAutomationAsync(item, operation);
        _homeView.SetAutomationsView(_automationsView.TopBar, _automationsView, _automationsView.FocusSearch);
        RenderAutomations();

        // Capture the window dispatcher on the UI thread; event callbacks never inspect XamlRoot.
        var dispatcher = DispatcherQueue;
        _automationTimer = dispatcher.CreateTimer();
        _automationTimer.Interval = TimeSpan.FromSeconds(15);
        _automationTimer.Tick += (_, _) =>
        {
            if (CanRefreshHomeAutomations() && _automationAvailable) _ = RefreshAutomationsAsync();
            if (CanRefreshSessionAutomations()) _ = RefreshSessionAutomationsAsync();
        };
        void Subscribe()
        {
            if (_automationApp is not null) return;
            _automationApp = Application.Current as App;
            if (_automationApp is { } app)
            {
                app.AutomationWakeStatusChanged += OnAutomationWakeChanged;
                app.OpenCodeSourceChanged += OnAutomationWakeChanged;
            }
        }
        void Unsubscribe()
        {
            if (_automationApp is { } app)
            {
                app.AutomationWakeStatusChanged -= OnAutomationWakeChanged;
                app.OpenCodeSourceChanged -= OnAutomationWakeChanged;
            }
            _automationApp = null;
        }
        void OnAutomationWakeChanged(object? sender, EventArgs args) => dispatcher.TryEnqueue(() =>
        {
            if (!_pageActive) return;
            if (!ReferenceEquals(_automationClient, _client)) ResetAutomationSource();
            RenderAutomationWake();
            UpdateAutomationVisibility();
        });
        Loaded += (_, _) => { Subscribe(); UpdateAutomationVisibility(); };
        Unloaded += (_, _) =>
        {
            if (IsLoaded) return;
            _automationTimer.Stop();
            _automationEditor.Hide();
            _automationDetail.Hide();
            _automationConfirm?.Hide();
            Unsubscribe();
            ResetAutomationSource();
        };
        Subscribe();
    }

    private bool CanRefreshHomeAutomations() => _pageActive && _hostWindowVisible && SourceReady
        && _homeActive && !IsSettingsTabSelected && _homeView.IsAutomationsSelected;

    private bool CanRefreshSessionAutomations() => _pageActive && _hostWindowVisible && SourceReady
        && !_homeActive && !_newSessionDraftActive && !IsSettingsTabSelected && SessionPane.IsPaneOpen
        && _sessionAutomationOwner is { } owner && IsCurrentInsightsBinding(owner);

    private void UpdateAutomationVisibility()
    {
        if (_automationTimer is null) return;
        if (CanRefreshHomeAutomations() || CanRefreshSessionAutomations()) _automationTimer.Start();
        else _automationTimer.Stop();
    }

    private void BindSessionAutomations()
    {
        InitializeAutomations();
        OpenCodeInsightsBinding? next = null;
        if (_pageActive && SourceReady && !_homeActive && !_newSessionDraftActive && !_sessionMissing
            && TryCaptureInsightsBinding(out var owner)) next = owner;
        if (_sessionAutomationOwner != next)
        {
            ResetSessionAutomations();
            _sessionAutomationOwner = next;
        }
        UpdateAutomationVisibility();
        if (CanRefreshSessionAutomations() && !_sessionAutomationsLoaded) _ = RefreshSessionAutomationsAsync();
    }

    private void ResetSessionAutomations()
    {
        _sessionAutomationOwner = null;
        _sessionAutomationFlight = null;
        _sessionAutomationsLoaded = false;
        _sessionAutomationsUnsupported = false;
        _sessionAutomationItems = Array.Empty<OpenCodeAutomationInfo>();
        _sessionAutomationsNextRead = DateTimeOffset.MinValue;
        _agentTree.RenderAutomations(_sessionAutomationItems, _automationBusy);
    }

    private void InvalidateSessionAutomations()
    {
        _sessionAutomationsLoaded = false;
        _sessionAutomationsNextRead = DateTimeOffset.MinValue;
    }

    private async Task RefreshSessionAutomationsAsync()
    {
        if (!CanRefreshSessionAutomations() || _automationBusy || _sessionAutomationOwner is not { } owner
            || _sessionAutomationFlight == owner || DateTimeOffset.UtcNow < _sessionAutomationsNextRead) return;
        _sessionAutomationFlight = owner;
        using var token = CreateOperationToken(owner.Source);
        bool Current() => !token.IsCancellationRequested && _sessionAutomationOwner == owner && IsCurrentInsightsBinding(owner)
            && CanRefreshSessionAutomations();
        try
        {
            var items = await owner.Client.ListAutomationsAsync(sessionId: owner.SessionId, ct: token.Token);
            if (!Current()) return;
            _sessionAutomationItems = items;
            _sessionAutomationsLoaded = true;
            _sessionAutomationsUnsupported = false;
            _agentTree.RenderAutomations(items, _automationBusy);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!Current()) return;
            _sessionAutomationsLoaded = true;
            if (error is OpenCodeApiException { StatusCode: 403 or 404 })
            {
                _sessionAutomationsUnsupported = true;
                _sessionAutomationItems = Array.Empty<OpenCodeAutomationInfo>();
                _agentTree.RenderAutomations(_sessionAutomationItems, _automationBusy);
            }
        }
        finally
        {
            if (_sessionAutomationFlight == owner) _sessionAutomationFlight = null;
            if (_sessionAutomationOwner == owner)
                _sessionAutomationsNextRead = DateTimeOffset.UtcNow.AddSeconds(_sessionAutomationsUnsupported ? 60 : 15);
        }
    }

    private void ResetAutomationSource()
    {
        _automationClient = _client;
        _automationItems = Array.Empty<OpenCodeAutomationInfo>();
        _automationAvailable = true;
        _automationMessage = null;
        _automationEditor.Hide();
        _automationDetail.Hide();
        _automationConfirm?.Hide();
        ResetSessionAutomations();
        RenderAutomations();
        if (CanRefreshHomeAutomations()) _ = RefreshAutomationsAsync();
    }

    private void RenderAutomations()
    {
        _automationsView?.Render(_automationItems, _automationBusy, _automationMessage,
            SourceReady && _automationAvailable, _automationReading);
        _homeView.SetAutomationsCount(OpenCodeAutomationPresentation.UnfinishedCount(_automationItems));
        _agentTree.RenderAutomations(_sessionAutomationItems, _automationBusy);
        RenderAutomationWake();
    }

    private void RenderAutomationWake()
        => _automationsView?.RenderWake(_automationApp?.AutomationWakeStatus ?? new(AutomationWakeMode.Unavailable));

    private async Task RefreshAutomationsAsync()
    {
        if (!CanRefreshHomeAutomations() || _automationReading || _automationBusy || _source is not { } source || _client is not { } client) return;
        if (!ReferenceEquals(_automationClient, client))
        {
            _automationClient = client;
            _automationItems = Array.Empty<OpenCodeAutomationInfo>();
            _automationAvailable = true;
        }
        var page = _pageGeneration;
        var generation = _sourceGeneration;
        using var token = CreateOperationToken(source);
        bool Current() => _pageActive && !source.IsRevoked && ReferenceEquals(_source, source) && ReferenceEquals(_client, client)
            && page == _pageGeneration && generation == _sourceGeneration && !token.IsCancellationRequested;
        _automationReading = true;
        RenderAutomations();
        try
        {
            var items = await client.ListAutomationsAsync(ct: token.Token);
            if (!Current()) return;
            _automationItems = items;
            _automationAvailable = true;
            _automationMessage = null;
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!Current()) return;
            _automationMessage = OpenCodeAutomationPresentation.Failure(error);
            if (error is OpenCodeApiException { StatusCode: 403 or 404 })
            {
                _automationAvailable = false;
                _automationItems = Array.Empty<OpenCodeAutomationInfo>();
            }
        }
        finally
        {
            _automationReading = false;
            if (Current()) RenderAutomations();
        }
    }

    private async Task ShowAutomationDetailAsync(OpenCodeAutomationInfo item)
    {
        if (!_pageActive || XamlRoot is not { } root) return;
        var chosen = await _automationDetail.ShowAsync(root, item, _automationBusy);
        if (chosen is { } operation && _pageActive) await HandleAutomationAsync(item, operation);
    }

    private async Task CreateAutomationAsync(string? sessionId = null, string? directory = null)
    {
        if (_automationBusy || !SourceReady || XamlRoot is not { } root) return;
        InitializeAutomations();
        var source = _source;
        var client = _client;
        var page = _pageGeneration;
        var generation = _sourceGeneration;
        var form = new OpenCodeAutomationForm
        {
            Directory = directory ?? (!_homeActive ? _messageBinding?.Directory : null)
                ?? _homeView.SelectedProject?.Directory ?? _homeDefaultDirectory ?? "",
            SessionId = sessionId ?? "",
            TargetSessionId = sessionId ?? "",
            TargetSubagent = sessionId is null ? _agentSelector.CurrentAgentId ?? "" : "",
        };
        await _automationEditor.ShowAsync(root, form, null, async values =>
        {
            if (!ReferenceEquals(source, _source) || !ReferenceEquals(client, _client) || page != _pageGeneration || generation != _sourceGeneration)
                return "连接已改变，请关闭对话框后重新创建。";
            if (!OpenCodeAutomationPresentation.TryCreate(values, out var request, out var error)) return error;
            return await MutateAutomationAsync(null, "create", async (c, ct) => { await c.CreateAutomationAsync(request!, ct); }, request!.SessionId);
        });
    }

    private async Task EditAutomationAsync(OpenCodeAutomationInfo item)
    {
        if (_automationBusy || !SourceReady || XamlRoot is not { } root) return;
        var source = _source;
        var client = _client;
        var page = _pageGeneration;
        var generation = _sourceGeneration;
        await _automationEditor.ShowAsync(root, OpenCodeAutomationPresentation.FromInfo(item), item, async values =>
        {
            if (!ReferenceEquals(source, _source) || !ReferenceEquals(client, _client) || page != _pageGeneration || generation != _sourceGeneration)
                return "连接已改变，请关闭对话框后重新编辑。";
            if (!OpenCodeAutomationPresentation.TryUpdate(values, item, out var request, out var error)) return error;
            return await MutateAutomationAsync(item, "edit", async (c, ct) => { await c.UpdateAutomationAsync(item.Id, request!, ct); });
        });
    }

    private async Task HandleAutomationAsync(OpenCodeAutomationInfo item, OpenCodeAutomationOperation operation)
    {
        try
        {
            if (operation == OpenCodeAutomationOperation.ShowHome) { ShowHomeAutomations(); return; }
            if (operation == OpenCodeAutomationOperation.OpenSession)
            {
                if ((item.SessionId ?? item.Action.TargetSessionId) is not { } id) return;
                RevealSessionSurface();
                await SwitchToSessionAsync(id, onBound: () => MirrorSessionSelection(id, userInitiated: true), directory: item.Directory);
                return;
            }
            if (operation == OpenCodeAutomationOperation.Edit) { await EditAutomationAsync(item); return; }
            if (_automationBusy || !SourceReady) return;
            if (operation == OpenCodeAutomationOperation.Run && (item.Running || item.Trigger.Type == "event")) return;
            if (operation == OpenCodeAutomationOperation.Delete)
            {
                if (_automationConfirm is not null || XamlRoot is not { } root) return;
                var source = _source;
                var dialog = _automationConfirm = ThemeResources.CreateDialog(root);
                dialog.Title = "删除自动化？";
                dialog.Content = $"将删除「{item.Name}」。此操作不会删除关联会话。";
                dialog.PrimaryButtonText = "删除";
                dialog.CloseButtonText = "取消";
                dialog.DefaultButton = ContentDialogButton.Close;
                ContentDialogResult result;
                using var airspace = NativeUiAirspace.Begin(root.Content);
                try { result = await dialog.ShowAsync(); }
                finally { _automationConfirm = null; }
                if (result != ContentDialogResult.Primary || !ReferenceEquals(source, _source)) return;
            }
            var error = await MutateAutomationAsync(item, operation.ToString(), async (client, ct) =>
            {
                switch (operation)
                {
                    case OpenCodeAutomationOperation.Run: await client.RunAutomationNowAsync(item.Id, ct); break;
                    case OpenCodeAutomationOperation.Pause: await client.PauseAutomationAsync(item.Id, ct); break;
                    case OpenCodeAutomationOperation.Resume: await client.ResumeAutomationAsync(item.Id, ct); break;
                    case OpenCodeAutomationOperation.Delete: await client.DeleteAutomationAsync(item.Id, ct); break;
                }
            });
            if (error is not null)
            {
                _automationMessage = error;
                RenderAutomations();
                if (!_homeActive || !_homeView.IsAutomationsSelected) ShowMessage(InfoBarSeverity.Warning, "自动化操作未完成", error);
            }
        }
        catch (Exception error)
        {
            _automationMessage = OpenCodeAutomationPresentation.Failure(error);
            RenderAutomations();
            if (!_homeActive || !_homeView.IsAutomationsSelected) ShowMessage(InfoBarSeverity.Warning, "自动化操作未完成", _automationMessage);
        }
    }

    /// <summary>Single-flight mutation under source + interaction lease. Ambiguous results remain protected across navigation.</summary>
    private async Task<string?> MutateAutomationAsync(OpenCodeAutomationInfo? item, string operation,
        Func<OpenCodeClient, CancellationToken, Task> mutate, string? createSession = null)
    {
        if (_automationBusy || _source is not { } source || _client is not { } client || !SourceReady)
            return "连接尚未就绪，或自动化操作仍在执行。";
        var page = _pageGeneration;
        var generation = _sourceGeneration;
        using var token = CreateOperationToken(source);
        bool Current() => _pageActive && !source.IsRevoked && ReferenceEquals(_source, source) && ReferenceEquals(_client, client)
            && page == _pageGeneration && generation == _sourceGeneration && !token.IsCancellationRequested;
        _automationBusy = true;
        RenderAutomations();
        var key = (item?.Id ?? "automation-create") + "-" + operation;
        var sessionScope = item?.SessionId ?? item?.Action.TargetSessionId ?? createSession;
        // Dedicated namespace: retiring an automation's known result must NEVER retire a real
        // permission/form result from its session. The optional session lease still arbitrates
        // with composer/notification writers before acquiring this automation's own lease.
        var scope = "automation-" + (item?.Id ?? "create");
        try
        {
            using var sessionLease = sessionScope is not null && sessionScope != scope
                ? await OpenCodeInteractionGate.Shared.EnterAsync(source.Identity, sessionScope, token.Token) : null;
            using var lease = await OpenCodeInteractionGate.Shared.EnterAsync(source.Identity, scope, token.Token);
            lease.RetireSettledRequests(NotificationNavigationKind.Form, new HashSet<string>(StringComparer.Ordinal));
            if (!Current()) return "连接已改变，未提交操作。";
            if (sessionLease is not null && !sessionLease.CanSubmitComposer())
                return "关联会话存在未确认的操作结果，请先处理会话保护。";
            if (!lease.CanSubmit(key, NotificationNavigationKind.Form))
                return "此操作结果未知（OutcomeUnknown），请核实服务端状态，勿重复提交。";
            Task? pending = null;
            var started = false;
            try
            {
                source.TryExecute(token.Token, () =>
                {
                    if (!Current()) return;
                    lease.BeginMutation(key, NotificationNavigationKind.Form);
                    started = true;
                    pending = mutate(client, token.Token);
                });
                if (pending is null) return "连接已改变，未提交操作。";
                await pending;
                lease.CompleteMutation(NotificationInteractionStatus.Succeeded);
            }
            catch (Exception error)
            {
                if (started)
                    lease.CompleteMutation(error is OpenCodeApiException { StatusCode: >= 400 and < 500 }
                        ? NotificationInteractionStatus.Failed : NotificationInteractionStatus.OutcomeUnknown);
                return error is OpenCodeApiException { StatusCode: >= 400 and < 500 }
                    ? OpenCodeAutomationPresentation.Failure(error)
                    : "操作结果未知（OutcomeUnknown），请刷新核实，勿重复提交。";
            }
            if (!Current()) return "连接已改变，请刷新当前服务端状态。";
            _automationMessage = null;
            InvalidateSessionAutomations();
        }
        catch (Exception error) { return OpenCodeAutomationPresentation.Failure(error); }
        finally
        {
            _automationBusy = false;
            RenderAutomations();
        }
        await RefreshAutomationsAsync();
        await RefreshSessionAutomationsAsync();
        return null;
    }
}
