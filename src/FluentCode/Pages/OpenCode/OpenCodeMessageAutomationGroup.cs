using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode.Pages.OpenCode;

// A layout Grid does not create a peer for the message by itself. Keep its layout and give
// Narrator a named group whose children (message content, buttons) retain their own peers.
internal sealed partial class OpenCodeMessageAutomationGroup : Grid
{
    protected override AutomationPeer OnCreateAutomationPeer() => new MessagePeer(this);

    private sealed partial class MessagePeer(OpenCodeMessageAutomationGroup owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
        protected override string GetClassNameCore() => "OpenCodeMessage";
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;
    }
}
