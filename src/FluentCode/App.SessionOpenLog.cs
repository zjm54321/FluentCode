using System;
using System.IO;
using System.Threading.Tasks;
using FluentCode.Services.OpenCode;

namespace FluentCode;

public partial class App
{
    /// <summary>
    /// Points the session-open timing record at <c>&lt;app data root&gt;/logs/session-open.log</c> (beside crash.log).
    /// The root is resolved by the writing thread, never here; an isolated smoke run therefore writes into its own root.
    /// </summary>
    private static void InitializeSessionOpenLog()
    {
        var version = typeof(App).Assembly.GetName().Version;
        OpenCodeSessionOpenLog.Shared.Configure(
            static () => Path.Combine(Services.Configuration.AppDataPaths.GetRootDirectory(null), "logs", "session-open.log"),
            version is null ? null : $"{version.Major}.{version.Minor}.{version.Build}");
    }

    /// <summary>Best effort at shutdown: what is queued is written, and the wait is bounded to about 200 ms.</summary>
    private static Task FlushSessionOpenLogAsync()
        => Task.WhenAll(OpenCodeSessionOpenLog.Shared.FlushAsync(TimeSpan.FromMilliseconds(200)),
            OpenCodeRuntimeLog.Shared.FlushAsync(TimeSpan.FromMilliseconds(200)));
}
