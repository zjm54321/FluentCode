using System;
using System.Threading.Tasks;
using Windows.ApplicationModel;

namespace FluentCode.Services.Background;

internal enum StartupTaskStatus { Disabled, Enabled, DisabledByUser, DisabledByPolicy, EnabledByPolicy, Unavailable }

/// <summary>Windows owns startup enablement; settings only control the initial window visibility.</summary>
internal sealed class WindowsStartupTaskService
{
    internal const string TaskId = "FluentCodeStartupTask";

    internal static StartupTaskStatus MapState(StartupTaskState state) => state switch
    {
        StartupTaskState.Disabled => StartupTaskStatus.Disabled,
        StartupTaskState.Enabled => StartupTaskStatus.Enabled,
        StartupTaskState.DisabledByUser => StartupTaskStatus.DisabledByUser,
        StartupTaskState.DisabledByPolicy => StartupTaskStatus.DisabledByPolicy,
        StartupTaskState.EnabledByPolicy => StartupTaskStatus.EnabledByPolicy,
        _ => StartupTaskStatus.Unavailable,
    };

    internal async Task<StartupTaskStatus> GetStatusAsync()
    {
        try
        {
            var task = await StartupTask.GetAsync(TaskId);
            return MapState(task.State);
        }
        catch (Exception) { return StartupTaskStatus.Unavailable; }
    }

    internal async Task<StartupTaskStatus> SetEnabledAsync(bool enable)
    {
        try
        {
            var task = await StartupTask.GetAsync(TaskId);
            if (enable) return MapState(await task.RequestEnableAsync());
            task.Disable();
            return MapState(task.State);
        }
        catch (Exception) { return StartupTaskStatus.Unavailable; }
    }
}
