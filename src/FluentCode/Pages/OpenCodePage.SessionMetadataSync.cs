using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using FluentCode.Services.OpenCode;

namespace FluentCode.Pages;

public sealed partial class OpenCodePage
{
    private readonly Dictionary<string, long> _sessionTitleVersions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _sessionDirectoryVersions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Directory, string? ProjectId)> _sessionDirectories = new(StringComparer.Ordinal);
    private long _sessionMetadataVersion;

    private void ResetSessionMetadataProjection()
    {
        _sessionTitleVersions.Clear();
        _sessionDirectoryVersions.Clear();
        _sessionDirectories.Clear();
        _sessionMetadataVersion = 0;
    }

    private bool ApplySessionMetadataEvent(OpenCodeEvent item)
    {
        if (item.Type is not ("session.renamed" or "session.moved" or "session.location.selected")) return false;
        if (item.SessionId is not { Length: > 0 } id || item.Data.ValueKind != JsonValueKind.Object) return true;
        if (item.Type == "session.renamed")
        {
            if (MetadataString(item.Data, "title") is { } title) ApplySessionTitleChange(id, title, fromLocalMutation: false);
        }
        else if ((MetadataString(item.Data, "location") ?? MetadataString(item.Data, "directory")) is { } directory)
        {
            ApplySessionDirectoryChange(id, directory, MetadataString(item.Data, "projectID"));
        }
        return true;
    }

    private static string? MetadataString(JsonElement data, string key)
        => data.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private void ApplySessionTitleChange(string sessionId, string title, bool fromLocalMutation)
    {
        _sessionTitleVersions[sessionId] = ++_sessionMetadataVersion;
        _sessionTitles[sessionId] = title;
        ProjectCachedSessionMetadata(sessionId);
        if (_rightPanelSessionState?.SessionId == sessionId)
            _rightPanelSessionState = _rightPanelSessionState with { Title = title };
        if (_sessionTabs.TryGetValue(sessionId, out var tab))
        {
            tab.LastTitle = title;
            ApplySessionTabState(tab);
            OnTabCatalogChanged(); // Includes saved-tab persistence, even for inactive tabs.
        }
        if (sessionId == _selectedSessionId || sessionId == _activeTabSessionId)
        {
            SessionTitleChanged?.Invoke(CurrentSessionTitle);
            RefreshRightPanelMetadata();
        }
        RenderAgentTree();
        CaptureHomeActionRoots();
        RefreshHomeProjection(); // Cached Home is projected now too; no timer/visibility gate.
        if (fromLocalMutation) MarkHomeMetadataDirty(sessionId);
    }

    private void ApplySessionDirectoryChange(string sessionId, string directory, string? projectId)
    {
        if (string.IsNullOrWhiteSpace(directory)) return;
        var previousProject = _sessionDirectories.TryGetValue(sessionId, out var previous) ? previous.ProjectId : null;
        _sessionDirectories[sessionId] = (directory, string.IsNullOrWhiteSpace(projectId) ? previousProject : projectId);
        _sessionDirectoryVersions[sessionId] = ++_sessionMetadataVersion;
        ProjectCachedSessionMetadata(sessionId);
        if (_rightPanelSessionState?.SessionId == sessionId)
            _rightPanelSessionState = _rightPanelSessionState with { Directory = directory };
        if (_messageBinding?.SessionId == sessionId)
            _messageBinding = _messageBinding with { Directory = directory };
        if (_messageWindowPreview?.Binding.SessionId == sessionId)
            _messageWindowPreview = _messageWindowPreview with { Binding = _messageWindowPreview.Binding with { Directory = directory } };
        for (var i = 0; i < _retainedMessageWindows.Count; i++)
        {
            var window = _retainedMessageWindows[i];
            if (window.Binding.SessionId == sessionId)
                _retainedMessageWindows[i] = window with { Binding = window.Binding with { Directory = directory } };
        }
        if (_treeBinding?.SessionId == sessionId)
        {
            _treeDirectory = directory;
            QueueAgentTreeRefresh(); // Re-scope agent/shell inventories too, without delaying the live labels.
        }
        if (sessionId == _selectedSessionId)
        {
            _messageHistoryNeedsState = true;
            BindComposer(); // Re-scope @file/catalog reads, retaining the controller-owned draft and transcript.
            RefreshRightPanelMetadata();
            if (_messageHistoryWorkflowOwner is null) _ = RefreshMessagesAsync();
        }
        WindowContextChanged?.Invoke();
        RenderAgentTree();
        CaptureHomeActionRoots();
        RefreshHomeProjection();
    }

    private void ProjectCachedSessionMetadata(string id)
    {
        if (_sessionItems.TryGetValue(id, out var session)) _sessionItems[id] = ProjectSessionMetadata(session);
        if (_archivedSessionItems.TryGetValue(id, out var archived)) _archivedSessionItems[id] = ProjectSessionMetadata(archived);
        if (_treeChildren.TryGetValue(id, out var child)) _treeChildren[id] = ProjectSessionMetadata(child);
    }

    // SSE/local acknowledgements are authoritative for this source lifetime. REST can fill other
    // fields, but cannot roll identity/location back, including reads started before the event.
    private OpenCodeSessionInfo ProjectSessionMetadata(OpenCodeSessionInfo info)
    {
        if (info.Id is not { } id) return info;
        if (_sessionTitleVersions.ContainsKey(id) && _sessionTitles.TryGetValue(id, out var title))
            info = info with { Title = title };
        if (_sessionDirectoryVersions.ContainsKey(id) && _sessionDirectories.TryGetValue(id, out var location))
            info = info with { Location = (info.Location ?? new()) with { Directory = location.Directory },
                ProjectId = location.ProjectId ?? info.ProjectId };
        return info;
    }

    private SessionControlState ProjectSessionControlMetadata(SessionControlState state)
    {
        if (_sessionTitleVersions.ContainsKey(state.SessionId) && _sessionTitles.TryGetValue(state.SessionId, out var title))
            state = state with { Title = title };
        if (_sessionDirectoryVersions.ContainsKey(state.SessionId) && _sessionDirectories.TryGetValue(state.SessionId, out var location))
            state = state with { Directory = location.Directory };
        return state;
    }

    partial void ProjectSessionControlMetadata(ref SessionControlState state)
        => state = ProjectSessionControlMetadata(state);

    partial void ProjectLiveSessionDirectory(string sessionId, ref string? directory)
    {
        if (_sessionDirectories.TryGetValue(sessionId, out var live)) directory = live.Directory;
    }
}
