using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;

internal static partial class Program
{
    /// <summary>opencode: links opened through Windows: what each kind asks for, the one waiting link, and the wiring.</summary>
    private static void SessionLinkWindows()
    {
        // ---- routing: only a session link yields a session; the rest only a kind
        static string Routed(string? link)
        {
            var (kind, session) = OpenCodeSessionLink.Route(link);
            return OpenCodeSessionLink.DiagnosticCode(kind) + (session is null ? "" : " " + session);
        }
        var head = "opencode://session/";
        foreach (var (link, expected) in new (string?, string)[]
        {
            (head + SesA, "protocol-session " + SesA),
            ("OPENCODE://SESSION/" + SesB + "?message=msg_1#x", "protocol-session " + SesB),
            (head + "ses_ABC", "protocol-session ses_ABC"),
            ("opencode://project/abc", "protocol-foreign"), ("opencode://", "protocol-foreign"), ("opencode:x", "protocol-foreign"),
            ("opencode://sessions/" + SesA, "protocol-foreign"), ("opencode://auth/callback?code=secret", "protocol-foreign"),
            (head, "protocol-invalid"), (head + SesA + "/", "protocol-invalid"), (head + SesA + "/x", "protocol-invalid"),
            ("opencode://user@session/" + SesA, "protocol-invalid"), ("opencode://session:80/" + SesA, "protocol-invalid"),
            (head + "ses_%41", "protocol-invalid"), (head + SesA + " ", "protocol-invalid"), (head + "SES_abc", "protocol-invalid"),
            (head + SesA + "?" + new string('a', OpenCodeSessionLink.MaxLink), "protocol-invalid"),
            ("https://example.com/" + SesA, "protocol-invalid"), ("fluentcode://session/" + SesA, "protocol-invalid"),
            (SesA, "protocol-invalid"), ("", "protocol-invalid"), (null, "protocol-invalid"),
        })
            Check(Routed(link) == expected, "a link from Windows: " + (link is { Length: > 60 } ? link[..60] + "…" : link ?? "(none)") + " -> " + expected + ", got " + Routed(link));
        Check(OpenCodeSessionLink.Notice(OpenCodeSessionLinkKind.Session) is null
            && OpenCodeSessionLink.Notice(OpenCodeSessionLinkKind.Foreign) == "这个 opencode 链接不是会话链接，没有可打开的内容。"
            && OpenCodeSessionLink.Notice(OpenCodeSessionLinkKind.Invalid) == "这个会话链接无法识别。",
            "a link that opens nothing gets one short sentence; neither repeats the link");

        // ---- one link waits for the connection
        var server = new SessionTitleServer { Connection = null };
        var host = server.Host();
        Check(host.TakeHeld() is null, "nothing waits at first");
        host.Hold(SesA);
        Check(host.TakeHeld() is null && host.TakeHeld() is null, "without a connection the link waits");
        host.Hold(SesB);
        var first = new object();
        server.Connection = first;
        Check(host.TakeHeld() == SesB && host.TakeHeld() is null, "a newer link takes the older one's place; with the first connection it opens, once");
        host.Hold(SesA);
        Check(host.TakeHeld() == SesA, "with the connection ready a link opens at once");
        host.Hold(SesA);
        server.Connection = null;
        Check(host.TakeHeld() is null, "the connection is away: the link waits");
        server.Connection = first;
        Check(host.TakeHeld() == SesA, "the same connection is back: the link opens");
        host.Hold(SesB);
        server.Connection = new object();
        Check(host.TakeHeld() is null && host.TakeHeld() is null, "a link that came for one connection is not opened on another, and does not wait further");
        Check(server.Asked.Count == 0 && server.Opened.Count == 0, "waiting asks the server nothing and opens nothing by itself");

        // ---- production wiring (source checks; the app is not started here)
        var repo = Environment.GetEnvironmentVariable("FC_SPLASH_REPO")!;
        string Src(string relative) => File.ReadAllText(Path.Combine(repo, "src/FluentCode", relative));
        var app = Src("App.Activation.cs");
        Check(app.Contains("if (activation.Kind == ExtendedActivationKind.Protocol) { RouteLinkActivation(activation); return; }")
            && app.IndexOf("ExtendedActivationKind.Protocol) { RouteLinkActivation", StringComparison.Ordinal) < app.IndexOf("if (activation.Kind != ExtendedActivationKind.AppNotification)", StringComparison.Ordinal)
            && Regex.IsMatch(app, @"if \(registered \|\| activation\.Kind == ExtendedActivationKind\.Protocol\)\s+RouteActivation\(activation, coldStart: true, startHidden: startHidden\);"),
            "a link is routed before every other kind, on a cold start also when notifications are unavailable");
        var route = app[app.IndexOf("private void RouteLinkActivation(", StringComparison.Ordinal)..app.IndexOf("private void RouteNotificationActivation(", StringComparison.Ordinal)];
        Check(route.Contains("link = OpenCodeSessionLink.Route((activation.Data as Windows.ApplicationModel.Activation.IProtocolActivatedEventArgs)?.Uri?.OriginalString);")
            && Regex.Matches(app, @"\.Uri\b|OriginalString|AbsoluteUri").Count == 2
            && route.Contains("RecordDiagnostic(OpenCodeSessionLink.DiagnosticCode(link.Kind));") && Regex.Matches(route, @"RecordDiagnostic\(").Count == 1
            && route.Contains("PostToApp(() => { ShowMainWindow(); (_window as MainWindow)?.OpenLinkFromWindows(link.Kind, link.SessionId); });")
            && !Regex.IsMatch(app, @"private\s+(readonly\s+)?(System\.)?(Uri|string)\??\s+_"),
            "the link goes straight into the reader and is kept nowhere; the diagnostics get its kind; the window gets a kind and an id");
        Check(!route.Contains("Process") && !route.Contains("Launcher") && !route.Contains("Registry") && !app.Contains("Registry"),
            "opening a link starts no program and reads or writes no registry");
        var window = Src("MainWindow.SessionLinks.cs");
        Check(window.Contains("if (kind != OpenCodeSessionLinkKind.Session || sessionId is null)") && window.Contains("ShowShellNotice(InfoBarSeverity.Informational, \"未打开链接\", OpenCodeSessionLink.Notice(kind) ?? string.Empty);")
            && window.Contains("_heldSessionLink = sessionId;\n        EnsureOpenCodePage();\n        DeliverHeldSessionLink();".Replace("\n", window.Contains("\r\n") ? "\r\n" : "\n"))
            && window.Contains("page.RevealSessionSurface();") && window.Contains("page.OpenSessionLinkFromWindows(sessionId);")
            && Regex.Matches(window, @"_heldSessionLink = ").Count == 2 && !window.Contains("List<") && !window.Contains("Queue<"),
            "the window holds one link until the OpenCode page is loaded; a link that is not a session's shows a notice and opens nothing");
        Check(Regex.Matches(Src("MainWindow.OpenCode.cs"), @"\bDeliverHeldSessionLink\(\);").Count == 1, "the window hands the link over when the page has loaded");
        var page = Src("Pages/OpenCodePage.SessionLinks.cs");
        var held = page[page.IndexOf("internal void OpenSessionLinkFromWindows(", StringComparison.Ordinal)..page.IndexOf("private async Task OpenSessionLinkAsync(", StringComparison.Ordinal)];
        Check(held.Contains("if (!OpenCodeSessionLink.IsId(sessionId)) return;") && held.Contains("_sessionLinks?.Hold(sessionId);")
            && held.Contains("if (_sessionLinks?.TakeHeld() is not { } sessionId) return;")
            && held.Contains("CancelSavedTabSelection(); // Like a notification's session, the link outranks the saved selection.")
            && held.Contains("_ = OpenSessionLinkAsync(sessionId);") && Regex.Matches(page, @"\bOpenSessionLinkAsync\(").Count == 3,
            "a link from Windows opens through the function the chips use, ahead of the saved tab selection");
        var main = Src("Pages/OpenCodePage.xaml.cs");
        var drain = main[main.IndexOf("private async Task TryDrainNavigationQueueAsync()", StringComparison.Ordinal)..];
        Check(Regex.Matches(main, @"\bOpenHeldSessionLink\(\);").Count == 1 && drain[..drain.IndexOf("if (!_pageActive", StringComparison.Ordinal)].Contains("OpenHeldSessionLink();"),
            "a waiting link is looked at wherever a waiting notification is: when the page becomes active and when its connection is ready");

        // ---- the package
        var manifest = File.ReadAllText(Path.Combine(repo, "packaging/FluentCode.Package/Package.appxmanifest"));
        Check(Regex.Matches(manifest, "<uap:Protocol ").Count == 1 && manifest.Contains("<uap:Extension Category=\"windows.protocol\">")
            && manifest.Contains("<uap:Protocol Name=\"opencode\">") && manifest.Contains("<uap:DisplayName>OpenCode 会话链接</uap:DisplayName>")
            && Regex.Matches(manifest, "Capability ").Count == 1 && manifest.Contains("<rescap:Capability Name=\"runFullTrust\" />")
            && !manifest.Contains("windows.appExecutionAlias") && !manifest.Contains("fluentcode:"),
            "the package registers the opencode scheme alone, with no new capability and no other way to be started");
    }
}
