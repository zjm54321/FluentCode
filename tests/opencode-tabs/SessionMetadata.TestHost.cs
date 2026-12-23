// Native rendering boundaries only. Shared metadata projection and right-panel selection are production source.
#pragma warning disable CS0067, CS0649, CS0414
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml;

namespace FluentCode.Pages;

public sealed partial class OpenCodePage
{
    partial void OnRightPanelSessionMetadata(SessionControlState state);
    partial void ProjectSessionControlMetadata(ref SessionControlState state);
    partial void ProjectLiveSessionDirectory(string sessionId, ref string? directory);
    private sealed record MetadataWindow(TabMessageBinding Binding);
    private MetadataWindow? _messageWindowPreview;
    private readonly List<MetadataWindow> _retainedMessageWindows = new();
    private sealed record MetadataTreeBinding(string SessionId);
    private MetadataTreeBinding? _treeBinding;
    private readonly Dictionary<string, OpenCodeSessionInfo> _treeChildren = new();
    private string? _treeDirectory;
    private bool _messageHistoryNeedsState;
    private object? _messageHistoryWorkflowOwner = null;
    private System.Threading.Tasks.Task RefreshMessagesAsync() => System.Threading.Tasks.Task.CompletedTask;
    private SessionControlState? _rightPanelSessionState;
    private OpenCodeInsightsBinding? _rightPanelMetadataOwner, _rightPanelDisplayedOwner;
    private readonly MetadataView _rightPanelMetadata = new();
    private sealed class MetadataView
    {
        internal OpenCodeRightPanelPresentation? Session;
        internal void RenderSession(OpenCodeRightPanelPresentation? session) => Session = session;
    }
    private readonly FrameworkElement SessionLayoutRoot = new(), NewSessionHeader = new() { Visibility = Visibility.Collapsed },
        RightPanelHeaderSlot = new(), RightPanelDirectorySlot = new();
    private bool WarmSwitchMetadataPending => false;
    private bool TryCaptureInsightsBinding(out OpenCodeInsightsBinding? binding)
    {
        binding = _selectedSessionId is { } id ? new(id) : null;
        return binding is not null;
    }
    private void RefreshPersistentPtyScope(OpenCodeInsightsBinding? binding, string? directory) { }
    private void BindRightAutomations(OpenCodeInsightsBinding? binding) { }
    private void ClearRightPanelCopyHint() { }
    private void RefreshRightPanelFooter() => ComposerOverviewDirectory = _rightPanelMetadata.Session?.Directory;
    internal string? ComposerOverviewDirectory;
    internal event Action? WindowContextChanged;
    internal int WindowContexts, TreeRenders;
    private void RenderAgentTree() => TreeRenders++;
    private void QueueAgentTreeRefresh() { }
    private readonly Dictionary<string, OpenCodeSessionInfo> _homeProjected = new();
    private void RefreshHomeProjection()
    {
        _homeProjected.Clear();
        foreach (var (id, info) in _sessionItems.Concat(_archivedSessionItems)) _homeProjected[id] = info;
        QueueHomeProjection();
    }
    internal void MetadataSetup(string id)
    {
        _messageBinding = new(id, "/work");
        _rightPanelSessionState = new(id, "/work", null, null, "synthetic") { Title = "stale" };
        _rightPanelMetadataOwner = new(id);
        _treeBinding = new(id);
        _treeDirectory = "/work";
        WindowContextChanged += () => WindowContexts++;
    }
    internal void MetadataReceive(string type, object data) => ApplySessionMetadataEvent(OpenCodeEvent.Parse(JsonSerializer.Serialize(new { type, data })));
    internal void MetadataChild(string id, string root) => _treeChildren[id] = new()
        { Id = id, ParentId = root, Title = "original", Location = new() { Directory = "/work" } };
    internal OpenCodeSessionInfo MetadataHome(string id) => _homeProjected[id];
    internal OpenCodeSessionInfo MetadataChildInfo(string id) => _treeChildren[id];
    internal OpenCodeRightPanelPresentation? MetadataRight => _rightPanelMetadata.Session;
    internal string? MetadataBindingDirectory => _messageBinding?.Directory;
    internal string? MetadataTreeDirectory => _treeDirectory;
    internal bool MetadataNeedsState => _messageHistoryNeedsState;
    internal void MetadataReadComplete(OpenCodeSessionInfo stale)
    {
        AcceptArchivedSessionInfo(ProjectSessionMetadata(stale));
        _sessionTitles[stale.Id!] = ProjectSessionMetadata(stale).Title!;
        if (_sessionTabs.TryGetValue(stale.Id!, out var tab)) ApplySessionTabState(tab);
        RefreshHomeProjection();
    }
    internal void MetadataControlReadComplete(SessionControlState stale) => OnRightPanelSessionMetadata(stale);
    internal void MetadataSwitch(string id)
    {
        _activeTabSessionId = _selectedSessionId = id;
        _messageBinding = new(id, TryGetSessionInfo(id, out var info) ? info.Location?.Directory : null);
        RefreshRightPanelMetadata();
    }
    internal void MetadataReset() => ResetSessionMetadataProjection();
    internal void MetadataArchive(string id)
    {
        AcceptArchivedSessionInfo(_sessionItems[id] with { Time = new() { Archived = 4 } });
        RefreshHomeProjection();
    }
}

