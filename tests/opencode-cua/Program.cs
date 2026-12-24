using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Services.OpenCode;
using FluentCode.Services.OpenCode.ComputerUse;

internal static class Program
{
    private static int _assertions;
    internal const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aZQAAAABJRU5ErkJggg==";

    private static async Task Main(string[] args)
    {
        await WireAsync();
        EventFeed();
        await NativeProtocolAsync(args[0]);
        Grants(args[1]);
        SidebarPresentation();
        await StagingAsync(args[1]);
        await ConsentAsync(args[1]);
        await ForegroundProtectionAsync(args[1]);
        await DisplayProtectionAsync(args[1]);
        await PeersAsync(args[1]);
        await TransientPeerAsync(args[1]);
        await AttachPacingAsync();
        SourceGuards(args[0]);
        Console.WriteLine($"PASS opencode-cua: {_assertions} assertions; no desktop input, no external server, no second SSE.");
    }

    private static async Task AttachPacingAsync()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var pacer = new OpenCodePeerAttachPacer();
        pacer.Select("active");
        var first = pacer.WaitAsync("background-1", ct.Token);
        var second = pacer.WaitAsync("background-2", ct.Token);
        Check(!first.IsCompleted && !second.IsCompleted && pacer.WaitAsync("active", ct.Token).IsCompletedSuccessfully,
            "active attach starts before queued background attaches");
        await first;
        Check(!second.IsCompleted, "background starts are spaced, not a synchronous burst");
        await second;
        Check(first.IsCompletedSuccessfully && second.IsCompletedSuccessfully, "all background tabs eventually attach");
        var promote = pacer.WaitAsync("promoted", ct.Token);
        pacer.Select("promoted");
        await promote;
        Check(promote.IsCompletedSuccessfully, "selection promotes a waiting background tab immediately");
        using var canceled = new CancellationTokenSource();
        var closed = pacer.WaitAsync("closed", canceled.Token);
        canceled.Cancel();
        try { await closed; throw new InvalidOperationException("closed attach was not cancelled"); }
        catch (OperationCanceledException) { Check(true, "closed/source-revoked delayed attach cancels without starting"); }
    }

    internal static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("FAIL: " + name);
        _assertions++;
    }

    private static async Task RefusesAsync(Func<Task> operation, string name)
    {
        try { await operation(); }
        catch (Exception ex) when (ex is OpenCodeCuaRefusal or InvalidDataException or JsonException or DecoderFallbackException or EndOfStreamException)
        { Check(true, name); return; }
        throw new InvalidOperationException("FAIL did not refuse: " + name);
    }

    private static void Refuses(Action operation, string name)
        => RefusesAsync(() => { operation(); return Task.CompletedTask; }, name).GetAwaiter().GetResult();

    private static OpenCodeClient Client(HttpClient http)
        => new(http, new OpenCodeClientOptions { BaseUrl = "http://localhost:4096/prefix/", Secret = "test-cua-token",
            AuthenticationMode = OpenCodeAuthenticationMode.Bearer, Timeout = TimeSpan.FromSeconds(2) }, transportSafetyConfirmed: true);

    private static async Task WaitAsync(Func<bool> predicate, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try { while (!predicate()) await Task.Delay(10, timeout.Token); }
        catch (OperationCanceledException) { throw new InvalidOperationException($"Timed out waiting at Program.cs:{line}; assertions={_assertions}."); }
    }

    private static async Task WireAsync()
    {
        var feed = new OpenCodeCuaEventFeed();
        var handler = new CuaHandler(feed);
        using var http = new HttpClient(handler);
        using var client = Client(http);
        var rpc = new OpenCodeCuaRpc(client, "/workspace with spaces");
        var attached = await rpc.AttachAsync("ses_wire", default);
        Check(attached.Binding.SessionId == "ses_wire" && Guid.TryParse(attached.Binding.ConnectionId, out _), "server-issued binding");
        Check(attached.AcceptedMethods.SequenceEqual(OpenCodeCuaNativeProtocol.Methods), "25 accepted methods");
        await rpc.HeartbeatAsync(attached.Binding, default);
        var id = Guid.NewGuid().ToString();
        handler.Commands[id] = new("getCapabilities", JsonSerializer.SerializeToElement(new { }));
        var pulled = await rpc.PullAsync(attached.Binding, id, default);
        Check(pulled.Method == "getCapabilities" && pulled.Parameters.EnumerateObject().Count() == 0, "pull method/params");
        await rpc.RespondAsync(attached.Binding, id, new JsonObject { ["example"] = true }, null, default);
        var response = handler.Responses[id];
        Check(OpenCodeCuaJson.HasFields(response, "connectionID", "sessionID", "commandID", "ok", "result") && response.GetProperty("ok").GetBoolean(), "success respond");
        await rpc.RespondAsync(attached.Binding, id, null, "denied", default);
        Check(OpenCodeCuaJson.HasFields(handler.Responses[id], "connectionID", "sessionID", "commandID", "ok", "error")
            && !handler.Responses[id].GetProperty("ok").GetBoolean(), "failure respond");
        await rpc.DetachAsync(attached.Binding, "closed", default);
        var requests = handler.Requests.ToArray();
        Check(requests.Length == 6, "exactly one RPC per method invocation");
        Check(OpenCodeCuaJson.HasFields(requests[0].Input, "protocolVersion", "sessionID", "directory", "clientName"), "attach exact fields");
        Check(requests[0].Input.GetProperty("protocolVersion").GetInt32() == 1, "v1 protocol");
        Check(OpenCodeCuaJson.HasFields(requests[1].Input, "connectionID", "sessionID"), "heartbeat exact fields");
        Check(OpenCodeCuaJson.HasFields(requests[2].Input, "connectionID", "sessionID", "commandID"), "pull exact fields");
        Check(OpenCodeCuaJson.HasFields(requests[5].Input, "connectionID", "sessionID", "reason"), "detach exact fields");
        foreach (var request in requests)
        {
            Check(request.Uri.AbsolutePath.StartsWith("/prefix/api/rpc/opencode.qol.cua/", StringComparison.Ordinal), "RPC route preserves prefix");
            Check(Uri.UnescapeDataString(request.Uri.Query).Contains("location[directory]=/workspace with spaces", StringComparison.Ordinal), "exact directory routing");
            Check(request.Auth == "Bearer test-cua-token", "existing authenticated transport");
        }
        Check(handler.UnexpectedEventConnections == 0, "no extra SSE connection");
        handler.LegacyAttach = true;
        await rpc.AttachAsync("ses_wire", default, "same-client", attached.Binding.ConnectionId);
        var fallback = handler.Requests.ToArray()[6..];
        Check(fallback.Length == 2
            && fallback[0].Input.GetProperty("clientInstanceID").GetString() == "same-client"
            && fallback[0].Input.GetProperty("replaceConnectionID").GetString() == attached.Binding.ConnectionId,
            "v1 reconnect sends both optional fields and retries exactly once on legacy invalid_input");
        Check(OpenCodeCuaJson.HasFields(fallback[1].Input, "protocolVersion", "sessionID", "directory", "clientName"),
            "legacy retry omits both optional fields");
    }

    private static void EventFeed()
    {
        var initiallyConnected = new OpenCodeCuaEventFeed();
        initiallyConnected.SetConnected(true);
        Check(initiallyConnected.Generation == 1, "connection state retained before peers subscribe");
        var feed = new OpenCodeCuaEventFeed();
        var controls = new List<OpenCodeCuaControl>();
        var generations = new List<long>();
        feed.Control += (_, signal) => controls.Add(signal);
        feed.ConnectionChanged += generations.Add;
        var binding = new OpenCodeCuaBinding(Guid.NewGuid().ToString(), "ses_feed");
        var handler = new CuaHandler(feed);
        handler.Signal(binding, "command", Guid.NewGuid().ToString());
        Check(controls.Count == 0, "disconnected controls ignored");
        feed.SetConnected(true);
        feed.SetConnected(true);
        Check(generations.SequenceEqual([1L]), "duplicate connected does not create a new SSE epoch");
        foreach (var type in new[] { "command", "cancel", "detached" })
            handler.Signal(binding, type, type == "detached" ? null : Guid.NewGuid().ToString());
        Check(controls.Count == 3 && controls.Select(control => control.Kind).SequenceEqual(
            [OpenCodeCuaControlKind.Command, OpenCodeCuaControlKind.Cancel, OpenCodeCuaControlKind.Detached]), "all exact control variants");
        handler.Signal(binding, "command", "not-a-uuid");
        handler.Signal(binding, "detached", Guid.NewGuid().ToString());
        feed.Publish(new("rpc.experimental.browser.control", JsonSerializer.SerializeToElement(new { type = "detached" }), DateTimeOffset.UtcNow));
        Check(controls.Count == 3, "malformed and non-CUA events ignored");
        feed.SetConnected(false);
        feed.SetConnected(true);
        Check(feed.Generation == 3 && generations.SequenceEqual([1L, 2L, 3L]), "SSE reconnect creates new epoch");
    }

    private static async Task NativeProtocolAsync(string repo)
    {
        Check(OpenCodeCuaNativeProtocol.Methods.Count == 25 && OpenCodeCuaNativeProtocol.Methods.Distinct().Count() == 25, "complete operation set");
        using var wire = new MemoryStream();
        await OpenCodeCuaNativeProtocol.WriteFrameAsync(wire, OpenCodeCuaNativeProtocol.Hello("hash"), default);
        Check(wire.ToArray()[0] == '{' && wire.ToArray()[^1] == '\n', "UTF-8 no BOM JSONL");
        wire.Position = 0;
        var hello = await new OpenCodeCuaNativeProtocol.FrameReader(wire).ReadAsync(8192, default);
        Check(OpenCodeCuaJson.HasFields(hello, "type", "protocol", "runtimeKey", "config"), "hello exact fields");
        Check(hello.GetProperty("config").GetProperty("maxResponseBytes").GetInt32() == 8 * 1024 * 1024, "bounded screenshot-capable response budget");
        var schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(repo, "tools/cua-runtime/dist/win-x64/protocol.schema.json")));
        var native = schema.RootElement.GetProperty("oneOf").EnumerateArray().ToDictionary(
            entry => entry.GetProperty("properties").GetProperty("method").GetProperty("const").GetString()!, StringComparer.Ordinal);
        foreach (var method in OpenCodeCuaNativeProtocol.Methods.Append("releaseHeldInputs")) Check(native.ContainsKey(method), "pinned native operation " + method);
        foreach (var text in new[] { "{}\n{}\n", "{\"value\":\"中文\"}\n" })
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text));
            var reader = new OpenCodeCuaNativeProtocol.FrameReader(stream);
            Check((await reader.ReadAsync(100, default)).ValueKind == JsonValueKind.Object, "buffered JSONL frame");
            if (text == "{}\n{}\n") Check((await reader.ReadAsync(100, default)).ValueKind == JsonValueKind.Object, "preserve next buffered frame");
        }
        foreach (var text in new[] { "{\"x\":1,\"x\":2}\n", "\uFEFF{}\n", "{}\r\n", "{}" })
            await RefusesAsync(async () => await new OpenCodeCuaNativeProtocol.FrameReader(new MemoryStream(Encoding.UTF8.GetBytes(text))).ReadAsync(100, default), "strict frame " + text.Length);
        await RefusesAsync(async () => await new OpenCodeCuaNativeProtocol.FrameReader(new MemoryStream([0x7b, 0x22, 0xff, 0x22, 0x3a, 0x30, 0x7d, 0x0a])).ReadAsync(100, default), "strict malformed UTF-8");
        await RefusesAsync(async () => await new OpenCodeCuaNativeProtocol.FrameReader(new MemoryStream(Encoding.UTF8.GetBytes("{\"long\":1}\n"))).ReadAsync(8, default), "bounded frame admission");

        foreach (var method in new[] { "activate", "show", "launchApp", "pressKey", "sendKeyEvent", "typeText", "paste", "scroll" })
        {
            Refuses(() => OpenCodeCuaNativeProtocol.CheckPolicy(Command(method, new { useSystemInput = false }), false), "local system-only denial " + method);
            OpenCodeCuaNativeProtocol.CheckPolicy(Command(method, new { useSystemInput = false }), true);
            Check(true, "explicit system setting allows " + method);
        }
        foreach (var method in new[] { "mouseMove", "toggleMouse", "click", "drag" })
        {
            Refuses(() => OpenCodeCuaNativeProtocol.CheckPolicy(Command(method, new { useSystemInput = true }), false), "local system flag denial " + method);
            OpenCodeCuaNativeProtocol.CheckPolicy(Command(method, new { useSystemInput = false }), false);
            Check(true, "background route allowed " + method);
        }
        OpenCodeCuaNativeProtocol.CheckPolicy(Command("activate", new { appHandle = "app" }), true);
        Check(true, "explicit system setting allowed");
        foreach (var action in new[] { "Window.SetWindowVisualState", "Window.Close", "Transform.Move", "Transform.Resize", "Dock.SetDockPosition", "wInDoW.Close" })
        {
            var command = Command("performAction", new { action });
            Refuses(() => OpenCodeCuaNativeProtocol.CheckPolicy(command, false), "background window action denied " + action);
            OpenCodeCuaNativeProtocol.CheckPolicy(command, true);
            Check(true, "explicit system setting allows window action " + action);
        }
        foreach (var action in new[] { "SelectionItem.Select", "ExpandCollapse.Expand", "Invoke.Invoke", "Toggle.Toggle",
            "Value.SetValue", "RangeValue.SetValue", "Scroll.Scroll", "ScrollItem.ScrollIntoView" })
        {
            OpenCodeCuaNativeProtocol.CheckPolicy(Command("performAction", new { action }), false);
            Check(true, "background element action allowed " + action);
        }
        foreach (var method in new[] { "findApps", "paste", "drag", "getState" })
        {
            var parameters = OpenCodeCuaNativeProtocol.NativeParameters(Command(method, method switch
            {
                "findApps" => new { query = (string?)null },
                "paste" => (object)new { appHandle = "app", text = "text" },
                "drag" => new { appHandle = "app", windowId = "win", fromX = 0, fromY = 0, toX = 1, toY = 1 },
                _ => new { appHandle = "app", maxElements = 9000, maxDepth = 100 },
            }));
            foreach (var required in native[method].GetProperty("properties").GetProperty("params").GetProperty("required").EnumerateArray())
                Check(parameters.ContainsKey(required.GetString()!), "host completes native required " + method + "/" + required.GetString());
            if (method == "getState") Check(parameters["maxElements"]!.GetValue<int>() == 2000 && parameters["maxDepth"]!.GetValue<int>() == 30, "traversal clamp");
        }
        var capabilities = OpenCodeCuaNativeProtocol.Normalize("getCapabilities",
            JsonSerializer.SerializeToElement(new { permissions = new { accessibility = true, screenRecording = true }, sessionLocked = (bool?)null }),
            false, OpenCodeCuaNativeProtocol.Methods);
        Check(capabilities["platform"]!.GetValue<string>() == "windows" && capabilities["browser"]!.GetValue<bool>() == false, "public capabilities platform/browser");
        Check(!capabilities["appLevelAccessibility"]!.GetValue<bool>() && !capabilities["systemInput"]!.GetValue<bool>()
            && capabilities["keyboard"]!.AsArray()[0]!.GetValue<string>() == "window", "honest Windows keyboard/local policy capabilities");
        Check(capabilities.AsObject().Count == 9 && capabilities["sessionLocked"] is null, "capability exact nullable shape");
        var discovery = OpenCodeCuaNativeProtocol.Normalize("listApps", JsonSerializer.SerializeToElement(new[] {
            new { id = "selector", identity = (string?)null, name = "App", isRunning = false, pid = 12 } }), false, []);
        Check(discovery[0]!["displayName"]!.GetValue<string>() == "App" && !discovery[0]!.AsObject().ContainsKey("pid"), "native discovery public fields");
        var selected = OpenCodeCuaNativeProtocol.Normalize("getApp", FakeCuaRuntime.Selected, false, []);
        Check(selected.AsObject().Count == 3 && !selected.AsObject().ContainsKey("authorization"), "native authorization/icon not exposed");
        var activation = OpenCodeCuaNativeProtocol.Normalize("activate", JsonSerializer.SerializeToElement(new { dispatched = true, foregroundChanged = true, windowId = "internal" }), true, []);
        Check(activation.AsObject().Count == 2 && !activation.AsObject().ContainsKey("windowId"), "activate strips native window");
        var screenshot = Screenshot();
        var png = OpenCodeCuaNativeProtocol.Normalize("screenshot", screenshot, false, []);
        Check(png["coordinateSpace"]!.GetValue<string>() == "screenshot-pixels", "screenshot coordinate normalization");
        Check(png["data"]!.GetValue<string>() == Png && png["pixelWidth"]!.GetValue<int>() == 1, "preserve encoded pixels/dimensions");
        var oversized = JsonNode.Parse(screenshot.GetRawText())!.AsObject();
        oversized["data"] = new string('A', OpenCodeCuaNativeProtocol.MaxEncodedPng + 1);
        Refuses(() => OpenCodeCuaNativeProtocol.Normalize("screenshot", JsonSerializer.SerializeToElement(oversized), false, []), "encoded screenshot >5 MiB fails closed");
        foreach (var field in new[] { "mimeType", "data", "coordinateSpace" })
        {
            var invalid = JsonNode.Parse(screenshot.GetRawText())!.AsObject();
            invalid[field] = "invalid";
            Refuses(() => OpenCodeCuaNativeProtocol.Normalize("screenshot", JsonSerializer.SerializeToElement(invalid), false, []), "PNG validation " + field);
        }
        Refuses(() => OpenCodeCuaNativeProtocol.Normalize("listActions", JsonSerializer.SerializeToElement(new[] { new string('x', 512 * 1024) }), false, []), "non-image JSON ceiling");
        AllResultShapes();
        Coordinates(png);
        schema.Dispose();
    }

    private static OpenCodeCuaCommand Command(string method, object parameters) => new(method, JsonSerializer.SerializeToElement(parameters));
    private static JsonElement Screenshot() => JsonSerializer.SerializeToElement(new {
        mimeType = "image/png", data = Png, pixelWidth = 1, pixelHeight = 1, windowId = "win",
        bounds = new { x = 10, y = 20, width = 100, height = 100 }, coordinateSpace = "window-pixels" });

    private static void AllResultShapes()
    {
        var windows = new[] { new { windowId = "win", appName = "App", title = "Title",
            bounds = new { x = 0, y = 0, width = 100, height = 100 }, isOnScreen = true, onCurrentSpace = (bool?)null } };
        foreach (var method in OpenCodeCuaNativeProtocol.Methods)
        {
            object raw = method switch
            {
                "getCapabilities" => new { permissions = new { accessibility = true, screenRecording = true }, sessionLocked = false },
                "listApps" or "findApps" => new[] { new { id = "selector", identity = (string?)null, displayName = "App", isRunning = true, pid = 1 } },
                "getApp" => FakeCuaRuntime.Selected,
                "listWindows" => windows,
                "getState" => new { appHandle = "app", windowId = (string?)null, focusedWindowId = (string?)null,
                    snapshotId = "snapshot", tree = "tree", windows, truncated = false, hasUnreadableElements = true },
                "listActions" => new[] { "Invoke" },
                "getActionSchema" => new { type = "object", properties = new { argument = new { type = "string" } },
                    required = Array.Empty<string>(), additionalProperties = false },
                "show" => new { dispatched = true, windowId = (string?)null, foregroundChanged = (bool?)null },
                "mouseMove" => new { dispatched = true, hoverRoute = "window-message", systemPointerMoved = false },
                "screenshot" => Screenshot(),
                _ => new { dispatched = true, foregroundChanged = (bool?)null, nativePrivate = "strip-me" },
            };
            var result = OpenCodeCuaNativeProtocol.Normalize(method, JsonSerializer.SerializeToElement(raw), false, OpenCodeCuaNativeProtocol.Methods);
            Check(result is not null && (result is JsonArray || !result.AsObject().ContainsKey("nativePrivate")), "all 25 result projections " + method);
        }
    }

    private static void Coordinates(JsonNode screenshot)
    {
        var coordinates = new OpenCodeCuaCoordinates();
        JsonObject Point(bool relative = false) => new() { ["appHandle"] = "app", ["windowId"] = "win",
            ["x"] = relative ? 500 : 0, ["y"] = relative ? 999 : 0, ["relative"] = relative };
        Refuses(() => coordinates.Prepare(Point()), "coordinate observation required");
        coordinates.Observe("screenshot", "app", "win", screenshot);
        var point = Point(true);
        coordinates.Prepare(point);
        Check(!point.ContainsKey("relative") && point["x"]!.GetValue<double>() == 50 && point["y"]!.GetValue<double>() == 99, "relative thousandths conversion");
        var absolute = Point();
        coordinates.Prepare(absolute);
        Check(absolute["x"]!.GetValue<double>() == 0, "absolute screenshot pixel conversion");
        var outside = Point(); outside["x"] = 1;
        Refuses(() => coordinates.Prepare(outside), "coordinate outside screenshot");
        coordinates.InvalidateScreenshot("app", "win");
        Refuses(() => coordinates.Prepare(Point()), "failed recapture invalidates absolute mapping");
        Refuses(() => coordinates.Observe("screenshot", "app", "other", screenshot), "screenshot binding mismatch");
    }

    private static void Grants(string output)
    {
        var store = new OpenCodeCuaAppGrantStore(Path.Combine(output, "grants"));
        var app = new OpenCodeCuaAppIdentity("Name", "Vendor.App", @"C:\Apps\App.exe");
        var session = new OpenCodeCuaSessionGrants();
        Check(!store.Allows(app) && !session.Allows(app), "no implicit app consent");
        session.Allow(app);
        Check(session.Allows(app with { DisplayName = "renamed" }) && store.Remembered().Count == 0, "session grant memory-only");
        Check(!session.Allows(app with { Aumid = "vendor.app" }), "AUMID case-sensitive");
        Check(!session.Allows(app with { Aumid = "Other.App" }), "shared executable never merges distinct AUMIDs");
        session.Allow(app with { DisplayName = "renamed" });
        var snapshot = session.Snapshot();
        session.Clear();
        Check(!session.Allows(app), "session grant clears on detach");
        Check(snapshot.SequenceEqual([app]) && session.Snapshot().Count == 0, "session grant snapshot is deduplicated and survives clearing");
        store.Remember(app);
        Check(new OpenCodeCuaAppGrantStore(Path.Combine(output, "grants")).Allows(app), "remembered grant persists atomically");
        var pathApp = new OpenCodeCuaAppIdentity("Path App", null, @"C:\Apps\Only.exe");
        store.Remember(pathApp);
        Check(store.Allows(pathApp with { ExecutablePath = @"c:\apps\ONLY.exe", DisplayName = "other name" }), "executablePath case-insensitive; name ignored");
        Check(!store.Allows(pathApp with { ExecutablePath = @"C:\Apps\Different.exe" }), "displayName never authorizes");
        store.Revoke(app);
        Check(store.Remembered().Count == 1 && !store.Allows(app), "individual revoke");
        store.RevokeAll();
        Check(store.Remembered().Count == 0, "all revoke");
        File.WriteAllText(Path.Combine(output, "grants/cua-app-grants.json"), "bad json");
        store.RevokeAll();
        Check(store.Remembered().Count == 0, "explicit revoke-all repairs corrupt grants");
        Check(!new OpenCodeCuaAppIdentity("unsafe", null, "relative.exe").IsValid, "non-absolute path does not authorize");
        Check(Directory.GetFiles(Path.Combine(output, "grants"), "*.tmp").Length == 0, "atomic temp removed");
    }

    private static void SidebarPresentation()
    {
        var active = new OpenCodeCuaAppIdentity("记事本", "Vendor.Notepad", @"C:\Apps\Host.exe");
        var sameHost = new OpenCodeCuaAppIdentity("其他应用", "Vendor.Other", active.ExecutablePath);
        var sessionOnly = new OpenCodeCuaAppIdentity("画图", null, @"C:\Apps\Paint.exe");
        var rememberedOnly = new OpenCodeCuaAppIdentity("计算器", "Vendor.Calc", null);
        OpenCodeCuaAppIdentity[] remembered = [active with { DisplayName = "旧名称" }, rememberedOnly, rememberedOnly];
        var runningStatus = new OpenCodeCuaPeerStatus(true, active.DisplayName, true,
            [sessionOnly, sessionOnly with { ExecutablePath = @"c:\apps\PAINT.exe" }],
            [active, active with { DisplayName = "另一个名称" }, sameHost]);
        var running = OpenCodeCuaStatusPresentation.BuildSidebarState(true, true, false, false, runningStatus, remembered, sessionWorking: true);
        Check(OpenCodeCuaStatusPresentation.ShowInSidebar(running, showAll: false)
            && OpenCodeCuaStatusPresentation.ShowInSidebar(running, showAll: true), "running CUA is visible in both filters");
        Check(OpenCodeCuaStatusPresentation.SidebarBadge(running) == "操控中"
            && OpenCodeCuaStatusPresentation.SidebarStatusLine(running) == "正在操作「记事本」…", "running CUA badge and detail");
        Check(running.Apps.SequenceEqual([
            new(active, true, true), new(sameHost, false, false), new(sessionOnly, false, false),
        ]), "sidebar shows only apps touched by this session (marking remembered scope) and excludes untouched global grants");

        // Between consecutive CUA commands during the same working turn, keep the sidebar steady so it never flashes.
        var betweenCommands = OpenCodeCuaStatusPresentation.BuildSidebarState(true, true, false, false,
            runningStatus with { Running = false }, remembered, sessionWorking: true);
        Check(OpenCodeCuaStatusPresentation.SidebarWorking(betweenCommands)
            && OpenCodeCuaStatusPresentation.ShowInSidebar(betweenCommands, showAll: false)
            && OpenCodeCuaStatusPresentation.SidebarBadge(betweenCommands) == "操控中"
            && OpenCodeCuaStatusPresentation.SidebarStatusLine(betweenCommands) == "正在操作「记事本」…"
            && betweenCommands.Apps[0].IsActiveTarget,
            "working session with active CUA grant stays steady between commands without flashing");

        var idle = OpenCodeCuaStatusPresentation.BuildSidebarState(true, true, false, true,
            runningStatus with { Running = false }, remembered, sessionWorking: false);
        Check(idle.StopBusy && !OpenCodeCuaStatusPresentation.ShowInSidebar(idle, showAll: false)
            && OpenCodeCuaStatusPresentation.ShowInSidebar(idle, showAll: true)
            && idle.Apps.All(app => !app.IsActiveTarget), "granted idle is visible only in all filter and has no active target");
        Check(OpenCodeCuaStatusPresentation.SidebarBadge(idle) == "已授权 3"
            && OpenCodeCuaStatusPresentation.SidebarStatusLine(idle) == "已授权「记事本」（当前空闲）", "granted CUA lists only session-touched authorization count");
        var legacy = OpenCodeCuaStatusPresentation.BuildSidebarState(true, true, false, false, new(false, HasGrant: true), []);
        Check(OpenCodeCuaStatusPresentation.SidebarBadge(legacy) == "已授权"
            && OpenCodeCuaStatusPresentation.SidebarStatusLine(legacy) == "已授权「目标应用」（当前空闲）", "grant without a snapshot keeps the idle label");

        var stopped = OpenCodeCuaStatusPresentation.BuildSidebarState(false, false, true, false, null, remembered);
        Check(!OpenCodeCuaStatusPresentation.ShowInSidebar(stopped, showAll: false)
            && OpenCodeCuaStatusPresentation.ShowInSidebar(stopped, showAll: true)
            && OpenCodeCuaStatusPresentation.SidebarBadge(stopped) == "已急停"
            && OpenCodeCuaStatusPresentation.SidebarStatusLine(stopped) == "已急停（重开标签可恢复）"
            && stopped.Apps.Count == 0, "emergency stop is visible only in all filter and never lists untouched remembered grants");

        var standby = OpenCodeCuaStatusPresentation.BuildSidebarState(true, true, false, false, new(), remembered);
        Check(!OpenCodeCuaStatusPresentation.ShowInSidebar(standby, showAll: false)
            && OpenCodeCuaStatusPresentation.ShowInSidebar(standby, showAll: true)
            && standby.Apps.Count == 0
            && OpenCodeCuaStatusPresentation.SidebarBadge(standby) == "待命"
            && OpenCodeCuaStatusPresentation.SidebarStatusLine(standby) == "已就绪 · 等待应用授权", "standby peer ignores untouched global grants and only appears in all filter");
        var unattached = OpenCodeCuaStatusPresentation.BuildSidebarState(true, false, false, false, null, remembered);
        Check(!OpenCodeCuaStatusPresentation.ShowInSidebar(unattached, showAll: false)
            && !OpenCodeCuaStatusPresentation.ShowInSidebar(unattached, showAll: true)
            && unattached.Apps.Count == 0
            && OpenCodeCuaStatusPresentation.SidebarBadge(unattached) == "未连接", "untouched remembered grants alone never show an unattached CUA section");
        var empty = OpenCodeCuaStatusPresentation.BuildSidebarState(true, false, false, false, null, []);
        Check(!OpenCodeCuaStatusPresentation.ShowInSidebar(empty, showAll: true)
            && OpenCodeCuaStatusPresentation.SidebarBadge(empty) == "未连接", "no section without peer or grants");
        var disabled = OpenCodeCuaStatusPresentation.BuildSidebarState(false, false, false, false, null, remembered);
        Check(disabled.Apps.Count == 0 && !OpenCodeCuaStatusPresentation.ShowInSidebar(disabled, showAll: true)
            && !OpenCodeCuaStatusPresentation.ShowInSidebar(null, showAll: true), "disabled CUA and absent tab hide the section");
    }

    private static async Task StagingAsync(string output)
    {
        var bundle = Path.Combine(output, "bundle");
        var root = Path.Combine(output, "stage-root");
        Directory.CreateDirectory(Path.Combine(bundle, "sub"));
        var files = new[] { "dsh-cua-windows.exe", "sub/dependency.dll" };
        foreach (var file in files) File.WriteAllText(Path.Combine(bundle, file), "fixture " + file);
        var manifest = new { schemaVersion = 1, helperExe = "dsh-cua-windows.exe", runtimeId = "win-x64",
            files = files.Select(file => new { path = file, sha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(bundle, file)))),
                bytes = new FileInfo(Path.Combine(bundle, file)).Length }).ToArray() };
        var manifestPath = Path.Combine(bundle, "cua-runtime-manifest.json");
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest));
        var staging = new OpenCodeCuaRuntimeStaging(bundle, root);
        var staged = await staging.StageAsync(default);
        Check(staged.Directory == Path.Combine(root, "CuaRuntime", Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(manifestPath)))), "content-addressed writable data staging");
        Check(staged.Executable != Path.Combine(bundle, files[0]) && File.ReadAllText(staged.Executable) == "fixture " + files[0], "do not launch read-only bundle");
        Check((await staging.StageAsync(default)) == staged, "verified reuse");
        File.WriteAllText(Path.Combine(bundle, files[1]), "tamper");
        await RefusesAsync(async () => await staging.StageAsync(default), "tampered shipped dependency fails before reuse");
        File.WriteAllText(Path.Combine(bundle, files[1]), "fixture " + files[1]);
        File.WriteAllText(Path.Combine(staged.Directory, files[1]), "tamper");
        await RefusesAsync(async () => await staging.StageAsync(default), "tampered staged dependency fails before launch");
    }

    private static async Task ConsentAsync(string output)
    {
        var store = new OpenCodeCuaAppGrantStore(Path.Combine(output, "consent"));
        var fake = new FakeCuaRuntime();
        var calls = 0;
        var statuses = new List<OpenCodeCuaPeerStatus>();
        var session = new OpenCodeCuaSession("ses_consent", OpenCodeCuaNativeProtocol.Methods, store,
            (_, _, _) => { calls++; return Task.FromResult(OpenCodeCuaGrantDecision.AllowSession); }, false,
            _ => Task.FromResult<IOpenCodeCuaNativeRuntime>(fake), statuses.Add, OpenCodeCuaForegroundGuard.None);
        await RefusesAsync(async () => await session.ExecuteAsync(Command("activate", new { appHandle = "handle" }), default), "local denial before helper");
        Check(fake.Calls.Count == 0, "policy rejection never touches helper");
        await RefusesAsync(async () => await session.ExecuteAsync(Command("click", new { appHandle = "handle" }), default), "unknown handle denied before helper");
        var selected = await session.ExecuteAsync(Command("getApp", new { selector = "selector" }), default);
        Check(calls == 1 && selected["appHandle"]!.GetValue<string>() == "handle" && store.Remembered().Count == 0, "consent before public handle; session-only");
        Check(statuses[^2] is { Running: true, HasGrant: false, ActiveApps.Count: 0, SessionGrants.Count: 0 }
            && statuses[^1] is { Running: false, HasGrant: true, ActiveApps.Count: 1, SessionGrants.Count: 1 },
            "app snapshots publish only after local consent");
        await session.ExecuteAsync(Command("getApp", new { selector = "selector" }), default);
        Check(calls == 1, "active session grant suppresses repeated consent");
        await session.ResetAsync(clearGrants: true);
        Check(fake.Released == 1 && fake.Disposed == 1, "reset invokes release and clean dispose");
        Check(statuses[^1] is { Running: false, HasGrant: false, ActiveApps.Count: 0, SessionGrants.Count: 0 },
            "detach clears app snapshots");
        await RefusesAsync(async () => await session.ExecuteAsync(Command("click", new { appHandle = "handle" }), default), "old handles invalid after reconnect");
        await session.ExecuteAsync(Command("getApp", new { selector = "selector" }), default);
        Check(calls == 2, "reconnect clears session grants");
        await session.ResetAsync(clearGrants: true);
        foreach (var handler in new Func<string, OpenCodeCuaAppIdentity, CancellationToken, Task<OpenCodeCuaGrantDecision>>?[]
        {
            null, (_, _, _) => Task.FromResult(OpenCodeCuaGrantDecision.Deny),
            (_, _, _) => throw new InvalidOperationException("no UI"),
            (_, _, _) => Task.FromCanceled<OpenCodeCuaGrantDecision>(new CancellationToken(canceled: true)),
        })
        {
            var denied = new OpenCodeCuaSession("ses_denied", OpenCodeCuaNativeProtocol.Methods, store, handler, false,
                _ => Task.FromResult<IOpenCodeCuaNativeRuntime>(new FakeCuaRuntime()), _ => { }, OpenCodeCuaForegroundGuard.None);
            await RefusesAsync(async () => await denied.ExecuteAsync(Command("getApp", new { selector = "selector" }), default), "no handler/deny/failed UI fail closed");
            await RefusesAsync(async () => await denied.ExecuteAsync(Command("click", new { appHandle = "handle" }), default), "denied helper handle not admitted");
            await denied.ResetAsync(clearGrants: true);
        }
    }

    private static async Task ForegroundProtectionAsync(string output)
    {
        Check(OpenCodeCuaForegroundGuard.IdleMilliseconds(1200, 1080) == 120
            && OpenCodeCuaForegroundGuard.IdleMilliseconds(3, uint.MaxValue - 4) == 8,
            "idle clock counts elapsed milliseconds across the 32-bit tick wrap");

        var trace = new List<string>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var guard = new RecordingForegroundGuard(trace);
        var store = new OpenCodeCuaAppGrantStore(Path.Combine(output, "foreground"));
        var app = OpenCodeCuaAppIdentity.ReadNative(FakeCuaRuntime.Selected);
        store.Remember(app);
        var fail = false;
        var block = false;
        async Task<JsonElement> Execute(string method, CancellationToken ct)
        {
            trace.Add("runtime:" + method);
            if (fail) throw new IOException("inert runtime failure");
            if (block)
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            return method switch
            {
                "getApp" => FakeCuaRuntime.Selected,
                "getState" => JsonSerializer.SerializeToElement(new { appHandle = "handle", windowId = "win",
                    snapshotId = "snap", tree = "", windows = Array.Empty<object>(), truncated = false }),
                "screenshot" => Screenshot(),
                "listWindows" => JsonSerializer.SerializeToElement(Array.Empty<object>()),
                _ => JsonSerializer.SerializeToElement(new { dispatched = true }),
            };
        }

        OpenCodeCuaSession Session(bool allowSystemInput) => new("ses_foreground", OpenCodeCuaNativeProtocol.Methods,
            store, null, allowSystemInput, _ => Task.FromResult<IOpenCodeCuaNativeRuntime>(new ForegroundFixtureRuntime(Execute)),
            _ => { }, guard);
        OpenCodeCuaCommand Operation(string method) => Command(method,
            new { appHandle = "handle", windowId = "win", action = "SelectionItem.Select" });
        async Task SelectAsync(OpenCodeCuaSession session)
        {
            trace.Clear();
            await session.ExecuteAsync(Command("getApp", new { selector = "selector" }), default);
            Check(trace.SequenceEqual(["runtime:getApp"]), "selection runs without the foreground guard");
        }
        bool WasProtected(string method) => trace.SequenceEqual(["protect:" + method, "runtime:" + method, "release"]);

        var session = Session(allowSystemInput: false);
        await SelectAsync(session);
        foreach (var method in new[] { "setValue", "invoke", "click", "performAction", "selectText", "toggleMouse", "drag" })
        {
            trace.Clear();
            await session.ExecuteAsync(Operation(method), default);
            Check(WasProtected(method), "foreground lease brackets native background " + method);
        }
        foreach (var method in new[] { "getState", "screenshot", "listWindows" })
        {
            trace.Clear();
            await session.ExecuteAsync(Operation(method), default);
            Check(trace.SequenceEqual(["runtime:" + method]), "foreground guard skipped for " + method);
        }
        trace.Clear();
        fail = true;
        try
        {
            await session.ExecuteAsync(Operation("invoke"), default);
            throw new InvalidOperationException("fixture runtime did not fail");
        }
        catch (IOException) { Check(WasProtected("invoke"), "runtime failure releases foreground lease"); }
        fail = false;

        trace.Clear();
        block = true;
        using var cancel = new CancellationTokenSource();
        var pending = session.ExecuteAsync(Operation("setValue"), cancel.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancel.Cancel();
        try
        {
            await pending;
            throw new InvalidOperationException("fixture runtime did not cancel");
        }
        catch (OperationCanceledException) { Check(WasProtected("setValue"), "runtime cancellation releases foreground lease"); }
        block = false;

        trace.Clear();
        guard.OnProtect = () => store.Revoke(app);
        await RefusesAsync(() => session.ExecuteAsync(Operation("invoke"), default), "consent revoked during foreground wait");
        Check(trace.SequenceEqual(["protect:invoke", "release"]), "refusal releases foreground lease without dispatch");
        await session.ResetAsync(clearGrants: true);

        store.Remember(app);
        var optIn = Session(allowSystemInput: true);
        await SelectAsync(optIn);
        trace.Clear();
        await optIn.ExecuteAsync(Operation("invoke"), default);
        Check(trace.SequenceEqual(["runtime:invoke"]), "foreground guard skipped with explicit system input opt-in");
        await optIn.ResetAsync(clearGrants: true);
    }

    private sealed class RecordingForegroundGuard(List<string> trace) : IOpenCodeCuaForegroundGuard
    {
        internal Action? OnProtect;

        public Task<IDisposable> ProtectAsync(string method, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            trace.Add("protect:" + method);
            OnProtect?.Invoke();
            return Task.FromResult<IDisposable>(new Lease(trace));
        }

        private sealed class Lease(List<string> trace) : IDisposable
        {
            public void Dispose() => trace.Add("release");
        }
    }

    private sealed class ForegroundFixtureRuntime(Func<string, CancellationToken, Task<JsonElement>> execute) : IOpenCodeCuaNativeRuntime
    {
        public Task<JsonElement> ExecuteAsync(string method, JsonObject parameters, CancellationToken ct) => execute(method, ct);
        public Task ReleaseHeldInputsAsync(CancellationToken ct) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static async Task DisplayProtectionAsync(string output)
    {
        using var fixture = new DisplayFixture(output, "display-lifecycle");
        var guard = fixture.Guard;
        guard.Update(false, true);
        guard.Update(true, false);
        Check(fixture.CreateCalls == 0 && fixture.Timers.Count == 0, "disabled or never-active CUA does not hold the display");
        guard.Update(true, true);
        guard.Update(true, true);
        var first = fixture.Requests.Single();
        Check(fixture.CreateCalls == 1 && first.Sets == 1 && first.Disposes == 0, "active CUA acquires one idempotent display hold");
        guard.Update(true, false);
        guard.Update(true, false);
        var stale = fixture.Timers.Single();
        Check(stale.Delay == TimeSpan.FromSeconds(60) && stale.Delay == OpenCodeCuaDisplayGuard.DefaultCooldown
            && first.Clears == 0 && first.Disposes == 0, "one 60s cooldown holds the display through idle updates");
        guard.Update(true, true);
        Check(stale.Disposes == 1 && fixture.CreateCalls == 1 && first.Clears == 0, "activity cancels cooldown without releasing or reacquiring");
        stale.Fire();
        Check(first.Clears == 0, "cancelled callback cannot release an active display hold");
        guard.Update(true, false);
        var expires = fixture.Timers[^1];
        stale.Fire();
        Check(first.Clears == 0 && expires.Disposes == 0, "stale callback cannot release a newer cooldown");
        fixture.Trace.Clear();
        expires.Fire();
        expires.Fire();
        Check(first.Clears == 1 && first.Disposes == 1 && expires.Disposes == 1 && fixture.Resets == 1
            && fixture.Trace.SequenceEqual(["clear", "dispose", "reset"]), "cooldown clears and closes before resetting display idle exactly once");
        var lifecycleLog = await fixture.ReadLogAsync();
        Check(lifecycleLog.Contains("source=Cua message=HoldAcquired", StringComparison.Ordinal)
            && lifecycleLog.Contains("source=Cua message=HoldReleased reason=idle", StringComparison.Ordinal), "CUA display acquisition and idle release are logged");

        guard.Update(true, true);
        var second = fixture.Requests[^1];
        expires.Fire();
        Check(second.Clears == 0, "expired generation cannot release a reacquired display hold");
        guard.Update(true, false);
        var disabledTimer = fixture.Timers[^1];
        guard.Update(false, false);
        disabledTimer.Fire();
        Check(second.Clears == 1 && second.Disposes == 1 && disabledTimer.Disposes == 1 && fixture.Resets == 1,
            "disabling cancels cooldown and releases immediately without an idle reset");
        Check((await fixture.ReadLogAsync()).Contains("HoldReleased reason=disabled", StringComparison.Ordinal), "disabled display release is logged");

        guard.Update(true, true);
        guard.Update(true, true, immediateRelease: true);
        var third = fixture.Requests[^1];
        Check(third.Clears == 0, "another active CUA root keeps the display awake during emergency stop");
        var timerCount = fixture.Timers.Count;
        guard.Update(true, false, immediateRelease: true);
        guard.Update(true, false, immediateRelease: true);
        Check(third.Clears == 1 && third.Disposes == 1 && fixture.Resets == 2 && fixture.Timers.Count == timerCount,
            "emergency stop releases immediately without a cooldown, with one clean idle reset");

        guard.Update(true, true);
        var fourth = fixture.Requests[^1];
        guard.Update(true, false);
        var disposedTimer = fixture.Timers[^1];
        guard.Dispose();
        guard.Dispose();
        disposedTimer.Fire();
        guard.Update(true, true);
        Check(fourth.Clears == 1 && fourth.Disposes == 1 && disposedTimer.Disposes == 1 && fixture.CreateCalls == 4
            && fixture.Resets == 2, "dispose cancels cooldown, releases once and permanently ignores updates");
        Check((await fixture.ReadLogAsync()).Contains("HoldReleased reason=disposed", StringComparison.Ordinal), "disposed display release is logged");

        using var failures = new DisplayFixture(output, "display-failures");
        failures.CreateError = 5;
        failures.Guard.Update(true, true);
        failures.Guard.Update(true, true);
        Check(failures.Requests.Count == 0 && await failures.CountLogAsync("message=PowerCreateRequestFailed") == 1,
            "create failure logs once per streak with no request leak");
        failures.CreateError = null;
        failures.SetError = 6;
        failures.Guard.Update(true, true);
        failures.Guard.Update(true, true);
        Check(failures.Requests.All(request => request.Sets == 1 && request.Disposes == 1 && request.Clears == 0)
            && await failures.CountLogAsync("message=PowerSetRequestFailed") == 1, "set failure closes each failed request and deduplicates errors");
        failures.SetError = null;
        failures.ClearError = 7;
        failures.ResetError = 8;
        for (var i = 0; i < 2; i++)
        {
            failures.Guard.Update(true, true);
            failures.Guard.Update(true, false);
            failures.Timers[^1].Fire();
        }
        Check(failures.Requests.All(request => request.Disposes == 1) && failures.Resets == 2
            && await failures.CountLogAsync("message=PowerClearRequestFailed") == 1
            && await failures.CountLogAsync("message=ResetIdleFailed") == 1, "clear/reset failures log once per streak and still close every hold");

        failures.ClearError = failures.ResetError = null;
        failures.Guard.Update(true, true);
        failures.Guard.Update(true, false);
        failures.Timers[^1].Fire();
        failures.CreateError = 5;
        failures.Guard.Update(true, true);
        Check(await failures.CountLogAsync("message=PowerCreateRequestFailed") == 2, "successful create rearms create-error logging");
        failures.CreateError = null;
        failures.SetError = 6;
        failures.Guard.Update(true, true);
        Check(await failures.CountLogAsync("message=PowerSetRequestFailed") == 2, "successful set rearms set-error logging");
        failures.SetError = null;
        failures.ClearError = 7;
        failures.ResetError = 8;
        failures.Guard.Update(true, true);
        failures.Guard.Update(true, false, immediateRelease: true);
        Check(await failures.CountLogAsync("message=PowerClearRequestFailed") == 2
            && await failures.CountLogAsync("message=ResetIdleFailed") == 2
            && failures.Requests.All(request => request.Disposes == 1), "successful clear/reset rearms errors without leaking failed requests");
    }

    private sealed class DisplayFixture : IDisposable
    {
        internal readonly OpenCodeCuaDisplayGuard Guard;
        internal readonly List<DisplayRequest> Requests = [];
        internal readonly List<DisplayTimer> Timers = [];
        internal readonly List<string> Trace = [];
        internal int CreateCalls, Resets;
        internal int? CreateError, SetError, ClearError, ResetError;
        private readonly OpenCodeRuntimeLog _log = new();
        private readonly string _path;

        internal DisplayFixture(string output, string name)
        {
            _path = Path.Combine(output, name + ".log");
            _log.Configure(() => _path);
            Guard = new(Create, Reset, Schedule, OpenCodeCuaDisplayGuard.DefaultCooldown, _log);
        }

        private (IDisplayPowerRequest? Request, int? Error) Create()
        {
            CreateCalls++;
            if (CreateError is { } error) return (null, error);
            var request = new DisplayRequest(Trace, SetError, ClearError);
            Requests.Add(request);
            return (request, null);
        }

        private int? Reset()
        {
            Trace.Add("reset");
            Resets++;
            return ResetError;
        }

        private IDisposable Schedule(TimeSpan delay, Action callback)
        {
            var timer = new DisplayTimer(delay, callback);
            Timers.Add(timer);
            return timer;
        }

        internal async Task<string> ReadLogAsync()
        {
            await _log.FlushAsync(TimeSpan.FromSeconds(5));
            return File.ReadAllText(_path);
        }

        internal async Task<int> CountLogAsync(string text)
            => (await ReadLogAsync()).Split('\n').Count(line => line.Contains(text, StringComparison.Ordinal));

        public void Dispose() => Guard.Dispose();
    }

    private sealed class DisplayRequest(List<string> trace, int? setError, int? clearError) : IDisplayPowerRequest
    {
        internal int Sets, Clears, Disposes;
        public int? SetDisplayRequired() { Sets++; return setError; }
        public int? ClearDisplayRequired() { trace.Add("clear"); Clears++; return clearError; }
        public void Dispose() { trace.Add("dispose"); Disposes++; }
    }

    private sealed class DisplayTimer(TimeSpan delay, Action callback) : IDisposable
    {
        internal TimeSpan Delay { get; } = delay;
        internal int Disposes;
        internal void Fire() => callback(); // Simulate an already queued callback even after cancellation.
        public void Dispose() => Disposes++;
    }

    private static async Task PeersAsync(string output)
    {
        var feed = new OpenCodeCuaEventFeed();
        feed.SetConnected(true);
        var handler = new CuaHandler(feed);
        using var http = new HttpClient(handler);
        using var client = Client(http);
        var store = new OpenCodeCuaAppGrantStore(Path.Combine(output, "peers"));
        var runtimes = new System.Collections.Concurrent.ConcurrentBag<FakeCuaRuntime>();
        var consentCalls = 0;
        var manager = new OpenCodeCuaPeerManager(client, feed, store,
            (_, _, _) => { Interlocked.Increment(ref consentCalls); return Task.FromResult(OpenCodeCuaGrantDecision.AllowSession); },
            _ => { var runtime = new FakeCuaRuntime(); runtimes.Add(runtime); return Task.FromResult<IOpenCodeCuaNativeRuntime>(runtime); }, default,
            foregroundGuard: OpenCodeCuaForegroundGuard.None);
        manager.SyncTabs([new("ses_child", "/child", "ses_parent")], true, false);
        Check(manager.GetPeer("ses_child") is null && handler.Attaches.Count == 0, "viewing child never attaches CUA");
        manager.SyncTabs([new("ses_root", "/root", null)], false, false);
        Check(handler.Attaches.Count == 0, "disabled setting never attaches");
        var early = Guid.NewGuid().ToString();
        handler.Commands[early] = Command("getCapabilities", new { });
        handler.EarlyCommand = early;
        manager.SyncTabs([new("ses_root", "/root", null)], true, false);
        await WaitAsync(() => handler.Responses.ContainsKey(early));
        handler.EarlyCommand = null;
        Check(handler.Attaches["ses_root"] == 1, "SSE subscribe before attach preserves early command wake");
        var peer = manager.GetPeer("ses_root")!;
        var binding = handler.Bindings["ses_root"];
        var fake = runtimes.Single();
        var wrong = Guid.NewGuid().ToString();
        handler.Signal(binding with { ConnectionId = Guid.NewGuid().ToString() }, "command", wrong);
        handler.Signal(binding with { SessionId = "ses_wrong" }, "command", wrong);
        handler.Signal(binding, "command", early);
        var app = handler.Submit("ses_root", "getApp", new { selector = "selector" });
        await WaitAsync(() => handler.Responses.ContainsKey(app));
        Check(fake.Calls["getCapabilities"] == 1 && handler.Requests.Count(request => request.Uri.Segments[^1] == "pull") == 2, "binding filters and commandID dedup before pull");
        Check(consentCalls == 1 && peer.Status.HasGrant, "current root has grant status");
        await WaitAsync(() => !peer.Status.Running);
        Check(!OpenCodeCuaStatusPresentation.DesktopControlActive(peer.Status) && OpenCodeCuaStatusPresentation.ShowBar(peer.Status)
            && OpenCodeCuaStatusPresentation.Message(peer.Status).Contains("当前空闲", StringComparison.Ordinal),
            "HasGrant idle shows calm bar without active tab indicator");
        fake.BlockMethod = "invoke";
        var blocked = handler.Submit("ses_root", "invoke", new { appHandle = "handle", snapshotId = "snap", elementId = "el" });
        await WaitAsync(() => fake.Calls.ContainsKey("invoke"));
        Check(peer.Status.Running, "active command status");
        Check(OpenCodeCuaStatusPresentation.DesktopControlActive(peer.Status)
            && OpenCodeCuaStatusPresentation.Message(peer.Status).StartsWith("正在操作", StringComparison.Ordinal),
            "actual Running command activates tab and active bar");
        handler.Signal(binding, "cancel", blocked);
        await WaitAsync(() => fake.Released == 1 && fake.Disposed == 1);
        Check(fake.Cancelled == 1 && !handler.Responses.ContainsKey(blocked), "cancel stops native and releases held input, no replay/success");
        Check(!OpenCodeCuaStatusPresentation.DesktopControlActive(peer.Status) && !OpenCodeCuaStatusPresentation.ShowBar(peer.Status),
            "cancel clears active tab and bar immediately after native release");
        Check(peer.Status is { ActiveApps.Count: 0, SessionGrants.Count: 1 }, "cancel drops active handles but retains session consent");
        var stale = handler.Submit("ses_root", "invoke", new { appHandle = "handle", snapshotId = "snap", elementId = "el" });
        await WaitAsync(() => handler.Responses.ContainsKey(stale));
        Check(!handler.Responses[stale].GetProperty("ok").GetBoolean(), "cancel invalidates opaque handles");
        var reselect = handler.Submit("ses_root", "getApp", new { selector = "selector" });
        await WaitAsync(() => handler.Responses.ContainsKey(reselect));
        handler.Signal(binding, "detached");
        await WaitAsync(() => runtimes.Sum(runtime => runtime.Released) == 2 && !peer.Status.HasGrant);
        Check(runtimes.Sum(runtime => runtime.Disposed) == 2, "detached releases native and clears grants");
        feed.SetConnected(false);
        feed.SetConnected(true);
        await WaitAsync(() => handler.Attaches["ses_root"] == 2);
        var attachInputs = handler.Requests.Where(request => request.Uri.Segments[^1] == "attach").Select(request => request.Input).ToArray();
        var clientId = attachInputs[0].GetProperty("clientInstanceID").GetString();
        Check(clientId is { Length: > 0 and <= 128 } && attachInputs[1].GetProperty("clientInstanceID").GetString() == clientId
            && attachInputs[1].GetProperty("replaceConnectionID").GetString() == binding.ConnectionId,
            "peer keeps its instance ID and names the prior server connection across SSE epochs");
        var fresh = handler.Submit("ses_root", "getApp", new { selector = "selector" });
        await WaitAsync(() => handler.Responses.ContainsKey(fresh));
        Check(consentCalls == 2, "SSE reconnect clears session consent");
        var current = runtimes.Single(runtime => runtime.Disposed == 0);
        current.FailMethod = "invoke";
        var uncertain = handler.Submit("ses_root", "invoke", new { appHandle = "handle", snapshotId = "snap", elementId = "el" });
        await WaitAsync(() => handler.Responses.ContainsKey(uncertain) && current.Disposed == 1);
        Check(handler.Responses[uncertain].GetProperty("error").GetString()!.Contains("OutcomeUnknown", StringComparison.Ordinal), "uncertain native failure reported honestly");
        handler.Signal(handler.Bindings.GetValueOrDefault("ses_root") ?? binding, "command", uncertain);
        Check(current.Calls["invoke"] == 1, "uncertain action never replayed");
        // Restore only with a new SSE binding, not by replaying the uncertain command.
        feed.SetConnected(false);
        feed.SetConnected(true);
        await WaitAsync(() => handler.Attaches["ses_root"] == 3);
        var again = handler.Submit("ses_root", "getApp", new { selector = "selector" });
        await WaitAsync(() => handler.Responses.ContainsKey(again));
        var stopped = await manager.EmergencyStopAsync("ses_root");
        Check(stopped && manager.GetPeer("ses_root") is null && runtimes.Sum(runtime => runtime.Released) == 4, "emergency stop release/detach");
        Check(manager.IsEmergencyStopped("ses_root") && !manager.IsEmergencyStopped("ses_child"), "emergency stop state belongs to its root tab");
        Check(!OpenCodeCuaStatusPresentation.DesktopControlActive(manager.GetPeer("ses_root")?.Status)
            && !OpenCodeCuaStatusPresentation.ShowBar(manager.GetPeer("ses_root")?.Status), "emergency stop restores normal tab state and closes bar");
        manager.SyncTabs([new("ses_root", null, null)], false, false);
        manager.SyncTabs([new("ses_root", "/root", null)], true, false);
        Check(manager.GetPeer("ses_root") is null && handler.Attaches["ses_root"] == 3, "emergency stop survives metadata loss and setting change");
        manager.SyncTabs([], true, false);
        manager.SyncTabs([new("ses_root", "/root", null)], true, false);
        await WaitAsync(() => handler.Attaches["ses_root"] == 4);
        Check(manager.GetPeer("ses_root") is not null && !manager.IsEmergencyStopped("ses_root"), "explicit tab reopen permits new attach");
        await manager.DisposeAsync();
        Check(handler.UnexpectedEventConnections == 0, "peer lifecycle has no second SSE");

        var oldFeed = new OpenCodeCuaEventFeed();
        oldFeed.SetConnected(true);
        var oldHandler = new CuaHandler(oldFeed) { Unsupported = 1 };
        using var oldHttp = new HttpClient(oldHandler);
        using var oldClient = Client(oldHttp);
        var old = new OpenCodeCuaPeerManager(oldClient, oldFeed, store, null,
            _ => throw new InvalidOperationException("older server must not launch helper"), default);
        old.SyncTabs([new("ses_old", "/old", null)], true, false);
        await WaitAsync(() => oldHandler.Attaches.GetValueOrDefault("ses_old") == 1);
        old.SyncTabs([new("ses_old", "/old", null)], true, false);
        Check(oldHandler.Attaches["ses_old"] == 1, "older server 404 degrades without error loop");
        oldFeed.SetConnected(false);
        oldFeed.SetConnected(true);
        await WaitAsync(() => oldHandler.Attaches["ses_old"] == 2);
        Check(oldHandler.Attaches["ses_old"] == 2, "older server retries on SSE reconnect only");
        await old.DisposeAsync();
    }

    private static async Task TransientPeerAsync(string output)
    {
        var feed = new OpenCodeCuaEventFeed();
        feed.SetConnected(true);
        var generation = feed.Generation;
        var handler = new CuaHandler(feed);
        handler.AttachFailures.Enqueue(System.Net.HttpStatusCode.ServiceUnavailable);
        handler.HeartbeatFailures.Enqueue(System.Net.HttpStatusCode.ServiceUnavailable);
        using var http = new HttpClient(handler);
        using var client = Client(http);
        await using var manager = new OpenCodeCuaPeerManager(client, feed, new(Path.Combine(output, "transient")), null,
            _ => throw new InvalidOperationException("a peer heartbeat must never launch native input"), default);
        manager.SyncTabs([new("ses_retry", "/retry", null)], true, false);
        await WaitAsync(() => handler.Bindings.ContainsKey("ses_retry"));
        var binding = handler.Bindings["ses_retry"];
        Check(handler.Attaches["ses_retry"] == 2 && feed.Generation == generation, "attach HTTP 503 retries under the same healthy SSE epoch");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (handler.Heartbeats.IsEmpty) await Task.Delay(10, deadline.Token);
        Check(handler.Heartbeats.TryPeek(out var renewed) && renewed == binding
            && handler.Requests.Count(request => request.Uri.Segments[^1] == "heartbeat") == 2,
            "single heartbeat 503 is retried before lease expiry on the existing connection");
        Check(handler.Attaches["ses_retry"] == 2 && !handler.Requests.Any(request => request.Uri.Segments[^1] == "detach"),
            "transient heartbeat did not tear down or reattach");
    }

    private static void SourceGuards(string repo)
    {
        string Source(string path) => File.ReadAllText(Path.Combine(repo, path));
        var page = Source("src/FluentCode/Pages/OpenCodePage.ComputerUse.cs");
        Check(page.Contains("_sessionTabs.Keys", StringComparison.Ordinal) && page.Contains("info.ParentId is null", StringComparison.Ordinal), "composition verified root tabs only");
        Check(!page.Contains("_selectedSessionId", StringComparison.Ordinal), "child inspection never establishes peer owner");
        Check(page.Contains("foreach (var entry in _sessionTabs.Values) ApplySessionTabState(entry);", StringComparison.Ordinal)
            && page.Contains("OpenCodeCuaStatusPresentation.DesktopControlActive(_cuaPeerManager?.GetPeer(sessionId)?.Status)", StringComparison.Ordinal),
            "every root tab reads actual peer Running on status refresh");
        var xaml = Source("src/FluentCode/Pages/OpenCodePage.xaml");
        Check(!xaml.Contains("ComputerUseBar", StringComparison.Ordinal) && !page.Contains("ComputerUseBar", StringComparison.Ordinal),
            "CUA status no longer appears in the floating notice stack");
        var tree = Source("src/FluentCode/Pages/OpenCode/OpenCodeAgentTreeView.cs");
        Check(tree.Contains("x:Name=\"CuaTree\"", StringComparison.Ordinal) && tree.Contains("x:Name=\"CuaDivider\"", StringComparison.Ordinal)
            && tree.Contains("OpenCodeProgressRingSync.Create(accessibleName: \"正在操控桌面\")", StringComparison.Ordinal)
            && tree.Contains("\"OpenCodeComputerUseStop\"", StringComparison.Ordinal)
            && tree.Contains("OpenCodeCuaStatusPresentation.ShowInSidebar", StringComparison.Ordinal), "agent sidebar hosts CUA visibility, activity ring and stop action");
        Check(page.Contains("if (!_homeActive && _activeTabSessionId is { } root)", StringComparison.Ordinal)
            && page.Contains("_agentTree.RenderComputerUse(sidebarState);", StringComparison.Ordinal)
            && page.Contains("RememberedChanged += OnComputerUseGrantsChanged", StringComparison.Ordinal)
            && page.Contains("RememberedChanged -= OnComputerUseGrantsChanged", StringComparison.Ordinal), "CUA sidebar follows active root and remembered grants");
        var events = Source("src/FluentCode/Pages/OpenCodePage.EventSync.cs");
        Check(events.IndexOf("OnComputerUseControl(item);", StringComparison.Ordinal) < events.IndexOf("_workflowEventQueue.Enqueue(queued)", StringComparison.Ordinal), "CUA controls before workflow buffering");
        var overlay = Source("src/FluentCode/Pages/OpenCode/OpenCodeComputerUseOverlay.cs");
        Check(overlay.Contains("NativeUiAirspace.Begin", StringComparison.Ordinal)
            && overlay.Contains("DefaultButton = ContentDialogButton.Close", StringComparison.Ordinal), "consent airspace and default refusal");
        Check(!overlay.Contains(": ContentDialog", StringComparison.Ordinal) && !overlay.Contains(": InfoBar", StringComparison.Ordinal), "no styled control subclass");
        Check(page.Contains("OpenCodeInteractionGate.Shared.EnterAsync", StringComparison.Ordinal)
            && page.Contains("NotificationInteractionStatus.OutcomeUnknown", StringComparison.Ordinal), "emergency interrupt existing gate unknown protection");
        var settings = Source("src/FluentCode/Models/AppSettings.cs");
        Check(!settings.Contains("OpenCodeCuaEnabled { get; init; } = true", StringComparison.Ordinal)
            && !settings.Contains("OpenCodeCuaAllowSystemInput { get; init; } = true", StringComparison.Ordinal), "explicit opt-in settings defaults");
        Check(settings.Contains("OpenCodeCuaKeepDisplayAwake { get; init; } = true", StringComparison.Ordinal), "CUA display protection defaults on without opting into CUA");
        string Body(string name) => System.Text.RegularExpressions.Regex.Match(page,
            @"(?ms)^    (?:private|partial) [^\r\n]*\b" + name + @"\([^\r\n]*\)\r?\n    \{.*?^    \}").Value;
        var displaySync = Body("SyncComputerUseDisplayGuard");
        Check(page.Contains("private readonly OpenCodeCuaDisplayGuard _cuaDisplayGuard = new();", StringComparison.Ordinal)
            && displaySync.Contains("_pageActive && SourceReady && settings.OpenCodeCuaEnabled && settings.OpenCodeCuaKeepDisplayAwake", StringComparison.Ordinal)
            && displaySync.Contains("foreach (var id in _sessionTabs.Keys)", StringComparison.Ordinal)
            && displaySync.Contains("OpenCodeCuaStatusPresentation.DesktopControlActive(_cuaPeerManager?.GetPeer(id)?.Status)", StringComparison.Ordinal)
            && !displaySync.Contains("HasGrant", StringComparison.Ordinal)
            && !displaySync.Contains("_sessionTabStates", StringComparison.Ordinal)
            && !displaySync.Contains("_activeTabSessionId", StringComparison.Ordinal),
            "display protection scans actual CUA execution across all root tabs without latching onto persistent grants during non-CUA turns");
        Check(Body("RefreshComputerUseStatus").Contains("SyncComputerUseDisplayGuard();", StringComparison.Ordinal)
            && Body("RefreshComputerUseSidebar").Contains("SyncComputerUseDisplayGuard();", StringComparison.Ordinal)
            && Body("EnsureComputerUsePeers").Contains("RefreshComputerUseStatus();", StringComparison.Ordinal), "peer and workflow status refreshes synchronize display protection");
        Check(Source("src/FluentCode/Pages/OpenCodePage.Tabs.cs").Contains(
            "_sessionTabStates = _indicatorCaptureStates ?? states;\n        SyncComputerUseDisplayGuard();", StringComparison.Ordinal),
            "background root workflow transitions update display protection even if the selected tab is unchanged");
        foreach (var method in new[] { "UnsubscribeComputerUse", "RetireComputerUsePeers", "OnComputerUseEventStopped" })
            Check(Body(method).Contains("_cuaDisplayGuard.Update(false, false, immediateRelease: true);", StringComparison.Ordinal),
                "display hold is immediately released by " + method);
        var stop = Body("StopComputerUseAsync");
        Check(stop.IndexOf("SyncComputerUseDisplayGuard(immediateRelease: true);", StringComparison.Ordinal)
            > stop.IndexOf("manager.EmergencyStopAsync(sessionId)", StringComparison.Ordinal), "local emergency stop immediately reconciles other root display activity");
        var settingsView = Source("src/FluentCode/Pages/Settings/SettingsView.ComputerUse.cs");
        Check(settingsView.Contains("\"SettingsCuaKeepDisplayAwake\"", StringComparison.Ordinal)
            && settingsView.Contains("_cuaKeepDisplayAwake.IsEnabled = !_cuaSaving && _cuaEnabled.IsOn;", StringComparison.Ordinal)
            && settingsView.Contains("OpenCodeCuaKeepDisplayAwake = keepDisplayAwake", StringComparison.Ordinal), "display setting is accessible, CUA-dependent and persisted");
        var displayGuard = Source("src/FluentCode/Services/OpenCode/ComputerUse/OpenCodeCuaDisplayGuard.cs");
        Check(displayGuard.Contains("PowerRequestType { DisplayRequired = 0 }", StringComparison.Ordinal)
            && displayGuard.Contains("SafeFileHandle handle", StringComparison.Ordinal)
            && displayGuard.Contains("EsDisplayRequired = 0x00000002u", StringComparison.Ordinal)
            && displayGuard.Contains("SetThreadExecutionState(EsDisplayRequired)", StringComparison.Ordinal)
            && !displayGuard.Contains("SystemRequired = 1", StringComparison.Ordinal), "CUA uses display-only power requests and a one-shot display idle reset");
    }
}
