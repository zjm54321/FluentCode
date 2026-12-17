using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.OpenCode;

namespace FluentCode.Pages;

public sealed partial class OpenCodePage
{
    private readonly Dictionary<string, OpenCodeSessionInfo> _archivedSessionItems = new(StringComparer.Ordinal);
    private readonly HashSet<string> _archivedUsedCursors = new(StringComparer.Ordinal);
    private string? _archivedNextCursor;
    private int _archivedListEpoch;
    private bool _archivedLoaded;
    private bool _archivedLoading;
    private bool _archivedLoadMoreFailed;
    private bool _archivedExpanded;
    private string? _archivedMessage;
    private int _archivedLoadedPages;

    partial void OnArchivedCatalogChanged();
    partial void UpdateArchivedSessionBanner();

    private bool TryGetSessionInfo(string id, out OpenCodeSessionInfo info)
        => _sessionItems.TryGetValue(id, out info!) || _archivedSessionItems.TryGetValue(id, out info!);

    private void AcceptArchivedSessionInfo(OpenCodeSessionInfo info)
    {
        info = ProjectSessionMetadata(info);
        if (!IsRootSession(info)) return;
        var id = info.Id!;
        _sessionTitles[id] = string.IsNullOrWhiteSpace(info.Title) ? "未命名会话" : info.Title;
        if (info.Time?.Archived is not null)
        {
            _sessionItems.Remove(id);
            _archivedSessionItems[id] = info;
        }
        else
        {
            _homeArchivedSessions.Remove(id);
            _archivedSessionItems.Remove(id);
            _sessionItems[id] = info;
        }
        if (_sessionTabs.TryGetValue(id, out var tab)) ApplySessionTabState(tab);
        UpdateArchivedSessionBanner();
        OnArchivedCatalogChanged();
    }

    private void ResetArchivedSessionPagination()
    {
        _archivedListEpoch++;
        _archivedSessionItems.Clear();
        _archivedUsedCursors.Clear();
        _archivedNextCursor = null;
        _archivedLoaded = _archivedLoading = _archivedExpanded = _archivedLoadMoreFailed = false;
        _archivedLoadedPages = 0;
        _archivedMessage = null;
        UpdateArchivedSessionBanner();
    }

    /// <summary>Independent archive cursor/depth; shares the catalog read gate, never active paging slots.</summary>
    private async Task LoadArchivedSessionsAsync(bool refresh = false)
    {
        if (!SourceReady || !_pageActive || !_hostWindowVisible || _archivedLoading || _client is not { } client) return;
        if (!refresh && _archivedLoaded && _archivedNextCursor is null) return;
        var first = refresh || !_archivedLoaded;
        var epoch = first ? ++_archivedListEpoch : _archivedListEpoch;
        var generation = _pageGeneration;
        var source = _source;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_pageCts?.Token ?? CancellationToken.None,
            source?.RevocationToken ?? CancellationToken.None, _homeLiveCancellation?.Token ?? CancellationToken.None);
        var ct = linked.Token;
        bool Current() => !ct.IsCancellationRequested && _pageActive && _hostWindowVisible && generation == _pageGeneration
            && epoch == _archivedListEpoch && ReferenceEquals(source, _source) && ReferenceEquals(client, _client);
        _archivedLoading = true;
        _archivedLoadMoreFailed = false;
        _archivedMessage = null;
        OnArchivedCatalogChanged();
        try
        {
            using var flight = await EnterSessionCatalogReadAsync(client, ct);
            if (flight is null || !Current()) return;
            var readVersion = _sessionCatalogEventVersion;
            var retained = first ? _archivedSessionItems.Keys.ToArray() : Array.Empty<string>();
            var rows = first ? new Dictionary<string, OpenCodeSessionInfo>(StringComparer.Ordinal)
                : new Dictionary<string, OpenCodeSessionInfo>(_archivedSessionItems, StringComparer.Ordinal);
            var used = first ? new HashSet<string>(StringComparer.Ordinal) : new HashSet<string>(_archivedUsedCursors, StringComparer.Ordinal);
            var cursor = first ? null : _archivedNextCursor;
            var pages = first ? Math.Max(1, _archivedLoadedPages) : 1;
            var loaded = 0;
            for (var page = 0; page < pages; page++)
            {
                var response = await client.ListSessionsAsync(new()
                {
                    Archived = true, ParentFilter = OpenCodeSessionParentFilter.Roots, Limit = SessionPageSize,
                    Cursor = cursor, Order = cursor is null ? OpenCodeSessionOrders.Desc : null,
                }, ct);
                if (!Current()) return;
                loaded++;
                foreach (var info in response.Data!)
                    if (IsRootSession(info) && info.Time?.Archived is not null
                        && _sessionCatalogEventVersions.GetValueOrDefault(info.Id!) <= readVersion) rows[info.Id!] = info;
                var kind = ClassifySessionCursor(response.Cursor?.Next, out var next);
                if (response.Data!.Count == 0 || kind == SessionCursorKind.Missing) { cursor = null; break; }
                if (kind == SessionCursorKind.Invalid || next == cursor || used.Contains(next!))
                {
                    cursor = null;
                    _archivedLoadMoreFailed = true;
                    _archivedMessage = "归档会话分页游标异常，已停止加载；请重新读取。";
                    break;
                }
                if (cursor is not null) used.Add(cursor);
                cursor = next;
            }
            foreach (var id in retained.Where(id => !rows.ContainsKey(id)))
            {
                try
                {
                    var info = await client.GetSessionInfoAsync(id, ct);
                    if (!Current()) return;
                    if (_sessionCatalogEventVersions.GetValueOrDefault(id) > readVersion) continue;
                    if (IsRootSession(info) && info.Time?.Archived is not null) rows[id] = info;
                    else if (IsRootSession(info)) AcceptArchivedSessionInfo(info);
                }
                catch (OpenCodeApiException error) when (error.StatusCode == 404) { }
            }
            if (!Current()) return;
            foreach (var (id, info) in _archivedSessionItems)
                if (_sessionCatalogEventVersions.GetValueOrDefault(id) > readVersion) rows[id] = info;
            foreach (var id in rows.Keys.Where(id => _sessionCatalogEventVersions.GetValueOrDefault(id) > readVersion
                && !_archivedSessionItems.ContainsKey(id)).ToArray()) rows.Remove(id);
            _archivedSessionItems.Clear();
            foreach (var info in rows.Values) AcceptArchivedSessionInfo(info);
            _archivedLoaded = true;
            _archivedLoadedPages = first ? loaded : _archivedLoadedPages + loaded;
            _archivedNextCursor = cursor;
            _archivedUsedCursors.Clear();
            _archivedUsedCursors.UnionWith(used);
        }
        catch (OperationCanceledException) { }
        catch (OpenCodeException error)
        {
            if (Current())
            {
                if (error is OpenCodeApiException { StatusCode: 400 }) _archivedNextCursor = null;
                _archivedLoadMoreFailed = true;
                _archivedMessage = "已归档会话读取失败；可重新读取，不会重试写操作。";
            }
        }
        finally
        {
            if (epoch == _archivedListEpoch)
            {
                _archivedLoading = false;
                OnArchivedCatalogChanged();
            }
        }
    }

    /// <summary>Archive events are definitive; keep external tabs and drafts, then re-read metadata by ID.</summary>
    private void ApplySessionArchiveEvent(string id, bool archived)
    {
        if (TryGetSessionInfo(id, out var info))
            AcceptArchivedSessionInfo(info with { Time = (info.Time ?? new()) with
                { Archived = archived ? info.Time?.Archived ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() : null } });
        if (_sessionTabs.TryGetValue(id, out var tab))
        {
            tab.IsArchived = archived;
            ApplySessionTabState(tab);
        }
        UpdateArchivedSessionBanner();
    }

    private async Task ReadArchivedSessionEventAsync(string id)
    {
        if (!SourceReady || !_pageActive || _client is not { } client) return;
        var source = _source; var generation = _pageGeneration;
        var version = _sessionCatalogEventVersions.GetValueOrDefault(id);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_pageCts?.Token ?? CancellationToken.None,
            source?.RevocationToken ?? CancellationToken.None);
        try
        {
            using var flight = await EnterSessionCatalogReadAsync(client, linked.Token);
            if (flight is null || !Current()) return;
            var info = await client.GetSessionInfoAsync(id, linked.Token);
            if (Current() && IsRootSession(info) && info.Id == id) AcceptArchivedSessionInfo(info);
        }
        catch (OperationCanceledException) { }
        catch (OpenCodeException) { } // Event state remains authoritative; normal Home catch-up retries metadata.
        bool Current() => !linked.IsCancellationRequested && _pageActive && generation == _pageGeneration
            && ReferenceEquals(source, _source) && ReferenceEquals(client, _client)
            && version == _sessionCatalogEventVersions.GetValueOrDefault(id);
    }
}
