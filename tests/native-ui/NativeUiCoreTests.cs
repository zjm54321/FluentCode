// SPDX-License-Identifier: GPL-3.0-or-later
// Lane N0 headless checks: the airspace lease contract (exercised for real, WinUI-free), the C19 error
// card, the C18 monospace font route and the card geometry that must not move.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.NativeUi;

internal static class NativeUiCoreTests
{
    /// <summary>Records each release and can throw from Dispose, so both release paths are exercisable.</summary>
    private sealed class Lease(string name, List<string> log, bool throws = false) : IDisposable
    {
        internal int Releases { get; private set; }

        public void Dispose()
        {
            Releases++;
            log.Add(name);
            if (throws) throw new InvalidOperationException("lease failed: " + name);
        }
    }

    internal static void Run(string repo, Action<bool, string> require, string? devWinUiTheme = null)
    {
        var checks = 0;
        void Check(bool condition, string message) { checks++; require(condition, message); }

        const string NativeUiFolder = "src/FluentCode/Pages/OpenCode/NativeUi";
        const string ServicesFolder = "src/FluentCode/Services/NativeUi";
        string Source(string relative)
        {
            var path = Path.Combine(repo, relative.Replace('/', Path.DirectorySeparatorChar));
            require(File.Exists(path), "Missing lane N0 source file: " + path);
            return File.ReadAllText(path);
        }
        string[] Folder(string relative) => Directory.GetFiles(Path.Combine(repo, relative.Replace('/', Path.DirectorySeparatorChar)), "*.cs");
        static int Occurrences(string text, string value) => text.Split(value, StringSplitOptions.None).Length - 1;
        // sRGB compositing and WCAG contrast for the badge colour checks (colours as 0xRRGGBB).
        static int Over(int color, double opacity, int surface)
        {
            int Mix(int shift) => (int)Math.Round(((color >> shift) & 0xFF) * opacity + ((surface >> shift) & 0xFF) * (1 - opacity));
            return (Mix(16) << 16) | (Mix(8) << 8) | Mix(0);
        }
        static double BadgeContrast(int first, int second)
        {
            static double Channel(int value) { var c = value / 255d; return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
            static double Luminance(int color) => 0.2126 * Channel((color >> 16) & 0xFF) + 0.7152 * Channel((color >> 8) & 0xFF) + 0.0722 * Channel(color & 0xFF);
            var (a, b) = (Luminance(first), Luminance(second));
            return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
        }
        static string Between(string text, string from, string to)
        {
            var start = text.IndexOf(from, StringComparison.Ordinal);
            if (start < 0) return "";
            start += from.Length;
            var end = text.IndexOf(to, start, StringComparison.Ordinal);
            return end < 0 ? "" : text[start..end];
        }

        var theme = Source(NativeUiFolder + "/NativeUiTheme.cs");
        var components = Source(NativeUiFolder + "/NativeUiRenderer.Components.cs");
        var airspace = Source(NativeUiFolder + "/NativeUiAirspace.cs");
        var partView = Source(NativeUiFolder + "/OpenCodeNativeUiPartView.cs");
        var renderer = Source(NativeUiFolder + "/NativeUiRenderer.cs");
        var leaseScope = Source(ServicesFolder + "/NativeUiLeaseScope.cs");

        // ---- airspace helper: one lease set per popup session, released exactly once (balanced begin/end) ----
        var log = new List<string>();
        var first = new Lease("first", log); var second = new Lease("second", log);
        var scope = new NativeUiLeaseScope();
        Check(scope.Count == 0, "A fresh airspace lease scope holds nothing");
        scope.Add(first); scope.Add(second);
        Check(scope.Count == 2, "Every terminal captured under the popup shares one lease set");
        scope.Release(); scope.Release();
        Check(first.Releases == 1 && second.Releases == 1 && log.Count == 2 && scope.Count == 0,
            "Releasing an airspace scope releases every lease exactly once, even if release is repeated");
        scope.Release();
        Check(first.Releases == 1 && second.Releases == 1, "A released airspace scope never releases a terminal lease again");
        using (var disposable = new NativeUiLeaseScope())
        {
            var leased = new Lease("disposable", log);
            disposable.Add(leased);
            disposable.Dispose(); disposable.Dispose();
            Check(leased.Releases == 1 && disposable.Count == 0, "Disposing the scope is the same single release");
        }
        var previous = new NativeUiLeaseScope();
        var stale = new Lease("stale", log);
        previous.Add(stale);
        var current = new NativeUiLeaseScope();
        previous.Dispose();
        Check(stale.Releases == 1 && previous.Count == 0 && current.Count == 0,
            "A popup that opens again releases the previous terminal leases instead of holding two sets");
        var survivor = new Lease("survivor", log);
        var throwingScope = new NativeUiLeaseScope();
        throwingScope.Add(new Lease("throws", log, throws: true)); throwingScope.Add(survivor);
        throwingScope.Release();
        Check(survivor.Releases == 1 && throwingScope.Count == 0,
            "A terminal lease that fails to release never blocks the remaining leases");
        var three = Enumerable.Range(0, 3).Select(index => new Lease("terminal-" + index.ToString(CultureInfo.InvariantCulture), log)).ToArray();
        var multi = new NativeUiLeaseScope();
        foreach (var lease in three) multi.Add(lease);
        Check(multi.Count == 3, "Two docked terminals plus a tab group are all leased by one popup session");
        multi.Dispose();
        Check(three.All(lease => lease.Releases == 1), "Every terminal in a multi-renderer scope gets exactly one release");

        Check(airspace.Contains("internal static NativeUiAirspace Begin(DependencyObject? root, bool snapshot = true)")
            && airspace.Contains("internal static void Track(Flyout flyout)")
            && airspace.Contains("public void Dispose() => _leases.Release();"),
            "The airspace helper publishes Begin/Track/Dispose with the contract's signatures");
        Check(airspace.Contains("flyout.Opening += (_, _) =>") && airspace.Contains("flyout.Closed += (_, _) => { scope?.Dispose(); scope = null; }"),
            "A tracked flyout captures on Opening and releases on Closed, as one pair");
        Check(airspace.Contains("if (node is OpenCodePersistentPtyRenderer terminal) { scope._leases.Add(terminal.SuppressAirspace(snapshot)); continue; }")
            && airspace.Contains("catch (Exception)"),
            "The walk takes one lease per terminal and never descends into the terminal's own HWND subtree");
        // Static state is what roots a control past its popup (the leak rules in LANE-RULES.md); a static method is fine.
        var airspaceStatics = airspace.Split('\n')
            .Where(line => !line.TrimStart().StartsWith("///", StringComparison.Ordinal) && !line.TrimStart().StartsWith("//", StringComparison.Ordinal))
            .Select(line => line.Trim())
            .Where(line => line.Contains("static", StringComparison.Ordinal) && !line.Contains('(', StringComparison.Ordinal))
            .ToArray();
        Check(airspaceStatics.Length == 0,
            "The airspace helper keeps no static field or property, so a closed popup cannot root a control or keep the terminal hidden: " + string.Join(" | ", airspaceStatics));
        Check(leaseScope.Contains("internal void Release()") && leaseScope.Contains("_leases = null;"),
            "The WinUI-free lease scope is the single owner of the captured leases");

        // Every Native UI popup in this lane's files goes through the helper: no second copy of the walk.
        Check(!components.Contains("AttachAirspace") && !components.Contains("SuppressAirspace("),
            "The copy-pasted airspace walk is gone from the components file");
        Check(components.Contains("NativeUiAirspace.Track(flyout); popover.Cleanup = flyout.Hide;")
            && components.Contains("var flyout = new Flyout { Content = content }; NativeUiAirspace.Track(flyout);")
            && components.Split("NativeUiAirspace.Track(").Length == 3,
            "Both Native UI flyouts (Popover and the URL confirmation) track their airspace through the shared helper");
        var walkCopies = Folder(NativeUiFolder)
            .Where(file => Path.GetFileName(file) != "NativeUiAirspace.cs")
            .SelectMany(file => File.ReadAllLines(file).Where(line => line.Contains("SuppressAirspace(", StringComparison.Ordinal)).Select(line => Path.GetFileName(file)))
            .Distinct().ToArray();
        Check(walkCopies.Length == 0,
            "Only NativeUiAirspace.cs may take terminal suppression leases directly: " + string.Join(",", walkCopies));
        var media = Source(NativeUiFolder + "/NativeUiRenderer.Media.cs");
        Check(media.Contains("NativeUiAirspace? airspace = null;")
            && Regex.IsMatch(media, @"try\s*\{\s*airspace = NativeUiAirspace.Begin\(panel.XamlRoot\?\.Content, snapshot: true\);\s*await viewer.ShowAsync\(\);\s*\}\s*finally\s*\{\s*airspace\?\.Dispose\(\); viewer = null;\s*\}"),
            "The gallery captures shared airspace inside try, holds it across ShowAsync, and releases it and clears the viewer in finally");

        // ---- C19: the error bar is a stock InfoBar, announced by its own peer, three-line cap ----
        // A class derived from InfoBar ended the app on every card that could not be drawn (1.2611.21 to 1.2611.23):
        // XAML cannot give its style to a code-only subclass of a control of the WinUI controls library. The rule for
        // the whole product is tests/opencode-tool-presentation/ControlBaseTypeTests.cs; these checks keep the bar.
        Check(theme.Contains("internal static FrameworkElement Notice(string title, string message, bool error = false)"),
            "The card notice still returns an ordinary framework element");
        Check(theme.Contains("var bar = new InfoBar")
            && theme.Contains("Severity = InfoBarSeverity.Error, IsClosable = false, IsIconVisible = true,")
            && theme.Contains("Title = title, Content = details,"),
            "The card-level failure is a stock Error-severity InfoBar, not closable, with its icon and diagnostic content");
        var derived = Directory.GetFiles(Path.Combine(repo, NativeUiFolder.Replace('/', Path.DirectorySeparatorChar)), "*.cs")
            .Where(file => Regex.IsMatch(File.ReadAllText(file), @"\bclass\s+\w+[^{;]*:\s*(?:[\w.]+\.)?InfoBar\b")).Select(Path.GetFileName).ToArray();
        Check(derived.Length == 0, "No class of the native UI derives from InfoBar: " + string.Join(",", derived));
        var notice = Between(theme, "internal static FrameworkElement Notice(string title, string message, bool error = false)", "internal static Border Placeholder(string? title)");
        const string Open = "bar.Loaded += (_, _) => bar.IsOpen = true;";
        Check(notice.Contains(Open) && notice.IndexOf(Open, StringComparison.Ordinal) < notice.IndexOf("return bar;", StringComparison.Ordinal)
            && !Regex.IsMatch(notice, @"\bIsOpen\s*=\s*true\s*,"),
            "The bar opens on Loaded, not in its initializer, and the handler is attached before hosting");
        Check(!notice.Contains("RaiseNotificationEvent") && !notice.Contains("OnCreateAutomationPeer") && !notice.Contains("CreatePeerForElement"),
            "The stock peer announces the bar once when it opens; the notice raises no notification of its own, which would be heard twice");
        Check(theme.Contains("details.MaxLines = 3; details.TextTrimming = TextTrimming.CharacterEllipsis;"),
            "A long card diagnostic still trims to three lines, as it did before the InfoBar");
        Check(theme.Contains("AutomationProperties.SetName(bar, title);")
            && theme.Contains("AutomationProperties.SetLiveSetting(bar, AutomationLiveSetting.Polite);"),
            "The error bar retains its accessible title and polite live metadata");
        Check(partView.Contains("var text = NativeUiToolInput.Compact(message);")
            && partView.Contains("if (_root.Children.Count == 1 && _root.Children[0] is InfoBar { Content: TextBlock { Text: var shown } } && shown == text) return;")
            && partView.IndexOf("shown == text) return;", StringComparison.Ordinal) < partView.IndexOf("_root.Children.Clear(); _root.Children.Add(NativeUiTheme.Notice(\"交互卡片无法渲染\", text, error: true));", StringComparison.Ordinal),
            "A failure that is already shown keeps its bar: a repeated tool update neither reopens nor announces it again");
        Check(!theme.Contains("\\uEB90") && !theme.Contains("details.Margin = new Thickness(24, 0, 0, 0)")
            && !theme.Contains("(\"Background\", \"SystemFillColorCriticalBackgroundBrush\"), (\"BorderBrush\""),
            "The hand-built critical chrome and its raw status glyph are gone from the notice");
        Check(theme.Contains("Child = chip, Padding = new Thickness(8, 4, 8, 4), CornerRadius = new CornerRadius(SmallRadius)")
            && theme.Contains("(\"Background\", \"SubtleFillColorSecondaryBrush\")"),
            "The non-error 未支持 chip stays the light inline Border instead of a heavy InfoBar");
        Check(partView.Contains("NativeUiTheme.Notice(\"交互卡片无法渲染\"")
            && partView.Contains("_root.Children.Clear(); _root.Children.Add(NativeUiTheme.Notice("),
            "The parse/validation failure path still shows one card-level notice in the part view");
        Check(renderer.Contains("NativeUiTheme.Notice(\"原生卡片主题更新失败\"")
            && components.Contains("NativeUiTheme.Notice(\"未支持\", type)"),
            "The theme-refresh failure and the unsupported-component chip keep their notices");

        // ---- C18: inline code follows the user's monospace slot instead of a hard-coded family ----
        Check(theme.Contains("if (style.HasFlag(NativeUiStyleMath.InlineStyle.Code)) AppFonts.Apply(run, AppFontSlot.Monospace);"),
            "Inline code runs take the user's monospace font through AppFonts, not a literal family");
        Check(!theme.Contains("new FontFamily(\"Cascadia Mono, Consolas\")") && !theme.Contains("Cascadia Mono"),
            "No monospace literal remains in the Native UI theme");
        var tokens = Source("src/FluentCode/Styles/AppTokens.xaml");
        var fonts = Source("src/FluentCode/Services/Appearance/AppFonts.cs");
        Check(tokens.Contains("<FontFamily x:Key=\"AppMonospaceFontFamily\">") && fonts.Contains("MonospaceResourceKey = \"AppMonospaceFontFamily\""),
            "The app-wide AppMonospaceFontFamily resource stays the single source of the user's choice");
        var remainingFonts = Folder(NativeUiFolder)
            .SelectMany(file => File.ReadAllLines(file).Where(line => line.Contains("new FontFamily(", StringComparison.Ordinal)).Select(line => Path.GetFileName(file) + ": " + line.Trim()))
            .ToArray();
        // Two families are named in the folder and neither can override a font the user picked: the formula font
        // of Math, and the face of strong text, which is named on the line that also asks whether the body font is
        // still the app's default.
        Check(remainingFonts.Length == 2
            && remainingFonts.Count(line => line.StartsWith("NativeUiRenderer.Content.cs:", StringComparison.Ordinal) && line.Contains("Cambria Math", StringComparison.Ordinal)) == 1
            && remainingFonts.Count(line => line.StartsWith("NativeUiTheme.cs:", StringComparison.Ordinal)
                && line.Contains("AppFonts.GetSource(AppFontSlot.Body) == AppFontDefaults.BodyDefault ? _strongFace ??= new FontFamily(family) : null;", StringComparison.Ordinal)) == 1,
            "The Native UI folder names two font families and neither overrides a user font slot: the Math formula font (C17), and the face of strong text only while the body font is the app's default: " + string.Join(" | ", remainingFonts));

        // ---- Geometry and identity this lane must not move ----
        Check(NativeUiMetrics.Current is { CardCompact: 480, CardMedium: 640, CardWide: 808 } && !theme.Contains("CompactWidth") && !theme.Contains("WideWidth")
            && theme.Contains("internal const double MaximumWidth = 640;"),
            "Card sizing: 480 compact and 808 wide as before, 640 between them, held by the metrics; a drawing without a width is at most 640");
        // ---- C06: one badge implementation — the shared pill adapter, with or without an icon ----
        var badgeAdapter = Source("src/FluentCode/Controls/CommunityTextBadge.cs");
        var badgeCase = Between(renderer, "case \"Badge\":", "case \"Divider\":");
        Check(badgeCase.Contains("CommunityTextBadge.Create(label, tone, CommunityTextBadgeShape.Pill, label, glyph)") && Occurrences(badgeCase, "CommunityTextBadge.Create(") == 1,
            "Every badge is created through CommunityTextBadge as a Pill, named by its own text for screen readers, with its glyph if it has one");
        Check(badgeCase.Contains("CommunityTextBadge.SetGlyph(pill, glyph); CommunityTextBadge.Update(pill, label); CommunityTextBadge.SetTone(pill, tone); CommunityTextBadge.SetAccessibleName(pill, label);"),
            "A re-render updates the existing pill in place (glyph, text, tone, accessible name) instead of building a second one");
        Check(badgeCase.Contains("var badgeVisual = new Visual(badgeHost);") && Occurrences(badgeCase, "new Visual(") == 1
            && Occurrences(badgeCase, "Sync(badgeHost,") == 1 && badgeCase.Contains("Sync(badgeHost, new UIElement[] { badgePill });"),
            "One host per structural path carries the one pill, so the element a parent holds never changes across re-render");
        Check(badgeCase.Contains("var badgeHost = new Grid { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };"),
            "The badge host stays left-aligned and vertically centred, so a pill never stretches across a card column");
        Check(badgeCase.Contains("var glyph = NativeUiStyleMath.Glyph(NativeUiTheme.String(node, \"icon\"));")
            && !badgeCase.Contains("new Border", StringComparison.Ordinal) && !badgeCase.Contains("FontIcon", StringComparison.Ordinal) && !badgeCase.Contains("new TextBlock", StringComparison.Ordinal)
            && !theme.Contains("internal static void Badge(", StringComparison.Ordinal),
            "A badge with an icon is no longer built by hand: the renderer resolves the glyph and the adapter shows it");
        Check(NativeUiStyleMath.Glyph("check") == "\uE73E" && NativeUiStyleMath.Glyph(" Check ") == "\uE73E" && NativeUiStyleMath.Glyph("") is null && NativeUiStyleMath.Glyph("no-such-icon") is null,
            "An icon name resolves to its glyph regardless of case and padding, and an unknown or empty name to no glyph, which is a badge without an icon");
        // Comments may name the library; code must not (CONTRACT-F §2: no DevWinUI type on the consumer side).
        var badgeCode = string.Join('\n', badgeCase.Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
        Check(!badgeCode.Contains(".Foreground", StringComparison.Ordinal) && !badgeCode.Contains("IssueLabel", StringComparison.Ordinal)
            && !renderer.Contains("using DevWinUI", StringComparison.Ordinal) && !theme.Contains("using DevWinUI", StringComparison.Ordinal)
            && !theme.Contains("\"IssueLabel", StringComparison.Ordinal) && !renderer.Contains("\"IssueLabel", StringComparison.Ordinal),
            "Native UI never sets a badge Foreground (it would discard the tone) and never names a DevWinUI type or resource key");

        // The adapter's glyph path: string data in, one cached template per glyph, state on the control itself.
        var glyphTemplate = Between(badgeAdapter, "private static DataTemplate? TitleTemplate(string? glyph, string? ink)", "\n    /// <summary>安全取应用资源");
        Check(badgeAdapter.Contains("string? glyph = null)") && badgeAdapter.Contains("internal static void SetGlyph(FrameworkElement badge, string? glyph)")
            && badgeAdapter.Contains("label.Tag = next;") && badgeAdapter.Contains("if (Equals(label.Tag, next))"),
            "The adapter takes the glyph as a string, keeps it on the control and does nothing when it did not change");
        var retitle = Between(badgeAdapter, "private static void Retitle(IssueLabel label)", "private static DataTemplate? TitleTemplate(");
        Check(retitle.Contains("var template = glyph is null && ink is null ? null : TitleTemplate(glyph, ink);")
            && retitle.Contains("var next = template ?? TryResource(TitleTemplateKey) as DataTemplate;") && retitle.Contains("label.TitleTemplate = next;"),
            "A badge without a glyph, or whose glyph template cannot be built, uses the shared text template");
        Check(glyphTemplate.Contains(": string.Concat(glyph.Select(character => \"&#x\" + ((int)character).ToString(\"X4\") + \";\"))"),
            "The glyph reaches the template as numeric character references, so its content is never parsed as markup");
        Check(glyphTemplate.Contains("<Grid ColumnSpacing=\\\"4\\\"") && glyphTemplate.Contains("<ColumnDefinition Width=\\\"Auto\\\" /><ColumnDefinition Width=\\\"*\\\" />")
            && glyphTemplate.Contains("FontFamily=\\\"{ThemeResource SymbolThemeFontFamily}\\\" FontSize=\\\"12\\\" FontWeight=\\\"Normal\\\"")
            && glyphTemplate.Contains("AutomationProperties.AccessibilityView=\\\"Raw\\\""),
            "The glyph keeps the hand-built badge's measures: 12px icon font at normal weight, 4 DIP before the text, hidden from screen readers");
        Check(glyphTemplate.Contains("Text=\\\"{Binding}\\\" FontFamily=\\\"{ThemeResource ContentControlThemeFontFamily}\\\" TextWrapping=\\\"NoWrap\\\" TextTrimming=\\\"CharacterEllipsis\\\"")
            && Occurrences(glyphTemplate, "TextTrimming") == 1
            && Source("src/FluentCode/App.xaml").Contains("TextTrimming=\"CharacterEllipsis\"")
            && glyphTemplate.Contains("IsTextSelectionEnabled=\\\"True\\\""),
            "The text beside a glyph follows the user's font, stays on one line, ends in an ellipsis when it does not fit and stays selectable, like the text-only template (D-14)");
        Check(glyphTemplate.Contains("var color = ink is null ? string.Empty : \" Foreground=\\\"{ThemeResource \" + InkBrushKey + \"}\\\"\";")
            && Occurrences(glyphTemplate, "Foreground") == 1 && !glyphTemplate.Contains("FontIcon", StringComparison.Ordinal),
            "Without an ink, glyph and text take the tone's colour from the title presenter: the template names a colour only for the status tones");
        Check(badgeAdapter.Contains("label.Visibility = string.IsNullOrEmpty(text) && label.Tag is null ? Visibility.Collapsed : Visibility.Visible;"),
            "A badge with a glyph and no text still shows; one with neither does not");
        Check(Regex.Matches(badgeAdapter, @"private static readonly [^\n]*").Select(match => match.Value.Trim())
                .SequenceEqual(new[] { "private static readonly Dictionary<string, DataTemplate?> TitleTemplates = new(StringComparer.Ordinal);" }),
            "The adapter's only static state is the template cache, which holds templates, not controls");

        // ---- D-10: the adapter's attention tone follows the accent. A card no longer asks for that tone: on a card
        // "info" is neutral (the colour-role checks at the end of this method). The tone stays for other callers. ----
        var darkTones = Between(badgeAdapter, "private const string DarkTones =", "private const string LightTones =");
        var lightTones = Between(badgeAdapter, "private const string LightTones =", "private const string ToneResources =");
        var toneResources = Between(badgeAdapter, "private const string ToneResources =", "</ResourceDictionary.ThemeDictionaries></ResourceDictionary>\";");
        Check(darkTones.Contains("x:Key=\\\"IssueLabelBlueBackgroundBrush\\\" Color=\\\"{ThemeResource SystemAccentColorLight2}\\\" Opacity=\\\"0.12\\\"")
            && lightTones.Contains("x:Key=\\\"IssueLabelBlueBackgroundBrush\\\" Color=\\\"{ThemeResource SystemAccentColorDark1}\\\" Opacity=\\\"0.12\\\"")
            && theme.Contains("\"@accent\" => light ? \"SystemAccentColorDark1\" : \"SystemAccentColorLight2\",")
            && !theme.Contains("NativeUiAccentTintBrush", StringComparison.Ordinal),
            "The attention badge fill is the accent at 12%, in the two accent shades the card theme names; the card's own accent tint went with the accent-coloured info");
        Check(darkTones.Contains("x:Key=\\\"IssueLabelBlueForegroundBrush\\\" Color=\\\"{ThemeResource SystemAccentColorLight3}\\\" />")
            && lightTones.Contains("x:Key=\\\"IssueLabelBlueForegroundBrush\\\" Color=\\\"{ThemeResource SystemAccentColorDark2}\\\" />")
            && theme.Contains("\"@accentText\" => light ? \"SystemAccentColorDark2\" : \"SystemAccentColorLight3\","),
            "The attention badge text is the accent text colour, in the shades the card theme names for a primary button's text");
        Check(darkTones.Contains("x:Key=\\\"IssueLabelBlueBorderBrush\\\" Color=\\\"{ThemeResource SystemAccentColorLight2}\\\" Opacity=\\\"0.4\\\"")
            && lightTones.Contains("x:Key=\\\"IssueLabelBlueBorderBrush\\\" Color=\\\"{ThemeResource SystemAccentColorDark1}\\\" Opacity=\\\"0.4\\\""),
            "The attention badge outline is the accent at 40%");
        Check(toneResources.Contains("<ResourceDictionary x:Key=\\\"Default\\\">\" + DarkTones") && toneResources.Contains("<ResourceDictionary x:Key=\\\"Light\\\">\" + LightTones")
            && toneResources.Contains("<ResourceDictionary x:Key=\\\"HighContrast\\\" />"),
            "The tone overrides exist for dark and light only; high contrast keeps the library's window and window-text colours");
        var create = Between(badgeAdapter, "internal static FrameworkElement Create(", "internal static void Update(");
        var resourcesAt = create.IndexOf("label.Resources = (ResourceDictionary)XamlReader.Load(ToneResources);", StringComparison.Ordinal);
        Check(resourcesAt >= 0 && resourcesAt < create.IndexOf("Apply(label, text, tone, accessibleName);", StringComparison.Ordinal)
            && Occurrences(badgeAdapter, "XamlReader.Load(ToneResources)") == 1,
            "Each badge gets its own tone overrides when it is created, before its tone is applied, and they are never shared between badges");
        // Executed with the default Windows accent ramp: the text must stay readable on the tinted fill over a card.
        Check(BadgeContrast(0x99EBFF, Over(0x4CC2FF, 0.12, 0x2C2C2C)) >= 4.5 && BadgeContrast(0x003E92, Over(0x0067C0, 0.12, 0xFFFFFF)) >= 4.5,
            "With the default accent, attention badge text on its tint over the card surface clears 4.5:1 in dark and light");

        // ---- D-13: status tones get the same soft outline as the category tones; their text keeps full strength ----
        var statusRings = Between(badgeAdapter, "private const string StatusRings =", "private const string DarkTones =");
        var neutralTone = Between(badgeAdapter, "private const string NeutralTone =", "private const string StatusRings =");
        Check(new[] { "Success", "Caution", "Critical" }.All(status => statusRings.Contains(
                "x:Key=\\\"SystemFillColor" + status + "Brush\\\" Color=\\\"{ThemeResource SystemFillColor" + status + "}\\\" Opacity=\\\"0.4\\\" />"))
            && Occurrences(statusRings, "x:Key=") == 3,
            "The brush a status badge draws its outline with is overridden on the badge to the same status colour at 40%, the strength of the info outline");
        Check(darkTones.TrimEnd().EndsWith("+ NeutralTone + StatusRings;", StringComparison.Ordinal) && lightTones.TrimEnd().EndsWith("+ NeutralTone + StatusRings;", StringComparison.Ordinal),
            "The soft outline applies in dark and light; high contrast keeps the system's window-text outline");
        Check(Regex.IsMatch(badgeAdapter, @"IssueLabelSeverity\.Success => ""SystemFillColorSuccess"",\s+IssueLabelSeverity\.Warning => ""SystemFillColorCaution"",\s+IssueLabelSeverity\.Error => ""SystemFillColorCritical"",\s+_ => null,"),
            "Exactly the three status tones carry their own text colour; the category tones inherit the library's");
        Check(glyphTemplate.Contains("<ResourceDictionary x:Key=\\\"Default\\\">\" + InkBrush(ink) + \"</ResourceDictionary>")
            && glyphTemplate.Contains("<ResourceDictionary x:Key=\\\"Light\\\">\" + InkBrush(ink) + \"</ResourceDictionary>")
            && glyphTemplate.Contains("<ResourceDictionary x:Key=\\\"HighContrast\\\">\" + InkBrush(\"SystemColorWindowTextColor\") + \"</ResourceDictionary>")
            && glyphTemplate.Contains("\"<Grid.Resources><ResourceDictionary><ResourceDictionary.ThemeDictionaries>\""),
            "Status text is painted by a brush defined on the title template's own root, full strength in dark and light and window text in high contrast, so the softened outline brush never reaches it");
        Check(Occurrences(glyphTemplate, "+ color + \"") == 2,
            "Glyph and text both take the status text colour");
        Check(retitle.Contains("if (ink is not null && template is null)") && retitle.Contains("label.Resources = new ResourceDictionary();"),
            "If the status title template cannot be built the badge drops its overrides and keeps the library colours, rather than showing its text at outline strength");
        Check(Regex.IsMatch(Between(badgeAdapter, "internal static void SetTone(", "internal static void SetAccessibleName("), @"label\.Severity = Severity\(tone\);\s+Retitle\(label\);")
            && create.Contains("Retitle(label);") && Between(badgeAdapter, "internal static void SetGlyph(", "internal static void SetTone(").Contains("Retitle(label);"),
            "The title template is chosen again whenever the tone or the glyph changes, and when the badge is created");
        if (devWinUiTheme is not null && File.Exists(devWinUiTheme))
        {
            var library = File.ReadAllText(devWinUiTheme);
            Check(new[] { ("Success", "Success"), ("Warning", "Caution"), ("Error", "Critical") }.All(pair =>
                {
                    var state = Between(library, "<VisualState x:Name=\"Severity" + pair.Item1 + "\">", "</VisualState>");
                    return state.Contains("<Setter Target=\"SeverityBorder.BorderBrush\" Value=\"{ThemeResource SystemFillColor" + pair.Item2 + "Brush}\" />")
                        && state.Contains("<Setter Target=\"SeverityTitle.Foreground\" Value=\"{ThemeResource SystemFillColor" + pair.Item2 + "Brush}\" />")
                        && state.Contains("<Setter Target=\"SeverityBorder.Background\" Value=\"{ThemeResource SystemFillColor" + pair.Item2 + "BackgroundBrush}\" />");
                }),
                "The pinned DevWinUI still draws a status badge's outline and text from one shared brush and its fill from another, which is what the override relies on");
        }
        // Executed with the WinUI default colours: status text on its fill (unchanged by this row) stays readable.
        Check(new[] { (0x6CCB5F, 0x393D1B), (0xFCE100, 0x433519), (0xFF99A4, 0x442726), (0x0F7B0F, 0xDFF6DD), (0x9D5D00, 0xFFF4CE), (0xC42B1C, 0xFDE7E9) }
                .All(pair => BadgeContrast(pair.Item1, pair.Item2) >= 4.5),
            "Status badge text on its fill clears 4.5:1 in dark and light");

        // ---- D-14: the neutral badge uses the app's neutral fills, so it never sits darker than its card ----
        Check(neutralTone.Contains("x:Key=\\\"IssueLabelGrayBackgroundBrush\\\" Color=\\\"{ThemeResource ControlAltFillColorTertiary}\\\" />")
            && neutralTone.Contains("x:Key=\\\"IssueLabelGrayBorderBrush\\\" Color=\\\"{ThemeResource ControlStrokeColorDefault}\\\" />")
            && neutralTone.Contains("x:Key=\\\"IssueLabelGrayForegroundBrush\\\" Color=\\\"{ThemeResource TextFillColorSecondary}\\\" />")
            && Occurrences(neutralTone, "x:Key=") == 3 && !neutralTone.Contains("Opacity", StringComparison.Ordinal),
            "The neutral badge is the alt fill, the default control stroke and secondary text: translucent colours that sit on whatever the card surface is");
        Check(theme.Contains("\"muted\" => \"TextFillColorSecondaryBrush\""),
            "Secondary text is the colour the card already uses for muted text");
        // Executed with the WinUI default colours over the card surface (dark #2C2C2C, light #FFFFFF).
        var neutralDark = Over(0xFFFFFF, 0x0B / 255d, 0x2C2C2C); var neutralLight = Over(0x000000, 0x0F / 255d, 0xFFFFFF);
        Check(BadgeContrast(neutralDark, 0x000000) > BadgeContrast(0x2C2C2C, 0x000000) && BadgeContrast(0x212830, 0x000000) < BadgeContrast(0x2C2C2C, 0x000000),
            "In dark theme the neutral fill is lighter than the card, where the library grey (#212830) was darker than it");
        Check(BadgeContrast(Over(0xFFFFFF, 0xC5 / 255d, neutralDark), neutralDark) >= 4.5 && BadgeContrast(Over(0x000000, 0x9E / 255d, neutralLight), neutralLight) >= 4.5,
            "Neutral badge text on its fill over the card clears 4.5:1 in dark and light");

        // The library facts the adapter relies on, read from the locked package so an upgrade that changes them
        // fails here (the runner hands us its theme dictionary: tests/native-ui/run.ps1).
        require(devWinUiTheme is not null && File.Exists(devWinUiTheme), "The locked DevWinUI theme dictionary was not passed to the tests: " + (devWinUiTheme ?? "<null>"));
        if (devWinUiTheme is not null && File.Exists(devWinUiTheme))
        {
            var library = File.ReadAllText(devWinUiTheme);
            var presenters = Regex.Matches(library, @"<ContentPresenter\s+x:Name=""(SeverityTitle|LabelTitle)""[^>]*>").Select(match => match.Value).ToArray();
            Check(presenters.Length == 2 && presenters.All(presenter => presenter.Contains("Content=\"{TemplateBinding Title}\"") && presenter.Contains("ContentTemplate=\"{TemplateBinding TitleTemplate}\"")),
                "The pinned DevWinUI label shows its Title through TitleTemplate in both title presenters, which is where the glyph template goes");
            // The file concatenates several control dictionaries, each with its own Default/Light/HighContrast
            // blocks, so attribute every definition to the theme block that encloses it instead of counting.
            var themesByKey = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var currentTheme = "";
            foreach (var line in File.ReadLines(devWinUiTheme))
            {
                foreach (var theme3 in new[] { "Default", "Light", "HighContrast" })
                    if (line.Contains("<ResourceDictionary x:Key=\"" + theme3 + "\"", StringComparison.Ordinal)) currentTheme = theme3;
                var at = line.IndexOf("x:Key=\"IssueLabel", StringComparison.Ordinal);
                if (at < 0 || currentTheme.Length == 0) continue;
                var start = at + "x:Key=\"".Length; var end = line.IndexOf('"', start);
                if (end < 0) continue;
                var name = line[start..end];
                if (!themesByKey.TryGetValue(name, out var themes)) themesByKey[name] = themes = new(StringComparer.Ordinal);
                themes.Add(currentTheme);
            }
            var missing = new[] { "Gray", "Blue", "Purple", "Pink" }
                .SelectMany(tone => new[] { "Background", "Border", "Foreground" }.Select(role => "IssueLabel" + tone + role + "Brush"))
                .Where(key => !themesByKey.TryGetValue(key, out var themes) || !themes.SetEquals(new[] { "Default", "Light", "HighContrast" }))
                .Order(StringComparer.Ordinal).ToArray();
            Check(missing.Length == 0,
                "The pinned DevWinUI defines the twelve categorical tone keys (grey, blue, purple, pink by fill, ring, text) in its dark, light and high-contrast dictionaries"
                + (missing.Length == 0 ? "" : "; missing: " + string.Join(", ", missing)));
        }

        var toneMap = Between(theme, "internal static CommunityTextBadgeTone BadgeAdapterTone(string color) => BadgeTone(color) switch", "};");
        Check(toneMap.Contains("\"success\" => CommunityTextBadgeTone.Success") && toneMap.Contains("\"warning\" => CommunityTextBadgeTone.Caution")
            && toneMap.Contains("\"danger\" => CommunityTextBadgeTone.Critical") && toneMap.Contains("\"info\" => CommunityTextBadgeTone.Neutral")
            && toneMap.Contains("\"purple\" => CommunityTextBadgeTone.Purple") && toneMap.Contains("\"pink\" => CommunityTextBadgeTone.Pink")
            && toneMap.Contains("_ => CommunityTextBadgeTone.Neutral") && !toneMap.Contains("Attention", StringComparison.Ordinal),
            "The seven Native UI badge tones map onto the adapter: muted/unknown and info Neutral, success, warning Caution, danger Critical, purple, pink; none is the accent");
        Check(theme.Contains("private static string BadgeTone(string color) => color is \"info\" or \"success\" or \"warning\" or \"danger\" or \"purple\" or \"pink\" ? color : \"muted\";"),
            "Unknown badge colours still normalize to muted before the adapter sees them");
        Check(renderer.Contains("var key = path + \"#\" + node.StatementId + \":\" + node.TypeName; _seen.Add(key);"),
            "The structural-path cache key is untouched, so hosts keep their identity across a re-render");
        Check(partView.Contains("is not FrameworkElement { Tag: NativeUiTheme.PlaceholderTag }"),
            "The streaming placeholder host is reused across updates instead of being rebuilt");
        Check(partView.Contains("private void Compact() => _root.Class = NativeUiMetrics.Current.CardCompact;") && Regex.Matches(partView, @"(?<!void )\bCompact\(\);").Count == 2
            && Between(partView, "private void Error(string message)", "private void ClearRuntime()").Contains("Compact();"),
            "The notice and the placeholder are as wide as the narrowest card, so the error card cannot widen past a normal card");

        // ---- Colour roles (NativeUiTokens): the accent marks what is selected and the one main action, nothing else ----
        Check(NativeUiTokens.InfoText == "TextFillColorSecondaryBrush" && NativeUiTokens.InfoFill == "SystemFillColorNeutralBackgroundBrush"
            && NativeUiTokens.QuoteBar == "TextFillColorTertiaryBrush" && NativeUiTokens.SelectedStroke == "AccentFillColorDefaultBrush",
            "The roles are stock resources: info is secondary text on the neutral background, the quote bar is tertiary text, the border of a selected tile is the accent fill");
        Check(theme.Contains("\"info\" => NativeUiTokens.InfoText,") && theme.Contains("\"info\" => NativeUiTokens.InfoFill,") && Occurrences(theme, "\"info\" =>") == 3,
            "Text and background read \"info\" from the neutral roles, and the badge map is the theme's only other reading of it");
        var contentCases = Source(NativeUiFolder + "/NativeUiRenderer.Content.cs");
        Check(theme.Contains("internal static Brush Role(string resource, ElementTheme theme = ElementTheme.Default)")
            && components.Contains("private Brush RoleBrush(string resource) => NativeUiTheme.Role(resource, _root.ActualTheme);")
            && contentCases.Contains("quote.BorderBrush = RoleBrush(NativeUiTokens.QuoteBar);")
            && theme.Contains("(\"BorderBrush\", selected ? NativeUiTokens.SelectedStroke : \"CardStrokeColorDefaultBrush\")"),
            "The quote bar and the border of a selected radio tile are painted by role, in the card's theme");
        var paintedInfo = Folder(NativeUiFolder).Where(file => File.ReadAllText(file).Contains("Brush(\"info\"", StringComparison.Ordinal)).Select(Path.GetFileName).ToArray();
        Check(paintedInfo.Length == 0, "No file of the card renderer paints a part of its own with the colour token \"info\": " + string.Join(",", paintedInfo));

        // The chart palette is fixed and executed here: the first series is blue whatever the accent is.
        static int Rgb(string colour) => int.Parse(colour.AsSpan(3), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var chartLight = Enumerable.Range(0, NativeUiTokens.ChartSlots).Select(slot => NativeUiTokens.Chart(slot, light: true)).ToArray();
        var chartDark = Enumerable.Range(0, NativeUiTokens.ChartSlots).Select(slot => NativeUiTokens.Chart(slot, light: false)).ToArray();
        Check(NativeUiTokens.ChartSlots == 6 && chartLight.Concat(chartDark).All(colour => Regex.IsMatch(colour, "^#FF[0-9A-F]{6}$"))
            && chartLight.Distinct().Count() == 6 && chartDark.Distinct().Count() == 6,
            "The chart palette is six opaque colours for each theme, all different: " + string.Join(" ", chartLight) + " / " + string.Join(" ", chartDark));
        Check(chartLight[0] == "#FF0F6CBD" && chartDark[0] == "#FF479EF5", "The first series is the fixed blue in both themes");
        Check(NativeUiTokens.Chart(6, light: true) == chartLight[0] && NativeUiTokens.Chart(13, light: false) == chartDark[1] && NativeUiTokens.Chart(-1, light: false) == chartDark[5],
            "A seventh series starts the palette again, and an index below zero wraps instead of failing");
        Check(chartLight.All(colour => BadgeContrast(Rgb(colour), 0xFFFFFF) >= 3) && chartDark.All(colour => BadgeContrast(Rgb(colour), 0x2C2C2C) >= 3),
            "Every series colour is at least 3:1 against the card's fill in its theme (light #FFFFFF, dark #2C2C2C)");
        Check(theme.Contains("internal static Windows.UI.Color ChartColor(int index, ElementTheme theme) => Parse(NativeUiTokens.Chart(index, theme == ElementTheme.Light));")
            && theme.Contains("Color=\\\"\" + NativeUiTokens.Chart(i, light) + \"\\\" />\";")
            && !theme.Contains("LightPalette", StringComparison.Ordinal) && !theme.Contains("DarkPalette", StringComparison.Ordinal),
            "Chart series and the brushes of chart1 to chart6 read the one fixed palette; the theme keeps no second copy");
        var accentBrushes = Between(theme, "string Brushes(bool light)", "var contrast =");
        Check(Occurrences(accentBrushes, "Color(\"@accent\", light)") == 1 && accentBrushes.Contains("x:Key=\\\"NativeUiSelectionTintBrush\\\" Color=\\\"{ThemeResource \" + Color(\"@accent\", light) + \"}\\\" Opacity=\\\"0.07\\\""),
            "Of the card's own brushes only the selection wash follows the accent, at 7%");

        // ---- Type (NativeUiTokens): Windows' own ramp, a line exactly as high as its step, one strong weight ----
        static string StepText(NativeUiTokens.TypeStep step) => step.Style + " " + step.Size.ToString(CultureInfo.InvariantCulture) + "/" + step.Line.ToString(CultureInfo.InvariantCulture) + (step.Heading ? " heading" : "");
        var ramp = new[] { NativeUiTokens.Caption, NativeUiTokens.Body, NativeUiTokens.BodyStrong, NativeUiTokens.BodyLarge, NativeUiTokens.Subtitle, NativeUiTokens.Title, NativeUiTokens.TitleLarge };
        Check(string.Join("; ", ramp.Select(StepText)) == "CaptionTextBlockStyle 12/16; BodyTextBlockStyle 14/20; BodyStrongTextBlockStyle 14/20 heading; BodyLargeTextBlockStyle 18/24; "
            + "SubtitleTextBlockStyle 20/28 heading; TitleTextBlockStyle 28/36 heading; TitleLargeTextBlockStyle 40/52 heading" && ramp.All(step => step.Line % 4 == 0),
            "The type ramp is the stock one and every line height is on the 4 grid: " + string.Join("; ", ramp.Select(StepText)));
        Check(new[] { "", "md", "lg", "xl", "2xl", "3xl", "sm", "odd" }.Select(size => NativeUiTokens.TitleStep(size).Size).SequenceEqual(new[] { 20d, 20, 20, 28, 40, 40, 14, 20 })
            && new[] { "", "xs", "sm", "lg", "odd" }.Select(size => NativeUiTokens.TextStep(size).Size).SequenceEqual(new[] { 14d, 12, 12, 18, 14 })
            && new[] { "", "sm", "lg", "xl", "2xl", "3xl" }.All(size => NativeUiTokens.TitleStep(size).Heading) && new[] { "", "sm", "lg" }.All(size => !NativeUiTokens.TextStep(size).Heading),
            "A Title is 20/28 at md and lg alike, 28 at xl, 40 at 2xl and at 3xl (nothing larger fits a card), 14 strong at sm, and a heading at every size; Text is 14, 12 at xs and sm, 18 at lg");
        Check(theme.Contains("<Setter Property=\\\"LineStackingStrategy\\\" Value=\\\"BlockLineHeight\\\" />")
            && theme.Contains("text.LineStackingStrategy = HoldsElement(Prop(node, \"text\")) ? LineStackingStrategy.MaxHeight : LineStackingStrategy.BlockLineHeight;")
            && !theme.Contains("18d, 24d", StringComparison.Ordinal) && !theme.Contains("DisplayTextBlockStyle", StringComparison.Ordinal),
            "A line of text is exactly as high as its step; a Text that holds a control still grows to it; the 18/24 title and the 68 display size are gone");
        var dataSource = Source(NativeUiFolder + "/NativeUiRenderer.Data.cs"); var controlSource = Source(NativeUiFolder + "/NativeUiRenderer.Controls.cs");
        Check(theme.Contains("Typography.SetNumeralAlignment(text, tabular ? FontNumeralAlignment.Tabular : FontNumeralAlignment.Normal);")
            && !theme.Contains("Typography.SetNumeralAlignment(button", StringComparison.Ordinal)
            && dataSource.Contains("?? NativeUiComponentTheme.Text(\"\", tabular: true); text.Text = NativeUiTableLayout.CellText(value);")
            && controlSource.Contains("var timerRead = NativeUiComponentTheme.Text(\"\", tabular: true);")
            && Occurrences(contentCases, "NativeUiComponentTheme.Text(\"\", true, tabular: true)") == 2
            && theme.Contains("Typography.SetNumeralAlignment(parts.Value, FontNumeralAlignment.Tabular);")
            && theme.Contains("Typography.SetNumeralAlignment(input, number ? FontNumeralAlignment.Tabular : FontNumeralAlignment.Normal);"),
            "Numbers are tabular where they stand in a column (table cells, the timer, list markers, the slider's value, number inputs) and proportional in titles, running text and buttons");
        var mapSource = Source(NativeUiFolder + "/NativeUiRenderer.Map.cs");
        const double borderRoom = 8d / 3; // a border of 1 DIP is drawn two pixels wide at 150 %, above and below
        var textButton = NativeUiTokens.TextButtonPadding;
        Check(textButton == new NativeUiTokens.Inset(11, 3, 11, 5) && NativeUiTokens.ControlHeight == 32
            && textButton.Top + NativeUiTokens.Body.Line + textButton.Bottom + borderRoom < NativeUiTokens.ControlHeight
            && 1 + textButton.Top + (NativeUiTokens.ControlHeight - 2 - textButton.Top - textButton.Bottom - NativeUiTokens.Body.Line) / 2 + 4 * NativeUiTokens.Body.Line / 5 == 21
            && theme.Contains("button.Padding = new Thickness(inset.Left, inset.Top, inset.Right, inset.Bottom);") && theme.Contains("button.MinHeight = NativeUiTokens.ControlHeight;")
            && components.Contains("var trigger = new Button { Content = triggerContent }; NativeUiTheme.TextButton(trigger);")
            && mapSource.Contains("HorizontalAlignment = HorizontalAlignment.Stretch }; NativeUiTheme.TextButton(choose);"),
            "A stock button that holds a line of the ramp (the Popover's trigger, a place of the Map) is a control of 32 by its minimum height: padding 11,3,11,5 leaves room for a line of 20 and the border at any scale, and puts the baseline 21 below the top, where a stock button has its label's");
        static string StrongText(string? name) { var strong = NativeUiTokens.StrongOf(name); return strong.Name + " " + strong.Weight.ToString(CultureInfo.InvariantCulture) + " " + (strong.Family ?? "-"); }
        Check(NativeUiTokens.StrongFamily == "Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI"
            && StrongText("a") == "a 700 " + NativeUiTokens.StrongFamily && StrongText("b") == "b 600 " + NativeUiTokens.StrongFamily && StrongText("c") == "c 650 " + NativeUiTokens.StrongFamily
            && StrongText("regular") == "regular 400 -" && StrongText("stock") == "stock 600 -" && StrongText(" C ") == StrongText("c"),
            "The candidates for strong text are data: a bold, b semibold and c 650 with the family named (Windows 11's display face, Segoe UI where that is missing, the Chinese face by name), regular and stock without");
        Check(NativeUiTokens.StrongDefault == "a" && StrongText(null) == StrongText("a") && StrongText("") == StrongText("a") && StrongText("heavy") == StrongText("a"),
            "Without a name, or with an unknown one, strong text is the candidate that ships: bold, where Chinese and Latin are both drawn with a real bold face");
        Check(theme.Contains("NativeUiTokens.StrongOf(null);") && !theme.Contains("FC_NATIVE_UI_HEADING")
            && theme.Contains("AppFonts.GetSource(AppFontSlot.Body) == AppFontDefaults.BodyDefault ? _strongFace ??= new FontFamily(family) : null;")
            && theme.Contains("text.FontWeight = StrongWeight;") && theme.Contains("text.FontWeight = strong ? StrongWeight :") && theme.Contains("run.FontWeight = StrongWeight;")
            && Occurrences(theme, "FontWeights.SemiBold") == 1,
            "Headings, Text with weight semibold and inline bold share the one strong weight; its family is named only beside the app's default body font; the table header is the theme's only other semibold");

        // ---------------------------------------------------------------- Buttons (NativeUiTokens)
        static string SizeText(NativeUiTokens.ButtonSize size) => string.Join(" ", new[] { size.Height, size.Padding.Left, size.Padding.Top, size.Padding.Right, size.Padding.Bottom, size.Text.Size, size.Icon, size.IconGap }.Select(value => value.ToString(CultureInfo.InvariantCulture)));
        Check(SizeText(NativeUiTokens.ButtonSmall) == "24 8 2 8 3 12 12 6" && SizeText(NativeUiTokens.ButtonDefault) == "32 11 4 11 5 14 16 8"
            && SizeText(NativeUiTokens.ButtonLarge) == "40 16 8 16 9 14 16 8" && SizeText(NativeUiTokens.ButtonKey) == "40 4 8 4 9 14 16 8",
            "A button is 24, 32 or 40 high (sm, default, lg) and a key of a keypad 40; its text is 12 for sm and 14 else, its icon 12 for sm and 16 else");
        Check(new[] { NativeUiTokens.ButtonSmall, NativeUiTokens.ButtonDefault, NativeUiTokens.ButtonLarge, NativeUiTokens.ButtonKey }.All(size => size.Height % 4 == 0
                && size.Padding.Top + size.Text.Line + size.Padding.Bottom + borderRoom < size.Height && size.Padding.Bottom - size.Padding.Top == 1 && size.Padding.Left == size.Padding.Right),
            "A button's height is its minimum height: the padding leaves room under it for a whole line of the label's step and the border at any scale, and is one more below than above, which centres the label where the stock padding does");
        Check(NativeUiTokens.ButtonOf("sm") == NativeUiTokens.ButtonSmall && NativeUiTokens.ButtonOf("lg") == NativeUiTokens.ButtonLarge && NativeUiTokens.ButtonOf("") == NativeUiTokens.ButtonDefault
            && NativeUiTokens.ButtonOf("md") == NativeUiTokens.ButtonDefault && NativeUiTokens.ButtonOf("huge") == NativeUiTokens.ButtonDefault && NativeUiTokens.ButtonOf("", key: true) == NativeUiTokens.ButtonKey
            && NativeUiTokens.ButtonOf("sm", key: true) == NativeUiTokens.ButtonSmall && NativeUiTokens.ButtonOf("md", key: true) == NativeUiTokens.ButtonDefault,
            "The size a card names wins; without one a key of a keypad is 40 high and every other button the control height");
        static NativeUiElement Key(object? label, params (string Name, object? Value)[] props)
        { var all = new Dictionary<string, object?> { ["label"] = label }; foreach (var (name, value) in props) all[name] = value; return new NativeUiElement("Button", all); }
        static NativeUiElement Holder(string type, params object?[] children) => new(type, new Dictionary<string, object?> { ["children"] = children });
        Check(NativeUiTokens.Keypad(Holder("Grid", Key("M+"), Key("MR"), Key("存"), Key("归零"), Key(7d)))
            && NativeUiTokens.Keypad(Holder("Grid", new object?[] { Key("7"), Key("8") }, null, Key("÷")))
            && NativeUiTokens.Keypad(Holder("Grid", Key("\u2716\uFE0F"), Key("\U0001F9EE")))
            && NativeUiTokens.Keypad(Holder("Grid", Key("=", ("variant", "solid"), ("block", true)))),
            "A keypad is a Grid that holds nothing but Buttons with a label of one or two characters, whatever their variant; lists inside it count as their items and a character is a text element");
        Check(!NativeUiTokens.Keypad(Holder("Grid", Key("7"), Key("清空存储"))) && !NativeUiTokens.Keypad(Holder("Grid", Key("7"), Key("sin")))
            && !NativeUiTokens.Keypad(Holder("Grid", Key("7"), Key("8", ("size", "lg")))) && !NativeUiTokens.Keypad(Holder("Grid", Key("7"), Key("8", ("icon", "add"))))
            && !NativeUiTokens.Keypad(Holder("Grid", Key("7"), Holder("Row", Key("8")))) && !NativeUiTokens.Keypad(Holder("Grid", Key("7"), "8"))
            && !NativeUiTokens.Keypad(Holder("Grid", Key("7"), Key(""))) && !NativeUiTokens.Keypad(Holder("Grid")) && !NativeUiTokens.Keypad(new NativeUiElement("Grid", new Dictionary<string, object?>()))
            && !NativeUiTokens.Keypad(Holder("Row", Key("确定"), Key("取消"))) && !NativeUiTokens.Keypad(Holder("Col", Key("7"), Key("8"))),
            "One longer label, a size, an icon, anything that is not a Button, or no key at all, and a Grid is no keypad; a Row of 确定 and 取消 never is");
        var buttonCase = Between(theme, "internal static void Button(Button button, NativeUiElement node, bool key = false)", "private static (string Key, string Color, double Opacity)[] States(");
        Check(buttonCase.Contains("var variant = String(node, \"variant\") is { Length: > 0 } named ? named : \"outline\";")
            && buttonCase.Contains("button.Style = variant == \"solid\" ? Style(\"AccentButtonStyle\") : null;") && Occurrences(theme, "AccentButtonStyle") == 1,
            "A Button without a variant is the standard button, as an IconButton is; the accent style is drawn for solid alone");
        Check(buttonCase.Contains("var size = NativeUiTokens.ButtonOf(String(node, \"size\"), key);") && buttonCase.Contains("button.MinHeight = size.Height; button.FontSize = size.Text.Size;")
            && buttonCase.Contains("button.Padding = new Thickness(size.Padding.Left, size.Padding.Top, size.Padding.Right, size.Padding.Bottom);")
            && buttonCase.Contains("if (button.Content is FontIcon glyph) glyph.FontSize = size.Icon;") && buttonCase.Contains("panel.Spacing = size.IconGap;")
            && !buttonCase.Contains("SizeChanged") && !theme.Contains("Keycap") && !theme.Contains("ActualWidth * 0.8"),
            "The Button's height, padding, text and icon sizes come from the tokens, and nothing writes a button's height after its width");
        Check(renderer.Contains("NativeUiTheme.Button(button, node, InKeypad(key));") && controlSource.Contains("NativeUiTheme.Button(iconButton, node);")
            && components.Contains("if (_visuals.TryGetValue(key[..cut], out var above)) return NativeUiTokens.Keypad(above.Model);"),
            "A Button asks the model of the container above it whether it is a key of a keypad; an IconButton is never one");

        Console.WriteLine($"PASS native-ui core: airspace lease contract, InfoBar error card, monospace font route and card geometry; {checks} checks");
    }
}
