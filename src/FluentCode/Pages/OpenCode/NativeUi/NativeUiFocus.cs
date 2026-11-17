using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace FluentCode.Pages.OpenCode;

/// <summary>
/// Where the focus stays when a card takes away the control that was clicked.
/// The platform moves the focus of a control that is disabled or hidden to the next control in tab order
/// (microsoft-ui-xaml, winui3/release/2.6.5, src/dxaml/xcp/core/core/elements/uielement.cpp, the visibility
/// change: SetFocusOnNextFocusableElement). After a click that next control is whatever follows in the
/// conversation, and a text box that receives the focus scrolls itself into view. So a card calls
/// <see cref="Release"/> first: a focus that came from a click is parked on the nearest tab stop that
/// contains the control (in the conversation: the message list itself), which is already in view.
/// A focus that came from the keyboard is left to the platform: it goes to the next control and that
/// control is brought into view, as before.
/// </summary>
internal static class NativeUiFocus
{
    /// <summary>The rule, without a control: only a focus from a click, and only when it is inside what leaves.</summary>
    internal static bool Parks(FocusState state, bool focusInside) => focusInside && state == FocusState.Pointer;

    /// <summary>Enables or disables a control a click may have focused; disabling releases the focus first.</summary>
    internal static void Enable(Control control, bool enabled)
    {
        if (!enabled && control.IsEnabled) Release(control);
        control.IsEnabled = enabled;
    }

    /// <summary>Call right before <paramref name="leaving"/> is disabled, hidden or removed.</summary>
    internal static void Release(UIElement leaving)
    {
        if (leaving.XamlRoot is not { } root || FocusManager.GetFocusedElement(root) is not Control focused) return;
        var inside = false;
        for (DependencyObject? node = focused; node is not null && !inside; node = VisualTreeHelper.GetParent(node)) inside = ReferenceEquals(node, leaving);
        if (!Parks(focused.FocusState, inside)) return;
        for (var node = VisualTreeHelper.GetParent(leaving); node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is Control { IsTabStop: true, IsEnabled: true, Visibility: Visibility.Visible } park && park.Focus(FocusState.Pointer)) return;
    }
}
