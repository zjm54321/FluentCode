using System;

namespace FluentCode.Pages.OpenCode;

/// <summary>
/// The native editor owns text and selection until the composition's commit callbacks have drained,
/// not merely until TextCompositionEnded arrives. A queued completion belongs to exactly one cycle.
/// </summary>
internal sealed class OpenCodeComposerComposition
{
    private long _version;
    private Action? _deferredSubmit;
    internal bool IsActive { get; private set; }
    internal bool InPreedit { get; private set; }
    internal bool IsSettling => IsActive && !InPreedit;
    internal event Action<bool>? Changed;

    private void SetActive(bool active)
    {
        if (IsActive == active) return;
        IsActive = active;
        Changed?.Invoke(active);
    }

    internal void Start()
    {
        _version++;
        CancelDeferredSubmit();
        InPreedit = true;
        SetActive(true);
    }

    internal long End()
    {
        var version = ++_version;
        CancelDeferredSubmit();
        InPreedit = false;
        SetActive(true); // Also protect a final commit when the start event was missed on focus transfer.
        return version;
    }

    internal bool CanComplete(long version) => version == _version && IsSettling;

    internal bool TryComplete(long version)
    {
        if (!CanComplete(version)) return false;
        SetActive(false);
        return true;
    }

    // Start, End and Reset clear the slot, so this action belongs only to the current settling version.
    internal bool TryDeferSubmit(Action submit)
    {
        if (!IsSettling || _deferredSubmit is not null) return false;
        _deferredSubmit = submit;
        return true;
    }

    internal void CancelDeferredSubmit() => _deferredSubmit = null;

    internal Action? TakeDeferredSubmit(long version)
    {
        if (version != _version || IsActive) return null;
        var submit = _deferredSubmit;
        CancelDeferredSubmit();
        return submit;
    }

    internal void Reset()
    {
        _version++;
        CancelDeferredSubmit();
        InPreedit = false;
        SetActive(false);
    }
}
