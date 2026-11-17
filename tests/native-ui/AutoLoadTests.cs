// SPDX-License-Identifier: GPL-3.0-or-later
// Media that loads by itself (1.2611.25): the rule, the switch and how it is stored. WinUI-free, like the rest of
// this runner: the renderer's side is checked as source rules, the same way MediaAndMapChromeTests does it.
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Models;
using FluentCode.Services.Configuration;
using FluentCode.Services.NativeUi;

internal static class AutoLoadTests
{
    internal static async Task Run(string repo, Action<bool, string> require)
    {
        var checks = 0;
        void Check(bool condition, string message) { checks++; require(condition, message); }
        const NativeUiAutoLoadDecision Auto = NativeUiAutoLoadDecision.Automatic, Click = NativeUiAutoLoadDecision.OnClick, No = NativeUiAutoLoadDecision.Refused;

        // ---------------------------------------------------------------- the rule: setting, kind, address
        var longAddress = "https://media.example/" + new string('a', 4096);
        var table = new (string Kind, string? Address, NativeUiAutoLoadDecision On, NativeUiAutoLoadDecision Off, string Why)[]
        {
            ("Image", "https://media.example/a.png", Auto, Click, "an HTTPS picture"),
            ("Image", "http://media.example/a.png", No, No, "plain HTTP"),
            ("Image", "https://name:word@media.example/a.png", No, No, "an address carrying a user name and password"),
            ("Image", "https://name@media.example/a.png", No, No, "an address carrying a user name"),
            ("Image", "file:///C:/a.png", No, No, "a local file"),
            ("Image", "data:image/png;base64,AAAA", No, No, "inline data"),
            ("Image", "//media.example/a.png", No, No, "an address without a scheme"),
            ("Image", "", No, No, "an empty address"),
            ("Image", null, No, No, "no address"),
            ("Image", longAddress, No, No, "an address longer than 4096 characters"),
            ("Video", "https://media.example/a.mp4", Auto, Click, "an HTTPS video"),
            ("Video", "http://media.example/a.mp4", No, No, "plain HTTP"),
            ("Video", "https://name:word@media.example/a.mp4", No, No, "a video address with credentials"),
            ("Audio", "https://media.example/a.mp3", Auto, Click, "an HTTPS sound"),
            ("Audio", "ftp://media.example/a.mp3", No, No, "another scheme"),
            ("ImageGallery", "https://media.example/a.png\nhttps://media.example/b.png", Auto, Click, "a set of HTTPS pictures"),
            ("ImageGallery", "https://media.example/a.png\nhttp://media.example/b.png", No, No, "a set with one plain HTTP picture"),
            ("ImageGallery", "https://media.example/a.png\nhttps://name:word@media.example/b.png", No, No, "a set with one address carrying credentials"),
            ("ImageGallery", "", No, No, "an empty set"),
            ("YouTube", "aqz-KE-bpKQ", Auto, Click, "a video id"),
            ("YouTube", "https://www.youtube.com/watch?v=aqz-KE-bpKQ", Auto, Click, "a YouTube address"),
            ("YouTube", "https://media.example/watch?v=aqz-KE-bpKQ", No, No, "another site's address"),
            ("YouTube", "http://www.youtube.com/watch?v=aqz-KE-bpKQ", No, No, "a plain HTTP YouTube address"),
            ("Map", null, Auto, Click, "a map (tiles come from the provider in the settings)"),
            ("MapMarker", null, Auto, Click, "a single place"),
            ("SearchImage", null, Click, Click, "a picture search has words, no picture address: it stays a link"),
            ("Chart", "https://media.example/a.png", No, No, "a component that loads nothing"),
        };
        foreach (var row in table)
        {
            Check(NativeUiAutoLoad.Decide(true, row.Kind, row.Address) == row.On, "Switch on, " + row.Kind + ", " + row.Why);
            Check(NativeUiAutoLoad.Decide(false, row.Kind, row.Address) == row.Off, "Switch off, " + row.Kind + ", " + row.Why);
        }
        // Off never starts anything by itself, whatever the kind and address.
        Check(table.All(row => NativeUiAutoLoad.Decide(false, row.Kind, row.Address) != Auto), "Switch off: no component loads by itself");
        // The picture loader itself refuses credentials too; before 1.2611.25 only audio, video and galleries did.
        Check(NativeUiMediaPolicy.Https("https://media.example/a.png") && !NativeUiMediaPolicy.Https("https://name:word@media.example/a.png"), "Media policy refuses credentials in an address");

        // ---------------------------------------------------------------- the switch and its storage
        Check(new NativeUiMapSettings().AutoLoadMedia && !new NativeUiMapSettings().LoadMediaOnClick, "The switch is on by default");
        Check(NativeUiAutoLoad.Setting(null) && NativeUiAutoLoad.Setting(new()) && !NativeUiAutoLoad.Setting(new() { LoadMediaOnClick = true }), "No settings loaded yet counts as on; the stored exception turns it off");
        static NativeUiMapSettings Read(string json) => ConfigurationJson.Deserialize<NativeUiMapSettings>(Encoding.UTF8.GetBytes(json));
        static string Write(NativeUiMapSettings value) => Encoding.UTF8.GetString(ConfigurationJson.SerializeToUtf8Bytes(value));
        // What 1.2611.24 and earlier wrote: no such field. The switch is on for those users.
        Check(Read("{}").AutoLoadMedia, "A settings file without the map section's fields reads as on");
        Check(Read("{\"provider\":\"OpenStreetMap\"}").AutoLoadMedia, "A settings file from an earlier version reads as on");
        var old = Read("{\"provider\":\"Custom\",\"customTileUrlTemplate\":\"https://tiles.example/{z}/{x}/{y}.png\",\"customAttribution\":\"Example\"}");
        Check(old.AutoLoadMedia && old.Provider == NativeUiMapProvider.Custom && old.CustomAttribution == "Example", "An earlier file keeps its map fields and reads as on");
        Check(!Read("{\"provider\":\"AMap\",\"loadMediaOnClick\":true}").AutoLoadMedia, "The stored exception reads as off");
        Check(Read("{\"loadMediaOnClick\":false}").AutoLoadMedia, "An explicit false reads as on");
        // The default is not written, so a file saved with the switch on is still accepted by 1.2611.24, which
        // refuses fields it does not know. Only the exception appears in the file.
        Check(!Write(new()).Contains("loadMediaOnClick", StringComparison.OrdinalIgnoreCase) && !Write(new()).Contains("autoLoadMedia", StringComparison.OrdinalIgnoreCase), "The default writes no new field");
        var off = Write(new() { Provider = NativeUiMapProvider.Baidu, LoadMediaOnClick = true });
        Check(off.Contains("\"loadMediaOnClick\": true", StringComparison.Ordinal) && !off.Contains("autoLoadMedia", StringComparison.OrdinalIgnoreCase), "Off writes exactly one new field");
        Check(Read(off) == new NativeUiMapSettings { Provider = NativeUiMapProvider.Baidu, LoadMediaOnClick = true }, "Off survives a save and a load");
        // The storage's own rule for a field it does not know is unchanged: the file is refused, not guessed at.
        var refused = false; try { Read("{\"loadMedia\":true}"); } catch (JsonException) { refused = true; }
        Check(refused, "A field the settings do not know is still refused");
        // The page's own name for the switch is a computed value, not a stored field: the reader skips it.
        Check(Read("{\"autoLoadMedia\":false}").AutoLoadMedia, "Only loadMediaOnClick is stored; the computed name is not read");
        refused = false; try { Read("{\"loadMediaOnClick\":\"yes\"}"); } catch (JsonException) { refused = true; }
        Check(refused, "A switch value that is not true or false is refused");
        Check(new NativeUiMapSettings { LoadMediaOnClick = true }.ValidationError() is null && (new NativeUiMapSettings { Provider = NativeUiMapProvider.Custom } with { LoadMediaOnClick = true }).ValidationError() is not null, "The switch does not change map validation");
        // Saving the map draft keeps the switch, and flipping the switch keeps the map: both are `with` on the saved value.
        var settingsPage = File.ReadAllText(Path.Combine(repo, "src/FluentCode/Pages/Settings/SettingsView.NativeUiMap.cs"));
        Check(settingsPage.Contains("var draft = previous with {", StringComparison.Ordinal) && settingsPage.Contains("settings.NativeUiMap with { LoadMediaOnClick = onClick }", StringComparison.Ordinal), "The settings page changes the switch and the map draft independently");
        Check(settingsPage.Contains("\"SettingsNativeUiAutoLoad\"", StringComparison.Ordinal) && settingsPage.Contains("\"自动加载图片、音频、视频和地图\"", StringComparison.Ordinal), "The settings page has the switch, named in plain words");
        Check(!settingsPage.Contains("只在点击后加载", StringComparison.Ordinal) && !settingsPage.Contains("后才会请求瓦片", StringComparison.Ordinal), "The settings page no longer says media waits for a click");

        // ---------------------------------------------------------------- near the visible part of the transcript
        // The viewport is given in the element's own coordinates: top 0 is the element's top edge.
        Check(NativeUiAutoLoad.Near(0, 800, 300), "An element at the top of the viewport is near");
        Check(NativeUiAutoLoad.Near(-500, 800, 300), "An element in the middle of the viewport is near");
        Check(NativeUiAutoLoad.Near(-1399, 800, 300) && !NativeUiAutoLoad.Near(-1401, 800, 300), "Below the viewport: near up to 600 DIP away, not further");
        Check(NativeUiAutoLoad.Near(899, 800, 300) && !NativeUiAutoLoad.Near(901, 800, 300), "Above the viewport: near up to 600 DIP away, not further");
        Check(!NativeUiAutoLoad.Near(double.PositiveInfinity, double.NegativeInfinity, 300) && !NativeUiAutoLoad.Near(0, -1, 300) && !NativeUiAutoLoad.Near(double.NaN, 800, 300), "An element outside every viewport is not near");
        Check(NativeUiAutoLoad.Near(0, 800, 0) && NativeUiAutoLoad.Near(0, 0, 300), "An element not measured yet, or a viewport of no height at its edge, still counts by position");
        Check(NativeUiAutoLoad.ViewportMargin == 600 && NativeUiAutoLoad.ConcurrentDownloads == 4 && NativeUiAutoLoad.AutomaticMediaBytes == 16 * 1024 * 1024, "The limits are the documented ones");

        // ---------------------------------------------------------------- the download gate
        var slots = new NativeUiDownloadSlots(2);
        var first = await slots.EnterAsync(default); var second = await slots.EnterAsync(default);
        Check(slots.Free == 0, "Two downloads fill a gate of two");
        using var cancel = new CancellationTokenSource();
        var third = slots.EnterAsync(cancel.Token); var fourth = slots.EnterAsync(default);
        Check(!third.IsCompleted && !fourth.IsCompleted && slots.Waiting == 2, "Further downloads wait their turn");
        cancel.Cancel();
        var cancelled = false; try { await third; } catch (OperationCanceledException) { cancelled = true; }
        Check(cancelled && slots.Waiting == 1 && slots.Free == 0, "A card that goes away leaves the queue and takes no place");
        first.Dispose(); first.Dispose();
        var entered = await fourth;
        Check(slots.Free == 0 && slots.Waiting == 0, "A finished download hands its place to the next one; releasing twice frees one place");
        second.Dispose(); entered.Dispose();
        Check(slots.Free == 2, "All places are free again");
        Check(NativeUiAutoLoad.Downloads.Capacity == NativeUiAutoLoad.ConcurrentDownloads && NativeUiAutoLoad.Downloads.Free == NativeUiAutoLoad.ConcurrentDownloads, "The shared gate allows four downloads");

        // ---------------------------------------------------------------- what the card says
        Check(NativeUiAutoLoad.TooLargeText(40L * 1024 * 1024) == "文件较大（约 40 MB），点击后加载。" && NativeUiAutoLoad.TooLargeText(null) == "文件较大，点击后加载。" && NativeUiAutoLoad.TooLargeText(1) == "文件较大（约 1 MB），点击后加载。", "A long file says its size and asks for a click");
        Check(new NativeUiMediaTooLargeException(40L * 1024 * 1024).Message == NativeUiAutoLoad.TooLargeText(40L * 1024 * 1024), "The size limit carries the same sentence");
        Check(NativeUiAutoLoad.FailureText(new InvalidOperationException("图片超过 8 MB")) == "图片超过 8 MB", "A limit's own sentence is shown as it is");
        Check(NativeUiAutoLoad.FailureText(new System.Net.Http.HttpRequestException("No such host is known. (media.example:443)")) == "无法下载，请检查网络或地址后重试。", "A network error is said in plain words");
        Check(NativeUiAutoLoad.FailureText(new TaskCanceledException()) == "下载超时，请检查网络后重试。", "A timeout is said in plain words");

        Console.WriteLine($"PASS media auto-load rule, switch storage, viewport test and download gate ({checks} checks)");
    }
}
