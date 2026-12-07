using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using FluentCode.Pages;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml.Controls;
using static Program;

internal static class NotifyDraftSlotTests
{
    private const string SessionA = "ses_test";
    private const string SessionB = "ses_notification";
    private const string Request = "request_notification";
    private const string Located = """
        {"data":[{"id":"ses_notification","projectID":"p","cost":0,"tokens":{},
          "time":{"created":1,"updated":3},"location":{"directory":"/synthetic"}}]}
        """;

    internal static async Task Run()
    {
        await PreservesBothSessionDrafts();
        await CapturesEditsDuringLookup();
        await RefusesWithoutTakingOver(recovery: false);
        await RefusesWithoutTakingOver(recovery: true);
        await LeavesHomeAndBlankTabs();
        Console.WriteLine("PASS: notification navigation preserves independent drafts and refuses IME/recovery without changing the active tab.");
    }

    private static async Task PreservesBothSessionDrafts()
    {
        using var f = new Fixture();
        var page = f.Page;
        page.UseNotificationTestTab(SessionB);
        page.Text("B already has a draft");
        page.UseNotificationTestTab(SessionA);
        await page.Command("keep A's arguments");
        await page.File();
        var before = page.Snapshot;
        var text = page.Composer.Text;
        page.Composer.Select(2, 5);
        ArrangeLookup(f);

        await Notify(f);
        page.DrainView();

        CheckBSelected(page);
        Check(page.Snapshot.Text == "B already has a draft" && page.Snapshot.SelectedCommand is null
            && page.Snapshot.Attachments.Count == 0, "B activates its own draft, not A's text, command or attachment");
        Check(page.SavedNotificationDraft(SessionA) == (text, 2, 5), "A's page slot retains its visible text and selection");
        page.UseNotificationTestTab(SessionA);
        Check(page.Snapshot.Text == before.Text && page.Snapshot.SelectedCommand == "review"
            && page.Snapshot.Attachments.SequenceEqual(before.Attachments)
            && page.Snapshot.Attachments.Count == 1 && page.Composer.Text == text
            && (page.Composer.SelectionStart, page.Composer.SelectionLength) == (2, 5),
            "returning to A restores its text, command, attachment and selection");
        Check(!page.RecoveryPending && page.DraftSlotSuspensions == 0 && f.Http.Posts == 0,
            "notification and return did not display the yellow recovery banner or submit anything");
    }

    private static async Task CapturesEditsDuringLookup()
    {
        using var f = new Fixture();
        var page = f.Page;
        page.UseNotificationTestTab(SessionA);
        page.Text("before lookup");
        var reply = Signal<HttpResponseMessage>();
        ArrangeLookup(f, reply.Task);
        var pending = Notify(f);
        Check(!pending.IsCompleted && f.Http.Path == "/api/session" && page.NotificationState.Session == SessionA,
            "the real session lookup is in flight while A remains active");
        page.Text("latest edit while locating B");
        page.Composer.Select(7, 4);
        reply.SetResult(Json(Located));
        await pending;

        CheckBSelected(page);
        Check(!page.Snapshot.HasDraft && page.SavedNotificationDraft(SessionA) == ("latest edit while locating B", 7, 4),
            "navigation captured the final edit and selection after the lookup, without carrying them to B");
        page.UseNotificationTestTab(SessionA);
        Check(page.Snapshot.Text == "latest edit while locating B"
            && (page.Composer.SelectionStart, page.Composer.SelectionLength) == (7, 4), "return restores the during-lookup edit");
    }

    private static async Task RefusesWithoutTakingOver(bool recovery)
    {
        using var f = new Fixture();
        var page = f.Page;
        page.UseNotificationTestTab(SessionA);
        page.Text("A's committed draft");
        if (recovery)
            page.EnterNotificationTestRecovery();
        else
        {
            page.Composing = true;
            page.ObserveText("A's committed draft + 预编辑");
        }
        page.Composer.Select(4, 3);
        var owner = page.NotificationState;
        var visible = page.Composer.Text;
        var active = page.Snapshot;
        var suspended = page.DraftSlotSuspensions;
        var ackInvalidations = page.AckInvalidations;
        ArrangeLookup(f);

        await Notify(f, new(NotificationInteractionStatus.Succeeded, "synthetic accepted receipt"));
        Check(page.CatalogContains(SessionB) && page.NotificationState == owner,
            "inserting B's catalog metadata neither opens B's tab nor changes the active binding, draft slot, or recovery actor");
        Check(page.NotificationStatuses.Count == 0 && page.NotificationFocusedRequests.Count == 0
            && page.SuppressedInteractions == 0, "a refused notification neither focuses B, applies its result, nor reports success or a shell error");
        Check(page.Messages.Single().StartsWith("尚未切换", StringComparison.Ordinal),
            "refusal gives the page's finish-input or resolve-recovery instruction");
        Check(await page.NavigateNotificationSession(SessionB) == -1, "real navigation reports the refusal sentinel");
        Check(page.NotificationState == owner && page.Snapshot.Token == active.Token && page.Snapshot.Text == active.Text
            && page.Composer.Text == visible && (page.Composer.SelectionStart, page.Composer.SelectionLength) == (4, 3)
            && page.RecoveryPending == recovery && page.DraftSlotSuspensions == suspended
            && page.SavedNotificationDraft(SessionB) is null && page.AckInvalidations == ackInvalidations
            && page.Refreshes == 0 && f.Http.Posts == 0,
            "refusal preserves the preedit or recovery actor without changing acknowledgment, refresh or submission state");
    }

    private static async Task LeavesHomeAndBlankTabs()
    {
        foreach (var home in new[] { true, false })
        {
            using var f = new Fixture();
            var page = f.Page;
            if (home) page.EnterNotificationTestHome();
            else
            {
                page.OpenBlankTab();
                page.Text("independent blank draft");
            }
            var blank = page.NotificationState.BlankId;
            Check(home ? page.NotificationState.Home : page.NotificationState.Blank && blank is not null,
                "fixture starts on the requested Home or blank surface");
            ArrangeLookup(f);

            await Notify(f);
            CheckBSelected(page);
            Check(!page.Snapshot.HasDraft, "no Home or blank text is adopted by the destination");
            if (blank is { } id)
                Check(page.SavedNotificationBlank(id) == "independent blank draft",
                    "the originating blank tab and its captured text remain available");
        }
    }

    private static void CheckBSelected(OpenCodePage page)
    {
        var state = page.NotificationState;
        Check(state.Session == SessionB && Equals(state.Tab, SessionB) && state.Slot?.SessionId == SessionB
            && page.Snapshot.IsActive && !state.Home && !state.Blank && state.BlankId is null,
            "notification selected B's tab and active draft slot, exited Home/blank state");
        Check(page.NotificationFocusedRequests.SequenceEqual(new[] { Request })
            && page.NotificationStatuses.SequenceEqual(new[] { OpenCodeNavigationStatus.Succeeded }),
            "the successful page navigation focused the target form and reported success");
        Check(!page.RecoveryPending && page.DraftSlotSuspensions == 0,
            "successful notification never entered yellow draft recovery");
    }

    private static void ArrangeLookup(Fixture f, Task<HttpResponseMessage>? reply = null)
        => f.Http.Respond = (request, _) => request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == "/api/session"
            ? reply ?? Task.FromResult(Json(Located))
            : throw new InvalidOperationException("Unexpected notification test HTTP: " + request.Method);

    private static Task Notify(Fixture f, NotificationInteractionResult? receipt = null)
        => f.Page.ProcessNotificationForTest(new(NotificationSource.OpenCode, f.Source.Identity,
            SessionB, Request, NotificationNavigationKind.Form), receipt);
}

namespace FluentCode.Pages
{
    public sealed partial class OpenCodePage
    {
        internal (string? Session, int Generation, object? Tab, OpenCodeDraftSlotKey? Slot,
            bool Home, bool Blank, Guid? BlankId, object? RecoveryActor, object? RecoverySlot, object? RecoveryTab)
            NotificationState => (_selectedSessionId, _sessionGeneration, (SessionTabs.SelectedItem as TabViewItem)?.Tag,
                _activeDraftSlot?.Key, _homeActive, _newSessionDraftActive, _activeBlankSlotId,
                _draftRecoveryActor, _draftRecoverySlot, _draftRecoveryTab);
        internal int DraftSlotSuspensions => _composerView!.DraftSlotSuspensions;
        internal List<OpenCodeNavigationStatus> NotificationStatuses { get; } = new();
        internal IReadOnlyList<string> NotificationFocusedRequests => _interactionsView.FocusedRequests;
        internal bool CatalogContains(string id) => _sessionItems.ContainsKey(id);
        internal (string Text, int Start, int Length)? SavedNotificationDraft(string id)
            => _draftSlots.Values.SingleOrDefault(slot => slot.Key.SessionId == id) is { } slot
                ? (slot.VisibleText, slot.SelectionStart, slot.SelectionLength) : null;
        internal string? SavedNotificationBlank(Guid id) => _blankTabs[id].Slot?.VisibleText;
        internal Task ProcessNotificationForTest(NotificationNavigationTarget target, NotificationInteractionResult? result)
            => ProcessNavigationTargetAsync(target, result);
        internal Task<int> NavigateNotificationSession(string id) => NavigateToSessionAsync(id);
        internal void UseNotificationTestTab(string id)
        {
            Switch(id);
            MirrorSessionSelection(id, userInitiated: true);
        }
        internal void EnterNotificationTestRecovery() => ForceSuspendDraftSlot("synthetic existing recovery");
        internal void EnterNotificationTestHome()
        {
            Check(TryPrepareDraftSlotNavigation(), "fixture can leave the initial session for Home");
            _homeActive = true;
            _activeTabSessionId = null;
            BindComposer();
            SelectSessionTabSilently(null);
        }

        // Existing page hooks outside the composer harness: model native tab selection and card
        // focus as inert controls. The catalog insertion, lookup and binding are production methods.
        private void MirrorSessionSelection(string id, bool userInitiated)
        {
            if (_draftRecoveryPending || (_homeActive && !userInitiated)) return;
            if (!_sessionTabs.ContainsKey(id)) CreateSessionTab(id);
            _activeTabSessionId = id;
            SelectSessionTabSilently(id);
        }
        private void OnSessionCatalogChanged() { }
        private void CancelSavedTabSelection() { }
        private bool EnqueueNavigation(NotificationNavigationTarget target, NotificationInteractionResult? result)
            => throw new InvalidOperationException("Unexpected notification requeue in the active fixture.");
        private void RaiseNavigationHandled(OpenCodeNavigationStatus status, string detail, NotificationNavigationTarget? target)
            => NotificationStatuses.Add(status);
        private sealed class SessionReturnTarget { }
        private static SessionReturnTarget? CreateVerifiedParentTarget(OpenCodeSessionInfo info, string id) => null;
        private void ClearSessionReturnContext() { }
        private void InstallSessionReturnContext(SessionReturnTarget? target) { }
        private readonly RecoveryPanelStub _sessionRecoveryPanel = new();
        private sealed class RecoveryPanelStub
        {
            internal void HideConfirm() { }
            internal void SetBusy(bool busy, string? detail) { }
        }
        private readonly PermissionBarStub PermissionBar = new();
        private sealed class PermissionBarStub { internal bool IsOpen { get; set; } }
        private object? _recoveryOrigin { get; set; }
        private bool _interactionBusy { get; set; }
        private int _mutationEpoch { get; set; }
    }
}

namespace FluentCode.Pages.OpenCode
{
    internal sealed partial class InteractionsViewStub
    {
        internal List<string> FocusedRequests { get; } = new();
        internal void ClearAll() { }
        internal bool TryFocusCard(bool isForm, string id)
        {
            if (!isForm) throw new InvalidOperationException("Expected a form notification.");
            FocusedRequests.Add(id);
            return true;
        }
    }
}
