using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;

static partial class Checks
{
    private static Task AutomationPresentation()
    {
        var now = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        var item = Automation(now) with { Name = "每日检查", Directory = "/project/fluent",
            Action = new() { Type = "code", Code = "return args.count", ArgsJson = "{\"count\":1}" } };
        Check(OpenCodeAutomationPresentation.Trigger(item.Trigger, "UTC") == "一次性时间 · in 10 minutes", "at and default tz");
        Check(OpenCodeAutomationPresentation.Trigger(new() { Type = "every", Every = "10 minutes", Tz = "Asia/Shanghai" })
            == "每隔 10 分钟 · Asia/Shanghai", "duration and non-default timezone");
        Check(OpenCodeAutomationPresentation.Trigger(new() { Type = "cron", Cron = "0 * * * *" }).Contains("Cron 表达式"), "cron label");
        Check(OpenCodeAutomationPresentation.Trigger(new() { Type = "event", Server = "browser", Event = "changed" })
            == "MCP 事件 · browser · changed", "event server and name");
        foreach (var (status, text) in new[] { ("active", "运行中"), ("paused", "已暂停"), ("done", "已完成"), ("running", "正在执行") })
            Check(OpenCodeAutomationPresentation.Status(status) == text, "status " + status);
        foreach (var outcome in new[] { "fired", "late", "skipped", "disabled", "failed", "expired" })
            Check(OpenCodeAutomationPresentation.Outcome(outcome) != outcome, "outcome translated " + outcome);
        Check(OpenCodeAutomationPresentation.Outcome(null) == "尚未运行" && OpenCodeAutomationPresentation.Time(null) == "—", "missing timestamps/outcomes");
        Check(OpenCodeAutomationPresentation.Time(now.AddMinutes(10), now, TimeZoneInfo.Utc) == "10 分钟后 · 2026-12-23 12:10:00", "future and wallclock");
        Check(OpenCodeAutomationPresentation.Time(now.AddHours(-2), now, TimeZoneInfo.Utc).StartsWith("2 小时前"), "past");
        Check(OpenCodeAutomationPresentation.Time(now.AddSeconds(15), now).StartsWith("即将") &&
            OpenCodeAutomationPresentation.Time(now.AddDays(-3), now).StartsWith("3 天前"), "seconds and days");
        var zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(8), "test", "test");
        Check(OpenCodeAutomationPresentation.Time(now, now, zone).EndsWith("2026-12-23 20:00:00"), "local conversion");
        Check(OpenCodeAutomationPresentation.Action(new() { Type = "prompt", Prompt = "review", TargetSubagent = "fixer", TargetModel = "openai/model" })
            == "提示词 · 子智能体 fixer · 模型 openai/model", "prompt targets");
        Check(OpenCodeAutomationPresentation.Action(new() { Type = "prompt", TargetSessionId = "ses_x" }).Contains("目标会话 ses_x"), "session target");
        Check(OpenCodeAutomationPresentation.Action(item.Action) == "Code Mode 脚本" &&
            OpenCodeAutomationPresentation.Action(new() { Type = "shell", Command = "pwd" }) == "Shell 命令", "code and shell labels");
        foreach (var query in new[] { "每日", "AUT_TEST", "/project", "in 10 minutes", "args.count", "ses_test", "CODE" })
            Check(OpenCodeAutomationPresentation.Matches(item, OpenCodeAutomationFilter.All, query), "search " + query);
        Check(!OpenCodeAutomationPresentation.Matches(item, OpenCodeAutomationFilter.All, "missing") &&
            OpenCodeAutomationPresentation.Matches(item, OpenCodeAutomationFilter.Active, "每日 fluent") &&
            !OpenCodeAutomationPresentation.Matches(item, OpenCodeAutomationFilter.Paused, "") &&
            OpenCodeAutomationPresentation.Matches(item with { Status = "paused" }, OpenCodeAutomationFilter.Paused, null) &&
            OpenCodeAutomationPresentation.Matches(item with { Status = "done" }, OpenCodeAutomationFilter.Done, null), "all filters / multi-token");
        Check(OpenCodeAutomationPresentation.Matches(item with { Action = new() { Type = "shell", Command = "git status" } }, OpenCodeAutomationFilter.All, "git"), "command search");
        Check(OpenCodeAutomationPresentation.Matches(item with { Action = new() { Type = "prompt", Prompt = "summarize changes", TargetSessionId = "ses_target" } },
            OpenCodeAutomationFilter.All, "summarize ses_target"), "prompt and target search");
        return Task.CompletedTask;
    }

    private static Task AutomationForms()
    {
        var form = new OpenCodeAutomationForm { Name = "  test  ", Directory = "/project", SessionId = "ses_test",
            TriggerType = "every", TriggerValue = "10 minutes", ActionType = "code", ActionText = "return args",
            ArgsJson = "{\"count\":1}", TimeZone = "Asia/Shanghai", Timeout = "10 minutes", Expires = "in 8 hours" };
        Check(OpenCodeAutomationPresentation.TryCreate(form, out var create, out var error) && error is null, "valid create");
        Check(create!.Name == "test" && create.Directory == "/project" && create.SessionId == "ses_test" &&
            create.Trigger.Every == "10 minutes" && create.Trigger.Tz == "Asia/Shanghai" && create.Action.ArgsJson == "{\"count\":1}", "create fields");
        Check(create.Timeout == "10 minutes" && create.Expires == "in 8 hours" && create.StateJson is null, "create optionals and no invented state");
        foreach (var invalid in new[]
        {
            form with { Name = " " }, form with { TriggerType = "unknown" }, form with { TriggerValue = "" },
            form with { TriggerValue = "0 minutes" }, form with { TriggerValue = "-10 seconds" },
            form with { TriggerType = "cron", TriggerValue = "99 0 * * *" }, form with { TriggerType = "cron", TriggerValue = "* * *" },
            form with { TriggerType = "at", TriggerValue = "not a time" }, form with { ActionText = " " },
            form with { ActionType = "bad" }, form with { ArgsJson = "{bad}" }, form with { Timeout = "invalid" },
            form with { Expires = "bad" }, form with { TriggerType = "event" },
            form with { ActionType = "prompt" }, form with { ActionType = "prompt", TargetSessionId = "ses_x", TargetSubagent = "fixer" },
            form with { ActionType = "prompt", TargetSessionId = "ses_x", TargetModel = "p/m" },
        })
            Check(!OpenCodeAutomationPresentation.TryCreate(invalid, out var rejected, out error) && rejected is null && !string.IsNullOrWhiteSpace(error),
                "invalid create has Chinese error");
        foreach (var valid in new[]
        {
            form with { TriggerType = "at", TriggerValue = "2026-12-24T12:00:00+08:00" },
            form with { TriggerType = "at", TriggerValue = "in 10 minutes" },
            form with { TriggerType = "cron", TriggerValue = "*/5 0-23 * JAN MON-FRI" },
            form with { TriggerValue = "1h 30m" }, form with { TriggerValue = "0.5 seconds" },
            form with { ActionType = "prompt", TargetSessionId = "ses_x", ArgsJson = "ignored" },
            form with { ActionType = "prompt", TargetSubagent = "fixer", TargetModel = "openai/model#variant" },
            form with { ActionType = "shell" },
        })
            Check(OpenCodeAutomationPresentation.TryCreate(valid, out _, out error), "valid variant " + valid.TriggerType + "/" + valid.ActionType);
        Check(OpenCodeAutomationPresentation.TryCreate(form with { Directory = "", SessionId = "", Timeout = "", Expires = "" }, out create, out _) &&
            create!.Directory is null && create.SessionId is null && create.Timeout is null && create.Expires is null, "empty optionals omitted");
        return Task.CompletedTask;
    }

    private static Task AutomationPatch()
    {
        var original = Automation() with { Trigger = new() { Type = "every", Every = "10 minutes" }, Timeout = "1 minute",
            Expires = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero), StateJson = "{\"count\":7}",
            Action = new() { Type = "code", Code = "return args", ArgsJson = "{\"count\":1}" } };
        var form = OpenCodeAutomationPresentation.FromInfo(original);
        Check(OpenCodeAutomationPresentation.TryUpdate(form, original, out var patch, out var error) && error is null, "unchanged edit");
        Check(JsonSerializer.Serialize(patch, OpenCodeJson.Options) == "{}", "minimal PATCH leaves effective timezone/history/state alone");
        Check(OpenCodeAutomationPresentation.TryUpdate(form with { Name = "new" }, original, out patch, out _) &&
            JsonSerializer.Serialize(patch, OpenCodeJson.Options) == "{\"name\":\"new\"}", "name-only PATCH");
        Check(OpenCodeAutomationPresentation.TryUpdate(form with { Directory = "/other", SessionId = "ses_other" }, original, out patch, out _) &&
            JsonSerializer.Serialize(patch, OpenCodeJson.Options) == "{}", "PATCH never sends directory/session");
        Check(OpenCodeAutomationPresentation.TryUpdate(form with { ArgsJson = "{ \"count\" : 1 }" }, original, out patch, out _) && patch!.Action is null, "semantic JSON equality");
        Check(OpenCodeAutomationPresentation.TryUpdate(form with { Timeout = "", Expires = "", ResetState = true }, original, out patch, out _) &&
            patch!.ClearTimeout && patch.ClearExpires && patch.ResetState && patch.Name is null && patch.Trigger is null && patch.Action is null, "clear/reset flags");
        using (var json = JsonDocument.Parse(JsonSerializer.Serialize(patch, OpenCodeJson.Options)))
            Check(json.RootElement.GetProperty("timeout").ValueKind == JsonValueKind.False &&
                json.RootElement.GetProperty("expires").ValueKind == JsonValueKind.False &&
                json.RootElement.GetProperty("state").ValueKind == JsonValueKind.Null &&
                json.RootElement.EnumerateObject().Count() == 3, "exact clears/reset wire values");
        Check(OpenCodeAutomationPresentation.TryUpdate(form with { TriggerValue = "20 minutes", TimeZone = "Asia/Shanghai",
            ActionText = "return 2", Timeout = "2 minutes", Expires = "in 8 hours" }, original, out patch, out _) &&
            patch!.Trigger?.Every == "20 minutes" && patch.Trigger.Tz == "Asia/Shanghai" && patch.Action?.Code == "return 2" &&
            patch.Timeout == "2 minutes" && patch.Expires == "in 8 hours" && patch.StateJson is null, "only changed fields");
        Check(OpenCodeAutomationPresentation.TryUpdate(form with { Expires = "2026-12-24T20:00:00+08:00" }, original, out patch, out _) &&
            patch!.Expires is null, "same UTC expires omitted");
        foreach (var invalid in new[] { form with { Name = "" }, form with { TriggerValue = "bad" }, form with { ActionText = "" }, form with { ArgsJson = "{" } })
            Check(!OpenCodeAutomationPresentation.TryUpdate(invalid, original, out patch, out error) && patch is null && error is not null, "invalid PATCH rejected");
        var eventItem = original with { Trigger = new() { Type = "event", Server = "browser", Event = "changed", ArgsJson = "{\"source\":1}" } };
        Check(OpenCodeAutomationPresentation.TryUpdate(OpenCodeAutomationPresentation.FromInfo(eventItem) with { Name = "event edited", TimeZone = "ignored" },
            eventItem, out patch, out _) && patch!.Trigger is null && patch.Name == "event edited", "event registration preserved on edit");
        return Task.CompletedTask;
    }

    private static Task AutomationUiGuards()
    {
        var repo = Environment.GetEnvironmentVariable("FC_AUTOMATIONS_REPO") ?? throw new Exception("FC_AUTOMATIONS_REPO required");
        string Read(string file) => File.ReadAllText(Path.Combine(repo, "src/FluentCode", file));
        var editor = Read("Pages/OpenCode/OpenCodeAutomationEditorDialog.cs");
        var page = Read("Pages/OpenCodePage.AutomationsTab.cs");
        var tabs = Read("Pages/OpenCodePage.Tabs.cs");
        var right = Read("Pages/OpenCodePage.RightPanelMetadata.cs");
        var xaml = Read("Pages/OpenCodePage.xaml");
        Check(editor.Contains("ThemeResources.CreateDialog(root)") && !editor.Contains("new ContentDialog") &&
            page.Contains("ThemeResources.CreateDialog(root)") && !page.Contains("new ContentDialog"), "all automation dialogs use live theme helper");
        Check(editor.Contains("NativeUiAirspace.Begin(root.Content)") && page.Contains("NativeUiAirspace.Begin(root.Content)"), "modal airspace held synchronously");
        Check(page.Contains("var dispatcher = DispatcherQueue;") && page.Contains("=> dispatcher.TryEnqueue") &&
            !page.Contains("XamlRoot.Content") && !right.Contains("XamlRoot.Content"), "worker callbacks use captured UI dispatcher");
        Check(page.Contains("_automationTimer.Interval = TimeSpan.FromSeconds(15)") && page.Contains("_automationTimer.Stop()") &&
            page.Contains("_hostWindowVisible") && page.Contains("IsAutomationsTabSelected && AutomationsTabHost.Visibility == Visibility.Visible"), "visible-only timer");
        Check(xaml.Contains("FluentCodeAutomationsTabHost") && xaml.Contains("FluentCodeSettingsTabHost") &&
            xaml.IndexOf("RightPanelAutomationsSlot", StringComparison.Ordinal) < xaml.IndexOf("RightPanelDirectorySlot", StringComparison.Ordinal), "hosts and sidebar position");
        Check(page.Contains("SettingsTabHost.Visibility = IsSettingsTabSelected") && page.Contains("AutomationsTabHost.Visibility = IsAutomationsTabSelected") &&
            page.Contains("HomePageHost.Visibility = Visibility.Collapsed") && page.Contains("SessionLayoutRoot.Visibility = Visibility.Collapsed"), "exclusive utility surfaces");
        Check(tabs.Contains("SyncAutomationsSurface(underlying)") && tabs.Contains("KeepAutomationsSelected(target)") &&
            tabs.Contains("CloseAutomationsTab();") && page.Contains("return ReferenceEquals(SessionTabs.SelectedItem, under)"), "singleton returns without binding reset");
        Check(page.Contains("OpenCodeInteractionGate.Shared.EnterAsync") && page.Contains("source.TryExecute") &&
            page.Contains("lease.BeginMutation") && page.Contains("NotificationInteractionStatus.OutcomeUnknown"), "fail-closed mutation admission");
        Check(page.Contains("var scope = \"automation-\"") && page.Contains("using var sessionLease") &&
            page.Contains("sessionLease.CanSubmitComposer()"), "dedicated result namespace preserves real form results while session lease arbitrates");
        Check(Read("Pages/OpenCodePage.Motion.cs").Contains("_utilityHomeVisibility = state") &&
            page.Contains("if (!shown && wasShown) RefreshRightPanelMetadata()"), "covered layout changes and sidebar are restored without rebind");
        Check(page.Contains("UpdateAutomationAsync(item.Id, request!, ct)") && !page.Contains("DeleteAutomationAsync(item.Id, ct); await"), "edit is PATCH, not recreate");
        Check(right.Contains("ListAutomationsAsync(sessionId: owner.SessionId") && right.Contains("_rightAutomationsFlight == owner") &&
            right.Contains("IsCurrentInsightsBinding(owner)") && right.Contains("CanRefreshRightAutomations()"), "session list single-flight and full binding fence");
        Check(Read("Pages/OpenCodePage.Power.cs").Contains("UpdateAutomationVisibility()") && Read("Pages/OpenCodePage.Motion.cs").Contains("IsAutomationsTabSelected"), "power/motion integration");
        Check(!Read("Pages/OpenCode/OpenCodeAutomationsView.cs").Contains("Colors.") &&
            Read("Pages/OpenCode/OpenCodeAutomationsView.cs").Contains("{ThemeResource "), "theme-native workbench");
        foreach (var code in new[] { 400, 403, 404 })
            Check(OpenCodeAutomationPresentation.Failure(new OpenCodeApiException(code, null, "private-server-body", "private-message")).Contains("HTTP " + code) &&
                !OpenCodeAutomationPresentation.Failure(new OpenCodeApiException(code, null, "private-server-body", "private-message")).Contains("private"), "sanitized HTTP " + code);
        Check(OpenCodeAutomationPresentation.Failure(new OpenCodeTransportException("private")).Contains("OutcomeUnknown"), "transport uncertainty");
        return Task.CompletedTask;
    }
}
