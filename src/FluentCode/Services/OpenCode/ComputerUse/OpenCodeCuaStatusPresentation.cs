using System.Collections.Generic;
using System.Linq;

namespace FluentCode.Services.OpenCode.ComputerUse;

internal sealed record OpenCodeCuaSidebarApp(OpenCodeCuaAppIdentity App, bool IsRemembered, bool IsActiveTarget);

internal sealed record OpenCodeCuaSidebarState(
    bool Enabled,
    bool HasPeer,
    bool EmergencyStopped,
    bool StopBusy,
    OpenCodeCuaPeerStatus? Status,
    IReadOnlyList<OpenCodeCuaSidebarApp> Apps,
    bool SessionWorking = false);

/// <summary>实际执行与已授权空闲的展示边界；授权本身不会点亮活动指示器。</summary>
internal static class OpenCodeCuaStatusPresentation
{
    internal static bool DesktopControlActive(OpenCodeCuaPeerStatus? status) => status?.Running == true;
    internal static bool ShowBar(OpenCodeCuaPeerStatus? status) => status is { Running: true } or { HasGrant: true };
    internal static string Message(OpenCodeCuaPeerStatus? status)
        => status is { Running: true } ? status.AppName is { Length: > 0 } app
            ? $"正在操作「{app}」…" : "正在操控桌面…"
            : status is { HasGrant: true } ? $"已授权「{status.AppName ?? "目标应用"}」（当前空闲）" : "";

    internal static bool SidebarWorking(OpenCodeCuaSidebarState? state)
        => state is not null && (DesktopControlActive(state.Status)
            || (state.SessionWorking && state.Status is { HasGrant: true }));

    internal static OpenCodeCuaSidebarState BuildSidebarState(bool enabled, bool hasPeer, bool emergencyStopped,
        bool stopBusy, OpenCodeCuaPeerStatus? status, IReadOnlyList<OpenCodeCuaAppIdentity> rememberedGrants,
        bool sessionWorking = false)
    {
        List<OpenCodeCuaSidebarApp> apps = [];
        var working = status is { Running: true } || (sessionWorking && status is { HasGrant: true });
        if (enabled || hasPeer || emergencyStopped)
        {
            // Only show apps this session has actually selected/authorized; never dump untouched global grants.
            var candidates = (status?.ActiveApps ?? []).Concat(status?.SessionGrants ?? []);
            foreach (var app in candidates)
            {
                if (apps.Any(existing => existing.App.Matches(app))) continue;
                apps.Add(new(app, rememberedGrants.Any(grant => grant.Matches(app)),
                    working && status?.AppName == app.DisplayName));
            }
        }
        return new(enabled, hasPeer, emergencyStopped, stopBusy, status, apps, sessionWorking);
    }

    internal static bool ShowInSidebar(OpenCodeCuaSidebarState? state, bool showAll)
        => state is not null && (SidebarWorking(state)
            || (showAll && (state.Status is { HasGrant: true } || state.EmergencyStopped
                || (state.Enabled && state.HasPeer))));

    internal static string SidebarBadge(OpenCodeCuaSidebarState state)
        => SidebarWorking(state) ? "操控中"
            : state.EmergencyStopped ? "已急停"
            : state.Status is { HasGrant: true } ? state.Apps.Count > 0 ? $"已授权 {state.Apps.Count}" : "已授权"
            : state.HasPeer ? "待命" : "未连接";

    internal static string SidebarStatusLine(OpenCodeCuaSidebarState state)
        => DesktopControlActive(state.Status) ? Message(state.Status)
            : SidebarWorking(state) ? state.Status?.AppName is { Length: > 0 } app ? $"正在操作「{app}」…" : "正在操控桌面…"
            : state.EmergencyStopped ? "已急停（重开标签可恢复）"
            : state.Status is { HasGrant: true } ? Message(state.Status)
            : state.HasPeer ? "已就绪 · 等待应用授权" : "已启用 · 尚未附加";
}
