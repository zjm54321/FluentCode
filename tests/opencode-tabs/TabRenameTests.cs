using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Pages;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.Notifications;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

internal static class TabRenameTests
{
    private static int _checks;
    private static void Check(bool value, string label)
    {
        _checks++;
        if (!value) throw new InvalidOperationException(label);
    }
    private sealed class Server : HttpMessageHandler
    {
        internal int Gets, Writes;
        internal bool Unknown, Unreadable, Reject, Archived;
        internal string Title = "original";
        internal Func<int, Task>? BeforeRead;
        internal OpenCodeClient Client() => new(new HttpClient(this, false),
            new() { BaseUrl = "https://offline.invalid", AuthenticationMode = OpenCodeAuthenticationMode.None }, true);
        private static HttpResponseMessage Json(HttpStatusCode code, string body) => new(code)
            { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Check(request.RequestUri!.AbsolutePath == "/api/session/ses_target", "rename uses the target session, not the active tab");
            if (request.Method == HttpMethod.Get)
            {
                Gets++;
                if (BeforeRead is { } read) await read(Gets);
                if (Unreadable) throw new HttpRequestException("synthetic unavailable state");
                return Json(HttpStatusCode.OK, "{\"data\":{\"id\":\"ses_target\",\"projectID\":\"p\",\"cost\":0,\"tokens\":{},"
                    + "\"time\":{\"created\":1,\"updated\":3" + (Archived ? ",\"archived\":4" : "") + "},\"location\":{\"directory\":\"/work\"},\"title\":" + JsonSerializer.Serialize(Title) + "}}");
            }
            Check(request.Method == HttpMethod.Patch, "rename reuses guarded PATCH");
            Writes++;
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Check(body.RootElement.EnumerateObject().Count() == 1, "root action sends one confirmed field");
            if (Reject) return Json(HttpStatusCode.BadRequest, "{\"_tag\":\"InvalidRequestError\",\"message\":\"synthetic rejection\"}");
            if (body.RootElement.TryGetProperty("archived", out var archived)) Archived = archived.GetBoolean();
            else { Check(body.RootElement.GetProperty("title").GetString() == "renamed", "rename sends confirmed title"); Title = "renamed"; }
            if (Unknown) { Unreadable = true; throw new HttpRequestException("synthetic lost reply"); }
            return new(HttpStatusCode.NoContent);
        }
    }
    private sealed class Fixture : IDisposable
    {
        internal readonly Server Http = new();
        internal readonly OpenCodeInteractionGate Gate = OpenCodeInteractionGate.Shared;
        internal readonly OpenCodePageSource Source;
        internal readonly OpenCodeClient Client;
        internal readonly OpenCodePage Page;
        internal Fixture(bool home = false)
        {
            Source = new("rename-" + Guid.NewGuid().ToString("N"), 7, Http.Client);
            Client = Http.Client();
            Page = new(Source, Client, Gate, home);
        }
        public void Dispose() { Client.Dispose(); Http.Dispose(); }
    }
    private static TextBox RenameInput(ContentDialog dialog)
    {
        Check(NativeUiAirspace.Active == 1, "dialog synchronously owns native airspace");
        Check(dialog.DefaultButton == ContentDialogButton.Primary, "rename Enter confirms primary");
        var input = ((StackPanel)dialog.Content!).Children.OfType<TextBox>().Single();
        Check(input.Focused && input.SelectedAll && input.Text == "original", "rename focuses/selects the accepted original title");
        input.Text = " ";
        Check(!dialog.IsPrimaryButtonEnabled, "empty name cannot be confirmed");
        input.Text = "renamed";
        Check(dialog.IsPrimaryButtonEnabled, "nonempty confirmed name enables save");
        return input;
    }
    private static void ConfirmRename()
        => ContentDialog.Respond = dialog => { RenameInput(dialog); return Task.FromResult(ContentDialogResult.Primary); };

    private static async Task Main()
    {
        ReconnectSelection();
        SessionMetadataTests.Run();
        await MenusAndKeyboard();
        await AcceptedPublication();
        await OwnershipFences();
        await UnknownRecovery();
        await RejectionAndDestructiveDefaults();
        await ArchiveMenusAndActions();
        await PinMenusAndLocalAction();
        Check(NativeUiAirspace.Active == 0, "all dialog airspace scopes released");
        Console.WriteLine($"PASS tab rename: {_checks} assertions; production page flow/menu/F2/header, coordinator/gate/client; inert WinUI/catalog, fake HTTP only.");
    }
    private static void ReconnectSelection()
    {
        using var f = new Fixture();
        f.Page.AddTab("ses_a", active: true);
        f.Page.AddTab("ses_b");
        var a = f.Page.Item("ses_a");
        var b = f.Page.Item("ses_b");
        f.Page.RememberAndClearTranscript();
        f.Page.RestoreCatalog("ses_a");
        Check(f.Page.ReconnectReloads == 1 && ReferenceEquals(f.Page.SelectedItem, a),
            "reconnection automatically reloads the remembered tab when the user has not moved");
        f.Page.RememberAndClearTranscript();
        f.Page.ClickUnavailable("ses_b");
        Check(ReferenceEquals(f.Page.SelectedItem, b) && !f.Page.IsHome && f.Page.HasTab("ses_a"),
            "unavailable session click retains the native tab and does not return Home");
        f.Page.RestoreCatalog("ses_a");
        Check(f.Page.ReconnectReloads == 1, "an older tab refresh cannot override a newer manual selection");
        f.Page.RestoreCatalog("ses_b");
        Check(f.Page.ReconnectReloads == 2 && f.Page.Selected == "ses_b" && ReferenceEquals(f.Page.SelectedItem, b)
            && ReferenceEquals(f.Page.Item("ses_a"), a), "catalog recovery reloads the selected tab, preserving both native actors");
    }
    private static async Task MenusAndKeyboard()
    {
        using var f = new Fixture();
        var menu = f.Page.AddTab("ses_target");
        var commands = menu.Open().Where(command => command is not null).Select(command => command!).ToArray();
        Check(commands.Select(command => command.Label).SequenceEqual(new[] { "重命名", "关闭", "在首页查看会话", "固定会话", "归档此会话", "导出为 Markdown…", "导出为 JSON…", "关闭其他标签" }),
            "tab menu preserves existing items");
        Check(commands[0] is { Glyph: "\uE8AC", Accelerator: "F2", Row: true, Enabled: true }, "rename row carries the real F2 hint");
        f.Page.EditMetadata("ses_target", parent: "ses_parent");
        Check(menu.Open()[0] is { Enabled: false, Description: "子会话暂不支持重命名" }, "opening re-evaluates child eligibility");
        f.Page.EditMetadata("ses_target", directory: " ");
        Check(menu.Open()[0] is { Enabled: false }, "missing accepted directory disables rename");
        f.Page.EditMetadata("ses_target");
        f.Page.NativePending = true;
        Check(menu.Open()[0] is { Enabled: false }, "native action and rename are mutually exclusive");
        f.Page.NativePending = false;
        Check(menu.Open()[0] is { Enabled: true }, "opening re-enables after pending action ends");
        var shown = 0;
        ContentDialog.Respond = dialog => { shown++; RenameInput(dialog); return Task.FromResult(ContentDialogResult.None); };
        FocusManager.Focused = new TextBox();
        Check(!f.Page.Item("ses_target").Press(VirtualKey.F2).Handled && shown == 0, "descendant/content F2 is not stolen");
        FocusManager.Focused = f.Page.Item("ses_target");
        Check(f.Page.Item("ses_target").Press(VirtualKey.F2).Handled && shown == 1, "focused session tab F2 opens shared rename dialog");
        commands[0].Invoke();
        Check(shown == 2 && f.Http.Writes == 0, "menu and F2 share cancellation/no transport");
        var removed = f.Page.Item("ses_target");
        f.Page.RemoveTarget("ses_target");
        Check(!removed.Press(VirtualKey.F2).Handled, "removed tab key handler is unwired");
        Check(f.Http.Gets == 0 && f.Http.Writes == 0, "cancelled dialog never previews or mutates");
        var unloaded = f.Page.AddTab("ses_unloaded");
        f.Page.ForgetMetadata("ses_unloaded");
        Check(unloaded.Open()[0] is { Enabled: false, Description: "会话元数据尚未加载，暂不可重命名" },
            "unloaded root metadata cleanly disables the tab command");
        await Task.CompletedTask;
    }
    private static async Task PinMenusAndLocalAction()
    {
        using var f = new Fixture();
        var menu = f.Page.AddTab("ses_target", active: true);
        Check(menu.Open().Single(command => command?.Label == "固定会话") is { Glyph: "\uE718", Enabled: true },
            "root tab exposes pin without server-action prerequisites");
        f.Page.NativePending = true;
        f.Page.Sending(true);
        using var held = await f.Gate.EnterAsync(f.Source.Identity, "ses_target");
        await f.Page.TogglePinSessionAsync("ses_target");
        Check(f.Page.IsSessionPinned("ses_target") && f.Http.Gets == 0 && f.Http.Writes == 0,
            "shared local pin completes even while server interaction gate and native/send actors are busy, without HTTP");
        Check(menu.Open().Single(command => command?.Label == "取消固定") is { Glyph: "\uE77A", Enabled: true }
            && f.Page.Item("ses_target").ToolTip!.Contains("已固定")
            && f.Page.Item("ses_target").ItemStatus!.Contains("已固定"), "tab menu/tooltip/status reflect persisted pin while status slot remains unchanged");
        await f.Page.TogglePinSessionAsync("ses_target");
        Check(!f.Page.IsSessionPinned("ses_target") && menu.Open().Any(command => command?.Label == "固定会话"),
            "same reusable API unpins and refreshes tab state");
        f.Page.AddArchivedTab("ses_target");
        await f.Page.TogglePinSessionAsync("ses_target");
        Check(f.Page.IsSessionPinned("ses_target") && f.Page.HasArchived("ses_target")
            && f.Page.Menu("ses_target").Open().Any(command => command?.Label == "取消固定"),
            "archived root can be pinned locally without unarchiving");
        f.Page.AddTab("ses_child", parent: "ses_target");
        Check(!f.Page.Menu("ses_child").Open().Any(command => command?.Label is "固定会话" or "取消固定"),
            "child tab does not offer pin");
        await f.Page.TogglePinSessionAsync("ses_child");
        await f.Page.TogglePinSessionAsync("ses_missing");
        Check(!f.Page.IsSessionPinned("ses_child") && !f.Page.IsSessionPinned("ses_missing")
            && f.Http.Gets == 0 && f.Http.Writes == 0, "unknown/child IDs cannot cause local pin or transport writes");
    }

    private static async Task ArchiveMenusAndActions()
    {
        using var f = new Fixture(home: true);
        var menu = f.Page.AddTab("ses_target", active: true);
        Check(menu.Open().Any(command => command?.Label == "归档此会话"), "active root tab offers archive");
        ContentDialog.Respond = dialog => Task.FromResult(ContentDialogResult.Primary);
        await f.Page.ArchiveFromTab("ses_target");
        Check(f.Http.Archived && !f.Page.HasTab("ses_target") && f.Page.HasArchived("ses_target"),
            "explicit confirmed tab archive closes target and moves to recoverable archive catalog");
        f.Page.AddArchivedTab("ses_target");
        Check(f.Page.Menu("ses_target").Open().Any(command => command?.Label == "取消归档"),
            "archived root menu switches to unarchive");
        await f.Page.UnarchiveFromTab("ses_target");
        Check(!f.Http.Archived && f.Page.HasTab("ses_target") && !f.Page.HasArchived("ses_target"),
            "confirmed unarchive retains tab and returns active root");
    }
    private static async Task AcceptedPublication()
    {
        foreach (var home in new[] { true, false })
        foreach (var active in new[] { true, false })
        {
            using var f = new Fixture(home);
            f.Page.AddTab("ses_other", active: !active);
            f.Page.AddTab("ses_target", active: active);
            var selected = f.Page.Selected;
            ConfirmRename();
            f.Page.FailCatalog = true;
            await f.Page.Rename("ses_target");
            Check(f.Http.Writes == 1 && f.Page.Title("ses_target") == "renamed" && f.Page.Header("ses_target") == "renamed",
                "accepted rename immediately updates metadata/header despite failed catalog read");
            Check(f.Page.Selected == selected && f.Page.Switches == 0, "active/background rename never selects or switches a tab");
            Check(f.Page.WindowTitle == (!home && active ? "renamed" : null), "only selected session tab publishes its new window title");
            Check(f.Page.Projections > 0 && f.Page.SavedTitleChanges == 1 && f.Page.HomeSuccesses == (home ? 1 : 0),
                "Home projection/saved title refreshed; success feedback only on visible Home");
            Check(home || f.Page.Messages.Any(message => message.Contains("会话列表暂未更新", StringComparison.Ordinal)),
                "metadata failure is visible outside Home");
            using var lease = await f.Gate.EnterAsync(f.Source.Identity, "ses_target");
            Check(lease.CanControlSession(), "accepted rename settles exact gate protection");
        }
    }
    private static async Task OwnershipFences()
    {
        foreach (var change in new[] { "title", "directory", "child", "removed", "page-aba", "revoked" })
        {
            using var f = new Fixture();
            f.Page.AddTab("ses_target", active: true);
            ContentDialog.Respond = dialog =>
            {
                RenameInput(dialog);
                switch (change)
                {
                    case "title": f.Page.EditMetadata("ses_target", title: "changed"); break;
                    case "directory": f.Page.EditMetadata("ses_target", directory: "/other"); break;
                    case "child": f.Page.EditMetadata("ses_target", parent: "ses_parent"); break;
                    case "removed": f.Page.RemoveTarget("ses_target"); break;
                    case "page-aba": f.Page.PageAba(); break;
                    case "revoked": f.Source.Revoke(); break;
                }
                return Task.FromResult(ContentDialogResult.Primary);
            };
            await f.Page.Rename("ses_target");
            Check(f.Http.Gets == 0 && f.Http.Writes == 0, "dialog return rejects stale root/page/tab: " + change);
        }
        foreach (var change in new[] { "removed", "title", "directory", "child", "archived", "page-aba" })
        {
            using var f = new Fixture();
            f.Page.AddTab("ses_target", active: true);
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var held = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Http.BeforeRead = count => { if (count != 2) return Task.CompletedTask; started.SetResult(true); return held.Task; };
            ConfirmRename();
            var pending = f.Page.Rename("ses_target");
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(f.Page.Menu("ses_target").Open()[0] is { Enabled: false }, "opening while rename is pending disables repeated invocation");
            switch (change)
            {
                case "removed": f.Page.RemoveTarget("ses_target"); break;
                case "title": f.Page.EditMetadata("ses_target", title: "changed"); break;
                case "directory": f.Page.EditMetadata("ses_target", directory: "/other"); break;
                case "child": f.Page.EditMetadata("ses_target", parent: "ses_parent"); break;
                case "archived": f.Page.ArchiveMetadata("ses_target"); break;
                case "page-aba": f.Page.PageAba(); break;
            }
            held.SetResult(true);
            await pending;
            Check(f.Http.Writes == 0, "latest accepted metadata/tab loses worker initiation authority before guarded write: " + change);
        }
    }
    private static async Task UnknownRecovery()
    {
        using var f = new Fixture();
        f.Page.AddTab("ses_other", active: true);
        f.Page.AddTab("ses_target");
        f.Http.Unknown = true;
        f.Page.FailCatalog = true;
        ConfirmRename();
        await f.Page.Rename("ses_target");
        Check(f.Http.Writes == 1 && f.Page.Reread is not null && f.Page.Messages.Any(message => message.Contains("不知道有没有改名", StringComparison.Ordinal)),
            "non-Home unknown result visibly offers read-only recovery");
        Check(!f.Page.Messages.Last().Contains("会话列表暂未更新", StringComparison.Ordinal),
            "secondary catalog failure never replaces retained recovery's visible reread action");
        using (var lease = await f.Gate.EnterAsync(f.Source.Identity, "ses_target"))
            Check(lease.GetSessionControlProtection() is { Kind: SessionControlKind.RenameRoot }, "unreadable lost reply retains exact rename protection");
        await f.Page.Rename("ses_target");
        Check(f.Http.Writes == 1, "fresh gesture cannot bypass unresolved gate or resend rename");
        f.Http.Unreadable = false;
        f.Page.FailCatalog = false;
        await f.Page.Reread!();
        Check(f.Http.Writes == 1 && f.Page.Reread is null && f.Page.Title("ses_target") == "renamed" && f.Page.Header("ses_target") == "renamed",
            "recovery while not on Home publishes observed accepted title with no replay");
        Check(f.Page.Selected == "ses_other" && f.Page.Switches == 0, "background recovery never switches to target");
        using var settled = await f.Gate.EnterAsync(f.Source.Identity, "ses_target");
        Check(settled.CanControlSession(), "matched read settles only the retained rename");
    }
    private static async Task RejectionAndDestructiveDefaults()
    {
        using (var f = new Fixture())
        {
            f.Page.AddTab("ses_target", active: true);
            ConfirmRename();
            f.Http.Reject = true;
            await f.Page.Rename("ses_target");
            Check(f.Http.Writes == 1 && f.Page.Title("ses_target") == "original"
                && f.Page.Messages.Any(message => message.Contains("拒绝", StringComparison.Ordinal)), "definite rejection visibly preserves the name outside Home");
        }
        using (var f = new Fixture(home: true))
        {
            f.Page.AddTab("ses_target");
            ContentDialog.Respond = dialog =>
            {
                Check(dialog.DefaultButton == ContentDialogButton.None && NativeUiAirspace.Active == 1,
                    "delete/archive retain no Enter-default and also own dialog airspace");
                return Task.FromResult(ContentDialogResult.None);
            };
            await f.Page.Destructive("ses_target", archive: false);
            await f.Page.Destructive("ses_target", archive: true);
            ConfirmRename();
            await f.Page.HomeRename("ses_target");
            Check(f.Http.Writes == 1 && f.Page.Title("ses_target") == "renamed" && f.Page.HomeSuccesses == 1,
                "existing guarded Home rename still works");
        }
    }
}
