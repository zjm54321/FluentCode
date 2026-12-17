// Native UI/navigation boundaries only. The fork page, menu and HTTP/gate/recovery code are source-linked.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;

namespace Microsoft.UI.Xaml
{
    public class DependencyObject { }
    public class UIElement : DependencyObject { }
    public class FrameworkElement : UIElement { }
}
namespace Microsoft.UI.Xaml.Controls.Primitives
{
    public class FlyoutBase { public Microsoft.UI.Xaml.FrameworkElement? Target { get; set; } }
}
namespace Microsoft.UI.Xaml.Controls
{
    public enum InfoBarSeverity { Informational, Success, Warning, Error }
    public class Flyout : Primitives.FlyoutBase
    {
        internal Func<Primitives.FlyoutBase, IReadOnlyList<FluentCode.Pages.OpenCode.OpenCodeContextCommand?>>? Build { get; set; }
    }
    public class TextBlock : Microsoft.UI.Xaml.FrameworkElement
    {
        public bool IsTextSelectionEnabled { get; set; }
        public string SelectedText { get; set; } = "";
        public Primitives.FlyoutBase? ContextFlyout { get; set; }
        public Primitives.FlyoutBase? SelectionFlyout { get; set; }
        public void SelectAll() { }
    }
    public class RichTextBlock : Microsoft.UI.Xaml.FrameworkElement
    {
        public bool IsTextSelectionEnabled { get; set; }
        public string SelectedText { get; set; } = "";
        public Primitives.FlyoutBase? ContextFlyout { get; set; }
        public Primitives.FlyoutBase? SelectionFlyout { get; set; }
        public void SelectAll() { }
    }
    public class Panel : Microsoft.UI.Xaml.FrameworkElement { public List<Microsoft.UI.Xaml.UIElement> Children { get; } = new(); }
    public class Border : Microsoft.UI.Xaml.FrameworkElement { public Microsoft.UI.Xaml.UIElement? Child { get; set; } }
    public class Viewbox : Microsoft.UI.Xaml.FrameworkElement { public Microsoft.UI.Xaml.UIElement? Child { get; set; } }
    public class UserControl : Microsoft.UI.Xaml.FrameworkElement { public Microsoft.UI.Xaml.UIElement? Content { get; set; } }
    public class ContentControl : Microsoft.UI.Xaml.FrameworkElement { public Microsoft.UI.Xaml.UIElement? Content { get; set; } }
    public class Expander : ContentControl { public object? Header { get; set; } }
}
namespace Microsoft.UI.Xaml.Media
{
    public static class VisualTreeHelper
    {
        public static int GetChildrenCount(Microsoft.UI.Xaml.DependencyObject _) => 0;
        public static Microsoft.UI.Xaml.DependencyObject GetChild(Microsoft.UI.Xaml.DependencyObject root, int _) => root;
    }
}
namespace Windows.ApplicationModel.DataTransfer
{
    public class DataPackage { public void SetText(string _) { } }
    public static class Clipboard { public static void SetContent(DataPackage _) { } public static void Flush() { } }
}
namespace FluentCode.Motion
{
    public static class ActionFeedback { public static void Announce(Microsoft.UI.Xaml.UIElement _, string message) { } }
}
namespace FluentCode.Pages.OpenCode
{
    internal sealed record OpenCodeContextCommand(string Label, string Glyph, Action Invoke)
    {
        public bool Row { get; init; }
        public bool Enabled { get; init; } = true;
        public string? Accelerator { get; init; }
        public string? Tooltip { get; init; }
        public string? Description { get; init; }
        public bool Mirrored { get; init; }
    }
    internal static class OpenCodeContextMenu
    {
        internal static Microsoft.UI.Xaml.Controls.Flyout Create(
            Func<Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase, IReadOnlyList<OpenCodeContextCommand?>> build) => new() { Build = build };
    }
    // IsForkMessageId is extracted verbatim by run.ps1.
    internal sealed partial class OpenCodeConversationView { }
    internal enum OpenCodeSessionTrackReason { Created }
}
namespace FluentCode.Pages
{
    public sealed partial class OpenCodePage
    {
        internal sealed class FakeDispatcher { public bool HasThreadAccess { get; set; } = true; }
        internal FakeDispatcher DispatcherQueue { get; } = new();
        private bool _pageActive { get; set; } = true;
        private bool SourceReady { get; set; } = true;
        private bool _homeActive { get; set; }
        private bool _newSessionDraftActive { get; set; }
        private bool _sessionMissing { get; set; }
        internal bool IsChildComposerSession { get; set; }
        private string? _selectedSessionId { get; set; } = "ses_control";
        private OpenCodePageSource? _source { get; set; }
        private OpenCodeClient? _client { get; set; }
        private CancellationTokenSource? _pageCts { get; set; } = new();
        private int _pageGeneration { get; set; } = 1;
        private int _sourceGeneration { get; set; } = 1;
        private long _sourceRevision { get; set; } = 7;
        private int _sessionGeneration { get; set; } = 1;
        internal bool PendingAction { get; set; }
        internal bool ConfirmRelease { get; set; }
        internal bool AllowNavigation { get; set; } = true;
        internal string OriginalDraft { get; set; } = "original unsent draft";
        internal string ForkDraft { get; set; } = "";
        internal int NavigationCount { get; private set; }
        internal string? Notice { get; private set; }
        internal Func<Task>? Release { get; private set; }
        internal Func<Task>? Reread { get; private set; }
        internal Dictionary<string, OpenCodeSessionInfo> Sessions { get; } = new()
        { ["ses_control"] = new() { Id = "ses_control", Location = new() { Directory = "/work space" } } };
        internal OpenCodePage(OpenCodePageSource source, OpenCodeClient client) { _source = source; _client = client; }
        internal void Unload() { _pageActive = false; _pageGeneration++; _pageCts?.Cancel(); }
        internal void NavigateAway() { _selectedSessionId = "ses_other"; _sessionGeneration++; }
        private bool HasPendingNativeAction() => PendingAction;
        private bool TryGetSessionInfo(string id, out OpenCodeSessionInfo info) => Sessions.TryGetValue(id, out info!);
        private CancellationTokenSource CreateOperationToken(OpenCodePageSource source) => CancellationTokenSource.CreateLinkedTokenSource(source.RevocationToken);
        private void ShowMessage(Microsoft.UI.Xaml.Controls.InfoBarSeverity _, string title, string message) => Notice = title + ":" + message;
        private void InsertSessionItemFirst(OpenCodeSessionInfo info) => Sessions[info.Id!] = info;
        private void RefreshSessionStateUi() { }
        private void RaiseSessionTracked(string id, OpenCode.OpenCodeSessionTrackReason reason) { }
        private Task SwitchToSessionAsync(string id, Action? onBound = null, string? directory = null)
        { if (AllowNavigation) { _selectedSessionId = id; NavigationCount++; onBound?.Invoke(); } return Task.CompletedTask; }
        private void MirrorSessionSelection(string id, bool userInitiated) { }
        private bool TryRestoreWithdrawnText(string text) { if (ForkDraft.Length != 0) return false; ForkDraft = text; return true; }
        private void UpdateComposerButtons() { }
        private void RefreshComposerView() { }
        private void ShowUnknownOperationRecoveryNotice(string title, string message, Func<Task> reread, Func<Task>? release)
        { Notice = title + ":" + message; Reread = reread; Release = release; }
        private Task<bool> ConfirmOperationReleaseAsync(string risk, CancellationToken ct) => Task.FromResult(ConfirmRelease && !ct.IsCancellationRequested);
        private void DismissOperationRecoveryNotice() { Release = null; Reread = null; }
    }
}
