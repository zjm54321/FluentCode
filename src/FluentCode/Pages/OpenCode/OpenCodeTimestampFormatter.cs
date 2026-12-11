using System;
using System.Globalization;

namespace FluentCode.Pages.OpenCode;

internal static class OpenCodeTimestampFormatter
{
    private static readonly TimeSpan RelativeWindow = TimeSpan.FromHours(12);
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    internal static string FormatDisplay(DateTimeOffset timestamp, DateTimeOffset now, bool exact)
    {
        var elapsed = now - timestamp;
        if (!exact && elapsed >= TimeSpan.Zero && elapsed < RelativeWindow)
        {
            if (elapsed < Minute) return "刚刚";
            if (elapsed < Hour) return ((int)elapsed.TotalMinutes).ToString(CultureInfo.InvariantCulture) + " 分钟前";
            return ((int)elapsed.TotalHours).ToString(CultureInfo.InvariantCulture) + " 小时前";
        }

        var local = timestamp.ToLocalTime();
        var format = (local.Year == now.ToLocalTime().Year ? "" : "yyyy年") + "M月d日 HH:mm" + (exact ? ":ss" : "");
        return local.ToString(format, CultureInfo.InvariantCulture);
    }

    internal static bool NeedsLiveRefresh(DateTimeOffset timestamp, DateTimeOffset now)
    {
        var elapsed = now - timestamp;
        return elapsed >= -Minute && elapsed < RelativeWindow;
    }
}
