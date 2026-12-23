using System;
using System.Threading;
using System.Threading.Tasks;

namespace FluentCode.Services.OpenCode;

/// <summary>Spaces background attach starts, including reconnects, without delaying the selected tab.</summary>
internal sealed class OpenCodePeerAttachPacer
{
    private static readonly TimeSpan Spacing = TimeSpan.FromMilliseconds(100);
    private readonly object _gate = new();
    private DateTimeOffset _nextBackground;
    private string? _selected;
    private TaskCompletionSource _selectionChanged = NewSignal();
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal void Select(string? sessionId)
    {
        lock (_gate)
        {
            if (_selected == sessionId) return;
            _selected = sessionId;
            var previous = _selectionChanged;
            _selectionChanged = NewSignal();
            previous.TrySetResult();
        }
    }

    internal async Task WaitAsync(string sessionId, CancellationToken ct)
    {
        DateTimeOffset due;
        lock (_gate)
        {
            ct.ThrowIfCancellationRequested();
            if (_selected == sessionId) return;
            var earliest = DateTimeOffset.UtcNow + Spacing;
            due = _nextBackground > earliest ? _nextBackground : earliest;
            _nextBackground = due + Spacing;
        }
        while (true)
        {
            Task changed;
            lock (_gate)
            {
                ct.ThrowIfCancellationRequested();
                if (_selected == sessionId) return; // Selection promotes an already queued background attach.
                changed = _selectionChanged.Task;
            }
            var delay = due - DateTimeOffset.UtcNow;
            if (delay <= TimeSpan.Zero) return;
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var timer = Task.Delay(delay, wait.Token);
            var finished = await Task.WhenAny(timer, changed).ConfigureAwait(false);
            if (finished == timer) { await timer.ConfigureAwait(false); return; }
            await wait.CancelAsync().ConfigureAwait(false);
        }
    }
}
