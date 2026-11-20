using System;
using System.Collections.Immutable;
using System.Linq;
using FluentCode.Services.OpenCode;

namespace FluentCode.Pages.OpenCode;

/// <summary>WinUI-free lifetime and wording of the withdrawal choice. Cancellation/closing and a button race to one
/// result; a late button cannot replace it. The coordinator retains the gate lease, not this model.</summary>
internal sealed class OpenCodeRollbackConfirmationState
{
    private readonly object _gate = new();
    private SessionRevertFileChoice? _choice;

    internal OpenCodeRollbackConfirmationState(SessionRevertFileDecision decision)
    {
        Decision = decision ?? throw new ArgumentNullException(nameof(decision));
        Files = decision.Files.Take(OpenCodeRevertBarPresentation.MaxFiles).ToImmutableArray();
    }

    internal SessionRevertFileDecision Decision { get; }
    internal ImmutableArray<string> Files { get; }
    internal int FilesNotListed => Math.Max(0, Decision.Files.Length - Files.Length);
    internal string Title => OpenCodeRollbackCopy.ConfirmationTitle;
    internal string Summary => Decision.Knowledge == SessionRevertFileKnowledge.Unknown
        ? OpenCodeRollbackCopy.ConfirmationUnknown
        : OpenCodeRollbackCopy.ConfirmationFiles(Decision.Files.Length);
    internal bool CanKeepFiles => Decision.CanKeepFiles;
    internal string? KeepFilesNote => CanKeepFiles ? OpenCodeRollbackCopy.ConfirmationKeepFilesNote : null;
    internal bool ConfirmIsDefault => !Files.IsEmpty;

    internal bool TryChoose(SessionRevertFileChoice choice)
        => Decision.Choices.Contains(choice) && TryComplete(choice);
    internal bool MarkStale() => TryComplete(SessionRevertFileChoice.Cancelled);
    internal SessionRevertFileChoice Finish()
    {
        TryComplete(SessionRevertFileChoice.Cancelled);
        lock (_gate) return _choice!.Value;
    }
    private bool TryComplete(SessionRevertFileChoice choice)
    {
        lock (_gate)
        {
            if (_choice is not null) return false;
            _choice = choice;
            return true;
        }
    }
}
