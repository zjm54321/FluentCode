using System;
using System.IO;
using System.Linq;

internal static partial class Program
{
    private static void ConversationPoolContracts(string root)
    {
        string Read(string path) => File.ReadAllText(Path.Combine(root, "src/FluentCode", path)).Replace("\r\n", "\n");
        var pool = Read("Pages/OpenCodePage.ConversationViews.cs");
        var page = Read("Pages/OpenCodePage.xaml.cs");
        var view = Read("Pages/OpenCode/OpenCodeConversationView.cs");
        Check(page.Contains("private OpenCodeConversationView _conversationView = null!;")
            && pool.Contains("MaxRetainedConversationViews = 5")
            && pool.Contains("new(MaxRetainedConversationViews - 1, EvictConversationView)"),
            "pool.single-mutable-active-plus-four-cached");
        Check(pool.Contains("bool Current() => ReferenceEquals(view, _conversationView);")
            && new[] { "BindingCleared", "PendingSteerWithdrawRequested", "PendingSteerDeliveryChangeRequested",
                "QuestionAnchorsChanged", "IdleViewportInvalidated", "TurnOutlineChanged", "HistoryViewportChanged",
                "RollbackRequested", "SubagentSessionRequested", "TerminalRequested", "NativeUiAssistantRequested",
                "NativeUiBrowserRequested", "BrowserPageRequested" }
                .All(name => pool.Split('\n').Single(line => line.Contains("view." + name + " +=")).Contains("Current()")),
            "pool.every-page-event-fences-inactive-sender");
        Check(pool.Contains("outgoing.DetachViewport();") && pool.Contains("outgoing.Visibility = Visibility.Collapsed;")
            && pool.Contains("AutomationProperties.SetAutomationId(outgoing, string.Empty);")
            && pool.Contains("AutomationProperties.SetAutomationId(scratch, string.Empty);")
            && pool.Contains("_conversationView.Visibility = Visibility.Visible;")
            && pool.Contains("AutomationProperties.SetAutomationId(_conversationView, \"OpenCodeMessageList\");"),
            "pool.only-active-view-exposes-transcript-automation-id");
        Check(pool.Contains("ReferenceEquals(retained.Window.Older, window.Older)")
            && pool.Contains("ReferenceEquals(retained.Window.Latest, window.Latest)")
            && !pool.Contains(".ApplyMessages("), "pool.hit-keeps-rows-and-rejects-background-window-replacement");
        Check(pool.Contains("slot.View.ClearMessages();") && pool.Contains("MessageHost.Children.Remove(slot.View);")
            && pool.Contains("OpenCodeImageContext.Unbind(slot.View);")
            && Read("Pages/OpenCodePage.Tabs.cs").Contains("RetireConversationSession(entry.SessionId);")
            && Read("Pages/OpenCodePage.MessageBinding.cs").Contains("ClearRetainedConversationViews();")
            && page.Contains("ClearRetainedConversationViews();\n        _conversationView.DetachViewport();"),
            "pool.eviction-tab-close-source-and-unload-release-ownership");
        Check(view.Contains("if (_inactive) return;") && view.Contains("OpenCodeWorkingClock.Shared.LeaveSeconds(UpdateRetryStatus);")
            && view.Contains("OpenCodeToolDetailPopup.CloseForSubtree(this);") && view.Contains("HideContextFlyouts(this);")
            && view.Contains("part.Type == OpenCodePartTypes.Tool && part.Name == \"native_ui\"")
            && pool.Contains("!_conversationView.CanRetainVisualTree"),
            "pool.detached-retry-popup-context-and-native-airspace-policy");
        Check(Read("Pages/OpenCodePage.TurnNavigator.cs").Contains("PreviewProvider = turn => _conversationView.TurnPreview(turn)")
            && Read("Pages/OpenCodePage.RuntimeFeedback.cs").Contains("ReferenceEquals(conversation, _conversationView)")
            && Read("Pages/OpenCodePage.ViewAcknowledgement.cs").Contains("_viewportConversation"),
            "pool.navigator-detail-and-ack-bind-active-view");
        Console.WriteLine("PASS r33 pool source contracts: 7 assertions (production UI wiring; native/UIA behavior remains live verification).");
    }
}
