using System;
using System.Collections.Generic;
using System.Linq;
using FluentCode.Services.OpenCode;

namespace FluentCode.Pages.OpenCode;

public enum OpenCodeHomeSessionAction { Delete, Archive, Rename, CopyId, CopyLink, Unarchive, TogglePin }

internal static class OpenCodeHomeClick
{
    // Own-container WinUI ItemClick can supply the container's Content, not the ListViewItem.
    // Tags are actual row metadata, never inferred from visual text or the hidden session selector.
    internal static OpenCodeHomeSessionRow? Resolve(object? clickedItem, object? containerTag, object? contentTag)
        => containerTag as OpenCodeHomeSessionRow ?? clickedItem as OpenCodeHomeSessionRow ?? contentTag as OpenCodeHomeSessionRow;
}
public sealed class OpenCodeHomeSessionActionEventArgs(long revision, OpenCodeHomeSession session, OpenCodeHomeSessionAction action) : EventArgs
{
    public long Revision { get; } = revision;
    public OpenCodeHomeSession Session { get; } = session;
    public OpenCodeHomeSessionAction Action { get; } = action;
}

// Local unbound intent, never settings or a session/global switch. Immutable copy is used by the single create POST.
internal sealed record OpenCodeBlankDraftPreferences(string RuntimeSourceId, Guid Draft, string Directory,
    string? Agent = null, OpenCodeModelRef? Model = null, long Version = 0)
{
    internal Guid BlankSlotId { get; init; }
    internal bool Matches(string runtimeSourceId, Guid draft) => RuntimeSourceId == runtimeSourceId && Draft == draft;
}

/// <summary>Caller-owned source binding identity plus exact remote directory. Neither is a display label.
/// SourceId must change when the adapter's source binding is replaced. No path normalization/case folding.</summary>
public sealed record OpenCodeHomeProjectKey(string SourceId, string Directory);

public sealed record OpenCodeHomeProject(OpenCodeHomeProjectKey Key, string DisplayName, string? ProjectId = null);

/// <summary>An accepted status snapshot overrides DTO outcome entirely. Missing Working never means success.</summary>
public sealed record OpenCodeHomeStatus(bool? Working = null, bool? PendingAction = null,
    bool IsUnread = false, string? Outcome = null)
{
    /// <summary>The displayed completion matches this client's outcome and idle watermark observed during this run;
    /// durable metadata alone can be unread without being an observed completion.</summary>
    public bool IsCompletionObserved { get; init; }
    public bool? QuestionPending { get; init; }
    public bool MutationProtected { get; init; }
    public double? CompletedAt { get; init; }
}

public sealed record OpenCodeHomeSession(OpenCodeHomeProjectKey Project, OpenCodeSessionInfo Info,
    OpenCodeHomeStatus? Status = null);

/// <summary>Already accepted data only. Root/child policy, pagination and transport belong to the adapter.
/// Revision is echoed by every request so a consumer can reject a stale source/snapshot action.
/// IsLoadingMore is the shared next-page request in flight (also folded into IsLoading); LoadMoreFailed means the
/// last next-page request for the current cursor failed, so infinite scroll waits for an explicit retry.</summary>
public sealed record OpenCodeHomeSnapshot(long Revision, IReadOnlyList<OpenCodeHomeProject> Projects,
    IReadOnlyList<OpenCodeHomeSession> Sessions, bool IsLoading = false, string? StatusMessage = null,
    bool HasMoreSessions = false, bool IsLoadingMore = false, bool LoadMoreFailed = false,
    IReadOnlyList<OpenCodeHomeSession>? ArchivedSessions = null, bool ArchivedLoaded = false,
    bool ArchivedLoading = false, bool HasMoreArchivedSessions = false, string? ArchivedMessage = null,
    bool ArchivedLoadMoreFailed = false);

public enum OpenCodeHomeTone { Unknown, Working, WorkingNeedsAction, NeedsAction, Succeeded, Failed, Interrupted, Unread, QuestionBlocked }
public enum OpenCodeHomeDateGroup { Today, Yesterday, ThisWeek, Earlier, Future, Unknown }

public sealed record OpenCodeHomeSessionRow(OpenCodeHomeSession Session, string Title, string ProjectName,
    OpenCodeHomeTone Tone, OpenCodeHomeDateGroup DateGroup, DateTimeOffset? Updated)
{
    public bool IsPinned { get; init; }
    public bool IsArchived => Session.Info.Time?.Archived is not null;
    public DateTimeOffset? ArchivedAt => Session.Info.Time?.Archived is { } archived
        ? OpenCodeHomeProjection.Updated(new() { Time = new() { Updated = archived } }) : null;
    public bool IsUnread => !IsArchived && Session.Status?.IsUnread == true;
    public bool ShowUnreadIndicator => IsUnread && Tone is not (OpenCodeHomeTone.Working or OpenCodeHomeTone.WorkingNeedsAction
        or OpenCodeHomeTone.NeedsAction or OpenCodeHomeTone.QuestionBlocked);
    public bool ShowStatusIndicator => !ShowUnreadIndicator;

    /// <summary>需要你处理：等待回答或权限批准，或本次运行中观察到结束但尚未查看。
    /// 历史未读及操作保护本身不入组；仍在运行的旧完成未读不算“已结束”。</summary>
    public bool NeedsAttention => !IsArchived && Session.Status is { } status
        && (status.QuestionPending == true || status.PendingAction == true
            || status.IsCompletionObserved && IsUnread && status.Working != true);
}

/// <summary>Pure display projection; never creates catalog entries, changes session records, or infers activity.</summary>
public static class OpenCodeHomeProjection
{
    /// <summary>Home can show durable completion/viewed metadata for unopened roots without enrolling
    /// them in notifications. The newer completion wins; a local viewed receipt never moves backwards.</summary>
    public static OpenCodeHomeStatus? Status(OpenCodeSessionUiState? state, OpenCodeSessionInfo info)
    {
        if (info.Time?.Archived is not null) return null;
        var completion = state?.Completion;
        if (info.Outcome is "succeeded" or "failed" or "interrupted"
            && info.Time?.Idle is { } idle && double.IsFinite(idle) && idle >= 0
            && (completion is null || idle >= completion.IdleWatermark))
            completion = new(info.Outcome, idle);
        if (state is null && completion is null) return null;
        var viewed = state?.ViewedWatermark;
        if (info.Time?.Viewed is { } durableViewed && double.IsFinite(durableViewed) && durableViewed >= 0
            && (viewed is null || durableViewed > viewed)) viewed = durableViewed;
        return new(state?.Working, state?.PendingAction,
            completion is not null && (viewed is null || completion.IdleWatermark > viewed), completion?.Outcome ?? info.Outcome)
        {
            IsCompletionObserved = state?.Completion is { } observed && completion == observed,
            QuestionPending = state?.QuestionPending,
            MutationProtected = state?.MutationProtected == true,
            CompletedAt = completion?.IdleWatermark,
        };
    }

    public static OpenCodeHomeTone Classify(OpenCodeHomeSession session)
    {
        if (session.Info.IsArchived) return OpenCodeHomeTone.Unknown;
        var status = session.Status;
        if (status?.QuestionPending == true) return OpenCodeHomeTone.QuestionBlocked;
        if (status?.MutationProtected == true) return OpenCodeHomeTone.NeedsAction;
        if (status?.Working == true)
            return status.PendingAction == true ? OpenCodeHomeTone.WorkingNeedsAction : OpenCodeHomeTone.Working;
        if (status?.PendingAction == true) return OpenCodeHomeTone.NeedsAction;
        var outcome = status is null ? session.Info.Outcome : status.Outcome;
        return outcome switch
        {
            "succeeded" => OpenCodeHomeTone.Succeeded,
            "failed" => OpenCodeHomeTone.Failed,
            "interrupted" => OpenCodeHomeTone.Interrupted,
            _ => OpenCodeHomeTone.Unknown,
        };
    }

    public static DateTimeOffset? Updated(OpenCodeSessionInfo session)
    {
        if (session.Time is not { } time || !double.IsFinite(time.Updated)
            || time.Updated < -62135596800000d || time.Updated > 253402300799999d) return null;
        return DateTimeOffset.FromUnixTimeMilliseconds((long)time.Updated);
    }

    public static OpenCodeHomeDateGroup DateGroup(DateTimeOffset? updated, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (updated is null) return OpenCodeHomeDateGroup.Unknown;
        var date = TimeZoneInfo.ConvertTime(updated.Value, zone).Date;
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        if (date == today) return OpenCodeHomeDateGroup.Today;
        if (date == today.AddDays(-1)) return OpenCodeHomeDateGroup.Yesterday;
        if (date > today) return OpenCodeHomeDateGroup.Future;
        // 本周 = the local calendar week starting Monday; never a rolling seven-day window.
        var weekStart = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        return date >= weekStart ? OpenCodeHomeDateGroup.ThisWeek : OpenCodeHomeDateGroup.Earlier;
    }

    public static IReadOnlyList<OpenCodeHomeSessionRow> Rows(OpenCodeHomeSnapshot snapshot,
        OpenCodeHomeProjectKey? selectedProject, string? search, DateTimeOffset now, TimeZoneInfo zone, bool archivedView = false,
        IReadOnlyList<string>? pinnedSessionIds = null)
    {
        // Preserve the caller's newest-first pin order. Missing/duplicate IDs never manufacture rows.
        var pinRanks = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var id in pinnedSessionIds ?? Array.Empty<string>())
            if (!string.IsNullOrWhiteSpace(id)) pinRanks.TryAdd(id, pinRanks.Count);
        var names = snapshot.Projects.GroupBy(project => project.Key)
            .ToDictionary(group => group.Key, group => group.Last().DisplayName);
        var query = (search ?? string.Empty).Trim();
        var sessions = archivedView ? snapshot.ArchivedSessions ?? Array.Empty<OpenCodeHomeSession>() : snapshot.Sessions;
        return sessions.Where(session => session.Info.IsArchived == archivedView && !string.IsNullOrWhiteSpace(session.Info.Id))
            .Where(session => selectedProject is null || session.Project == selectedProject)
            .Where(session => query.Length == 0 || Matches(session, names, query))
            .GroupBy(session => (session.Project, session.Info.Id)).Select(group => group.Last())
            .Select(session =>
            {
                var updated = archivedView ? Updated(new() { Time = new() { Updated = session.Info.Time!.Archived!.Value } })
                    : session.Status?.Working != true && session.Status?.CompletedAt is { } completed
                    ? Updated(new OpenCodeSessionInfo { Time = new() { Updated = completed } }) : Updated(session.Info);
                var title = string.IsNullOrWhiteSpace(session.Info.Title) ? "未命名会话" : SingleLine(session.Info.Title);
                var name = names.TryGetValue(session.Project, out var supplied) && !string.IsNullOrWhiteSpace(supplied)
                    && supplied != session.Project.Directory ? supplied : ShortName(session.Project.Directory);
                return new OpenCodeHomeSessionRow(session, title, name, Classify(session), DateGroup(updated, now, zone), updated)
                { IsPinned = session.Info.ParentId is null && pinRanks.ContainsKey(session.Info.Id!) };
            })
            .OrderBy(row => archivedView ? 0 : row.IsPinned ? 0 : row.NeedsAttention ? 1 : 2)
            .ThenBy(row => !archivedView && row.IsPinned ? pinRanks[row.Session.Info.Id!] : int.MaxValue)
            .ThenBy(row => archivedView ? OpenCodeHomeDateGroup.Unknown : row.DateGroup).ThenByDescending(row => row.Updated)
            .ThenBy(row => row.Session.Project.SourceId, StringComparer.Ordinal)
            .ThenBy(row => row.Session.Project.Directory, StringComparer.Ordinal)
            .ThenBy(row => row.Session.Info.Id, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Compact project label when the server supplied no name: the directory's last segment
    /// (the full directory stays in tooltips/automation). Never a guessed name.</summary>
    public static string ShortName(string directory)
    {
        var trimmed = directory.TrimEnd('/', '\\');
        var cut = trimmed.LastIndexOfAny(new[] { '/', '\\' });
        var last = cut >= 0 ? trimmed[(cut + 1)..] : trimmed;
        return last.Length == 0 ? directory : last;
    }

    /// <summary>One display line: embedded line breaks/tabs in a title become single spaces.</summary>
    public static string SingleLine(string text)
        => string.Join(' ', text.Split(new[] { '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries).Select(part => part.Trim()).Where(part => part.Length > 0));

    // Search covers what each row actually shows or copies: title, project name/directory and session ID.
    private static bool Matches(OpenCodeHomeSession session, IReadOnlyDictionary<OpenCodeHomeProjectKey, string> names, string query)
        => (session.Info.Title ?? string.Empty).Contains(query, StringComparison.OrdinalIgnoreCase)
        || (session.Info.Id ?? string.Empty).Contains(query, StringComparison.OrdinalIgnoreCase)
        || session.Project.Directory.Contains(query, StringComparison.OrdinalIgnoreCase)
        || names.TryGetValue(session.Project, out var name) && (name ?? string.Empty).Contains(query, StringComparison.OrdinalIgnoreCase);

    internal static DateTimeOffset? DisplayTimestamp(OpenCodeHomeSessionRow row)
        => row.Tone is OpenCodeHomeTone.Working or OpenCodeHomeTone.WorkingNeedsAction or OpenCodeHomeTone.QuestionBlocked
            ? null : row.Updated;

    /// <summary>Right-aligned live status or relative/absolute local timestamp; date grouping is separate.</summary>
    public static string TimeLabel(OpenCodeHomeSessionRow row, DateTimeOffset now)
    {
        if (row.Tone is OpenCodeHomeTone.Working or OpenCodeHomeTone.WorkingNeedsAction) return "进行中";
        if (row.Tone == OpenCodeHomeTone.QuestionBlocked) return "等你回答";
        return row.Updated is { } updated ? OpenCodeTimestampFormatter.FormatDisplay(updated, now, exact: false) : "";
    }
}
