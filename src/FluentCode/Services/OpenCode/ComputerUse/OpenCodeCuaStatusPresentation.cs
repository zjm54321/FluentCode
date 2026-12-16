namespace FluentCode.Services.OpenCode.ComputerUse;

/// <summary>实际执行与已授权空闲的展示边界；授权本身不会点亮活动指示器。</summary>
internal static class OpenCodeCuaStatusPresentation
{
    internal static bool DesktopControlActive(OpenCodeCuaPeerStatus? status) => status?.Running == true;
    internal static bool ShowBar(OpenCodeCuaPeerStatus? status) => status is { Running: true } or { HasGrant: true };
    internal static string Message(OpenCodeCuaPeerStatus? status)
        => status is { Running: true } ? status.AppName is { Length: > 0 } app
            ? $"正在操作「{app}」…" : "正在操控桌面…"
            : status is { HasGrant: true } ? $"已授权「{status.AppName ?? "目标应用"}」（当前空闲）" : "";
}
