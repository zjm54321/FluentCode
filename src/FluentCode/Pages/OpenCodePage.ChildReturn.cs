using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FluentCode.Pages;

public sealed partial class OpenCodePage
{
    // Keep a direct return action when the tree's own return button is not resident.
    internal static bool ShowChildFooterReturn(bool childSession, bool hasVerifiedParent, bool drawerResidentAndOpen)
        => childSession && hasVerifiedParent && !drawerResidentAndOpen;

    private void InitializeChildReturn()
    {
        SessionPane.RegisterPropertyChangedCallback(SplitView.IsPaneOpenProperty, (_, _) => RefreshChildReturnButton());
        SessionPane.RegisterPropertyChangedCallback(SplitView.DisplayModeProperty, (_, _) => RefreshChildReturnButton());
    }

    private void RefreshChildReturnButton()
    {
        RefreshChildBrowserButton();
        var verified = _treeParentTarget is not null && _treeBinding is { } binding && IsTreeCurrent(binding);
        var childSession = IsChildComposerSession && _pageActive && !_sessionMissing;
        var leftResidentAndOpen = SessionPane.DisplayMode == SplitViewDisplayMode.Inline && SessionPane.IsPaneOpen;
        ChildReturnButton.Visibility = ShowChildFooterReturn(childSession, verified, leftResidentAndOpen)
            ? Visibility.Visible : Visibility.Collapsed;
        ChildReturnButton.IsEnabled = !_treeParentReturnBusy;
        RefreshChildDrawerButtons(childSession, leftResidentAndOpen);
    }

    // Same verified-parent route as the tree button: no separate navigation or ancestry guess.
    private void ChildReturnButton_Click(object sender, RoutedEventArgs e) => _ = ReturnFromAgentTreeAsync();
}
