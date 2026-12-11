using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace FluentCode.Pages.OpenCode;

// Owns the toggle and clock subscription for one timestamp without changing the
// surrounding row's gesture (e.g. the Home session's navigate-on-click surface).
internal sealed class OpenCodeTimestampView : IDisposable
{
    private readonly TextBlock _text;
    private readonly string _prefix;
    private DateTimeOffset? _timestamp;
    private DateTimeOffset _nextChange;
    private string _fallback = "";
    private string? _tooltip;
    private bool _exact;
    private bool _active = true;

    internal OpenCodeTimestampView(TextBlock text, string prefix = "")
    {
        _text = text;
        _prefix = prefix;
        text.Tapped += Toggle;
        text.Loaded += Loaded;
        text.Unloaded += Unloaded;
    }

    internal void Bind(DateTimeOffset? timestamp, DateTimeOffset now, string fallback = "")
    {
        if (_timestamp != timestamp) _exact = false;
        _timestamp = timestamp;
        _fallback = fallback;
        Refresh(now);
    }

    internal void SetActive(bool active)
    {
        _active = active;
        if (active) Refresh(DateTimeOffset.UtcNow);
        else LeaveClock();
    }

    private void Loaded(object sender, RoutedEventArgs args) => Refresh(DateTimeOffset.UtcNow);
    private void Unloaded(object sender, RoutedEventArgs args) => LeaveClock();

    private void Toggle(object sender, TappedRoutedEventArgs args)
    {
        if (_timestamp is null) return;
        args.Handled = true;
        _exact = !_exact;
        Refresh(DateTimeOffset.UtcNow);
    }

    private void Refresh(DateTimeOffset now)
    {
        var display = _fallback;
        string? tooltip = null;
        var live = false;
        if (_timestamp is { } timestamp)
        {
            display = _prefix + OpenCodeTimestampFormatter.FormatDisplay(timestamp, now, _exact);
            tooltip = OpenCodeTimestampFormatter.FormatDisplay(timestamp, now, exact: true);
            live = _active && _text.IsLoaded && !_exact && OpenCodeTimestampFormatter.NeedsLiveRefresh(timestamp, now);
            if (live)
            {
                var elapsed = now - timestamp;
                var unit = elapsed.TotalHours >= 1 ? TimeSpan.TicksPerHour : TimeSpan.TicksPerMinute;
                var nextTicks = elapsed.Ticks < 0 ? 0 : (elapsed.Ticks / unit + 1) * unit;
                _nextChange = timestamp.AddTicks(Math.Min(nextTicks, (DateTimeOffset.MaxValue - timestamp).Ticks));
            }
        }
        if (_text.Text != display) _text.Text = display;
        if (_tooltip != tooltip)
        {
            _tooltip = tooltip;
            ToolTipService.SetToolTip(_text, tooltip);
        }
        if (live) OpenCodeWorkingClock.Shared.JoinSeconds(Tick);
        else LeaveClock();
    }

    private void Tick(DateTimeOffset now)
    {
        if (now >= _nextChange) Refresh(now);
    }

    private void LeaveClock() => OpenCodeWorkingClock.Shared.LeaveSeconds(Tick);

    public void Dispose()
    {
        LeaveClock();
        _text.Tapped -= Toggle;
        _text.Loaded -= Loaded;
        _text.Unloaded -= Unloaded;
    }
}
