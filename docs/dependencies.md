# Dependency update policy and integration

Use maintained community packages and stable releases. Dependency upgrades do not authorize replacing controls or changing the application's Windows API contract.

- Toolchain (2026-12-15): .NET SDK **11.0.101** (`global.json`, `latestPatch`), runtime **11.0.1**; Windows SDK BuildTools 10.0.28000.3231 and MSIX tools 1.7.261201100.
- Keep `net11.0-windows10.0.26100.0`, the application's 19044 minimum, x64 RID and self-contained Windows App SDK deployment.
- Native UI (2026-12-23): server and C# port use MIT `@openuidev/lang-core` **1.4.1**. The embedded catalog is a byte-identical copy of opencode-qol's generated 57-component manifest. Named non-component `$defs` expand recursively with cycle protection, and component IDs follow the official AST; the regenerated parse/runtime/streaming oracle includes focused reference tests. No renderer, control or Windows API contract changes.
- CuaRuntime (2026-12-23): unmodified `deepseek-ai/deepseek-harness` `dsh-v0.3.0-rc.4`, commit `22a53e17f6b4c38096bfa655da76c46f2f9887b3` (MIT). The commit archive SHA-256 is `b4a3400e62d8b38111eb38ad40e02ca63d2f6802422ac725dac0e406ff4b3564`. Prepared explicitly as a separate `net48` / `win-x64` helper using the installed .NET SDK. Actual executable: `dsh-cua-windows.exe`. The complete publish payload and binding redirects are integrity-manifested and copied offline, never loaded into the app's .NET 11 assembly graph. See [cua-runtime.md](cua-runtime.md) and shipped `ThirdPartyNotices/CuaWindows.txt`.
- BrowserRuntime (2026-12-23): integrity-pinned Node 26.15.1 LTS, its archive-local npm 11.21.3 and Lighthouse 13.9.1. The clean production lock resolves 73 packages, including `ws` 8.23.2; `glob`, `minimatch` and `oxc-parser` are no longer dependencies of this upstream graph. Thus the old parser's optional platform bindings disappear with the parser, not through platform-specific lockfile pruning. If an upstream package introduces optional bindings again, retain all platforms in the lock, ship only applicable ones, and require applicable Windows x64 bindings.
- Node provenance (2026-12-23): the official `node-v26.15.1-win-x64.zip` SHA-256 is `d2547f11d5f9b9d227c73ae32ce7c47ea9acfdf1fe77421268909c5e0c37de1e`. Its extracted executable is pinned as `nodeExeSha256 = b1ace379282a421fdd144e7b4b6870bec23daba268f8919e3405b307d7c5500e`. The independently published `win-x64/node.exe` has the same bytes in this release, recorded independently as `nodeStandaloneExeSha256 = b1ace379282a421fdd144e7b4b6870bec23daba268f8919e3405b307d7c5500e`. Preparation verifies both official archive/standalone entries against `SHASUMS256.txt`, then verifies the ZIP and its extracted executable before using the archive-local Node/npm. The runtime manifest and focused tests retain all three hashes; no standalone substitution or verification bypass is used.
- Mermaid **13.0.0** is the unmodified npm full browser bundle, refreshed on 2026-12-23 after verifying the tarball integrity. Bundle SHA-256: `bf855332d909c8a5ec994c173e012110dea009ff1fc5d562cd736a76d4971bc5`; distribution SHA-256: `b53f1c4cf2da9c6c17fc1f09c47e5468a53df95b946bf971de53fcd675e0400f`. The [asset notice](../src/FluentCode/Assets/OpenCode/Mermaid/NOTICE.md) records the npm integrity and retained licences. The full bundle still exposes the browser global without ESM imports or workers. The unchanged adapter uses root `htmlLabels: false`; `tests/browser-runtime/mermaid.test.mjs` renders flowchart, sequence and class diagrams in light/dark through the actual adapter and CSP in isolated headless Chromium, checks PNG output, and rejects external requests or CSP violations.
- LaTeX uses the unmodified MathJax **3.2.2** `es5/tex-svg-full.js` (Apache-2.0; [asset notice](../src/FluentCode/Assets/OpenCode/Math/NOTICE.md)). npm tarball SHA-256: `1b9c0a1c44df864e915690558e72adb9cc5203360daefd385084ced3b6c64c09`; bundle SHA-256: `a4354ff94fd868aea0cc6eaaa79a57fda0588646fc46ee3700a349ee0a11cbe6`. In the strict-offline Chromium comparison, 3.2.2 rendered all 14 formulas without attempting a dynamic load. MathJax 4.1.3 `tex-svg.js` attempted a blob-backed worker during startup, which the renderer CSP denies. The isolated WebView2 worker serves only the three local runtime files. Existing Svg.Skia 3.2.1 and SkiaSharp 3.119.4 rasterize the SVG to native transcript images; no NuGet package was added.

## Direct stable package baseline (2026-12-23)

| Package | Version |
| --- | --- |
| Microsoft.WindowsAppSDK / Microsoft.WindowsAppSDK.WinUI | 2.7.2 |
| Microsoft.Windows.SDK.BuildTools | 10.0.28000.3231 |
| Microsoft.Windows.SDK.BuildTools.MSIX | 1.7.261201100 |
| System.Security.Cryptography.ProtectedData | 11.0.1 |
| System.Numerics.Tensors | 11.0.1 |
| Microsoft.Extensions.Logging | 11.0.1 |
| Markdig | 1.8.0 |
| HtmlSanitizer | 11.0.103 |
| AngleSharp | 1.11.3 |
| AngleSharp.Css | 1.6.1 |
| ExCSS | 4.3.2 |
| Microsoft.Web.WebView2 | 1.0.4402.50 |
| CommunityToolkit.Common | 8.4.2 |
| CommunityToolkit.WinUI.Animations / Controls.Segmented / Controls.SettingsControls | 8.3.261208 |
| NetTopologySuite.Features | 2.2.0 |
| LiveChartsCore.SkiaSharpView.WinUI | 2.2.0 |
| Mapsui.WinUI | 5.3.0 |
| WinUI.TableView | 1.5.2 |
| DevWinUI | 12.0.1 |
| Uno.Toolkit.WinUI | 11.0.1 |
| Net.Codecrete.QrCodeGenerator | 3.2.1 |
| Microsoft.Windows.CsWinRT (terminal library) | 2.3.1 |
| Microsoft.Windows.CsWin32 (terminal library) | 0.3.371 |
| WinUIEx (terminal library) | 2.9.3 |

Mapsui 5.3.0 marks `LabelStyle.CollisionDetection` obsolete because no renderer reads it. The map adapter no longer assigns that no-op property; marker layout, label styling and rendering behavior are unchanged.

The source-linked tool-presentation runner uses SDK 11's shipped Roslyn parser assemblies, whose `System.Runtime` reference is still `10.0.0.0`. Its .NET 11 compile explicitly allows only the expected CS1701 framework-reference unification (the same policy as the native runners); all other warnings remain errors, and the parser guards execute under the .NET 11 host.

The upgraded direct pins use the verified stable releases for this date; compatibility holds are recorded below. Restore all three tracked lockfiles with SDK **11.0.101** and `dotnet restore --force-evaluate` after changing package pins. The app, both terminal projects, CardProbe, RichEditPrototype and all headless runner SDK/reference-pack filters now target .NET 11.

`tests/opencode-event-sync/run.ps1` uses compatible upstream assets from the upgraded Markdig, HtmlSanitizer, AngleSharp and AngleSharp.Css pins, with SkiaSharp 3.119.4. These assets are consumed by the .NET 11 test host; they are not stale runtime/TFM pins.

## Windows App SDK 2.7.2

The app and patched terminal library use the 2.7.2 umbrella package. A split-only WinUI reference left older umbrella packages requested by stable Charts, Mapsui, Toolkit and the terminal beta in the graph. Their legacy targets duplicated the 2.x WinUI imports and broke the MSIX tools' `CustomBeforeMicrosoftCommonTargets` hook. The direct umbrella pin unifies those targets on 2.7.2. The independent CardProbe and RichEdit prototype use the smaller split `Microsoft.WindowsAppSDK.WinUI` 2.7.2 package. Keep their BuildTools and MSIX tool versions aligned with the app and terminal library.

App notifications, AppInstance and windowing compile against the new packages. Child-HWND terminal hosting is unchanged. Packaged publish and manifest checks are headless; installed activation, notification delivery, theme changes and window interaction require a user-approved desktop session.

## DevWinUI 12.0.1

`DevWinUI` brings `DevWinUI.Base` 12.0.1, build-only `DevWinUI.SourceGenerator` 11.3.0, and unchanged `Microsoft.Graphics.Win2D` 1.4.0. It now ships .NET 11 Windows assets. The 2026-12-22 release adds controls/localization and updates Generic.xaml; the used IssueLabel title/template/severity contract and ConfettiCannon/Shimmer APIs remain supported. No application controls or merge order are changed. Three controls are in use, each behind an adapter file, and a headless check keeps the vendor namespace out of every other C# file:

- `IssueLabel`, through `Controls/CommunityTextBadge.cs`: every badge in Native UI cards, with or without an icon. The label takes its text as a string and its look from a title template; an icon is part of that template, never an element assigned to the label.
- `ConfettiCannon`, through `Pages/OpenCode/NativeUi/NativeUiCommunityEffects.cs`: the Celebration burst.

- `Shimmer`, through the same effects file: the three bars of the streaming placeholder of a Native UI card, styled by `AppStreamingShimmerStyle` in `App.xaml`. With motion off or in high contrast the bars are plain Borders and no `Shimmer` is built: the control initializes its composition resources even when inactive, and its high-contrast background resource names a colour where a brush is needed.

Application dictionaries are merged in this order:

1. WinUI `XamlControlsResources`.
2. `ms-appx:///DevWinUI/Themes/Generic.xaml`.
3. `ms-appx:///CommunityToolkit.WinUI.Controls.SettingsControls/Themes/Generic.xaml`.
4. App tokens and existing application resources.

Later merged dictionaries win duplicate-key lookups. The Toolkit Generic dictionary merges the SettingsCard and SettingsExpander dictionaries. The original DevWinUI 10.9.1 PRI comparison found 48 shared identifiers, including the three standard theme dictionary names; that count is historical, not a remeasurement of 12.0.1. Loading the entire Toolkit dictionary after DevWinUI preserves the Toolkit definitions instead of copying selected values or relying on generic-theme fallback.

The MSIX check asserts this merge order, verifies both Generic XBFs in the primary PRI, and verifies the Win2D DLLs and harvested activation classes. These checks establish source/resource provenance and package completeness. Settings cards in Light, Dark and HighContrast, and application startup/resource initialization, still need visual/runtime verification on the desktop.

## Uno.Toolkit.WinUI 11.0.1 (one layout panel)

Used for one class: `Uno.Toolkit.UI.FlexPanel`, CSS flexbox computed by a C# port of the Yoga engine, wrapped as a WinUI `Panel`. It lays out the containers of Native UI cards (Col, Form, the content of a Card, Row, Box, Spacer). A panel paints nothing, so the package brings no look: cards stay Windows' own controls and resources.

- **Fence.** `Pages/OpenCode/NativeUi/Layout/NativeUiFlex.cs` is the only C# file that names an `Uno.` namespace; a headless check (`tests/fluent-motion`, next to the DevWinUI one) keeps it out of every other C# file and out of every XAML file.
- **Not used.** No Uno resource dictionary is merged into `App.xaml`, no style or control of the package is used, and the Toolkit's Material and Cupertino looks (`Uno.Toolkit.WinUI.Material`, `Uno.Toolkit.WinUI.Cupertino`, separate packages) are not referenced. The Toolkit is not a Fluent library; nothing of its appearance reaches the app.
- **Dependency graph.** `Uno.Toolkit.WinUI` and `Uno.Toolkit` 11.0.1, `Uno.WinUI` 7.0.29, and `Uno.Core.Extensions.{Collections, Disposables, Equality, Logging, Logging.Singleton}` 5.0.0 (Apache-2.0). The locked Microsoft.Extensions.Logging and DependencyInjection packages resolve to **11.0.1**; other framework-provided Extensions assemblies come from .NET 11. Their notices, with the package's own `THIRD-PARTY-NOTICES.md` for the Yoga port, ship as `ThirdPartyNotices/UnoToolkit.txt`.
- **Current baseline (2026-12-15).** The Uno packages request out-of-support `Microsoft.Extensions.*` 5.0.0 minima. The direct `Microsoft.Extensions.Logging` **11.0.1** pin and .NET 11 framework assets replace those old minima; the app calls none of them. `System.Security.Cryptography.ProtectedData` and `System.Numerics.Tensors` **11.0.1** supply .NET 11 assets.
- **Telemetry.** `UnoPlatformTelemetryOptOut` is set in the project. Nothing on today's import path reads it (the two imported build files of Uno.WinUI 7.0.29 and the Toolkit's targets do not); it is there for a version that does.
- **Why this panel.** WinUI and the CommunityToolkit have no flexbox panel. DevWinUI's `FlexPanel`, already in the app, measures each child once at the whole row and then gives it less, so a long text beside a button is cut. The card probe's `-FlexHarness` shows both side by side with a StackPanel (docs/testing.md).
- **On an upgrade.** The panel is new upstream (pull request #1639, 2026-09-10; the pinned build is commit `7fd0519`). Before changing the version: run the harness (`-FlexHarness`) at 100, 125, 150 and 175 %, the board and the fixtures with `-Resize`, and compare the element boxes with the version before; read the diff of `FlexPanel.cs` for changes to what it reads from a child (`Width`, `MinWidth`, `MaxWidth`, `Margin`) and to its arrange pass.

## CommunityToolkit.WinUI.Animations 8.3.261208

Used by one caller: the Native UI flashcard turn (`FlipEffect` in `src/FluentCode/Pages/OpenCode/NativeUi/NativeUiCommunityEffects.cs`). It calls `AnimationBuilder.RotationInDegrees` on the composition layer with `Start(UIElement, Action)`, which creates one scoped batch per leg and no Storyboard. The package is imported through a namespace alias, so its extension methods do not collide with DevWinUI's in that file.

Two constraints to keep when adding another caller:

- The composition layer takes the element's hand-off visual. WinUI then refuses the strict facade properties (`Scale`, `Rotation`, `Translation`, `CenterPoint` and their transitions) on that same element, and `FluentMotion.Animate`/`Settle` set those. An element is animated through one of the two, never both.
- The XAML layer builds a Storyboard per call. Do not use it for anything that lives in a virtualized list.

The order of a turn is decided by `NativeUiFlipDriver` in `NativeUiStyleMath.cs`, which has no WinUI dependency and is executed by the `native-ui` runner.

## Net.Codecrete.QrCodeGenerator 3.2.1

Encodes the pairing link shown by “连接其他设备”. MIT, no dependencies, `net6.0` and `netstandard2.0` assets, actively released (3.0.0 in May 2026, 3.2.1 in September 2026). The licence text ships as `licenses/qrcodegenerator-LICENSE.txt`.

QRCoder 1.8.1 was the other candidate. Its `net6.0` dependency group brings `System.Drawing.Common` 6.0.0 and `Microsoft.Win32.SystemEvents` 6.0.0, which the application graph does not otherwise contain.

Only `QrCode.EncodeText` and `QrCode.ToOutlines` are used. The application draws the outline polygons as one XAML path, so no bitmap, GDI+ or SVG code path is involved. The build confirms the assembly restores and publishes; whether a phone camera reads the rendered code still needs a desktop check.

## Vendored icon paths (no package)

- Issue and pull-request state glyphs on link chips (`Pages/OpenCode/OpenCodeLinkChipView.Status.cs`): seven 16 px Octicons outlines (`issue-opened`, `issue-closed`, `skip`, `git-pull-request`, `git-pull-request-draft`, `git-merge`, `git-pull-request-closed`), MIT, © GitHub, https://github.com/primer/octicons. Pinned to npm `@primer/octicons` **19.42.0**: on 2026-11-14 each vendored path was parsed and compared with `build/svg/<name>-16.svg` of that version, and all seven have the same sub-paths, segments and coordinates to within 0.004 px. The strings in the source are a minified rewrite, not the upstream text, so a text diff against upstream is expected. Re-vendor by comparing against the pinned version, then update the pin here and in the source comment.
- The GitHub mark in `Pages/OpenCode/OpenCodeLinkChipView.cs` does not match the `mark-github` outline shipped in 19.42.0 and is not covered by this pin.
- The GitLab and Codeberg marks in `Pages/OpenCode/OpenCodeLinkChipView.cs`: the Simple Icons outlines `icons/gitlab.svg` and `icons/codeberg.svg`, https://github.com/simple-icons/simple-icons, taken on 2026-11-16 at `develop` commit `17cd4ee07612198a1d8777a060d4100423762a8b`. The collection is CC0 1.0 Universal, so no licence text has to ship; the marks themselves remain trademarks of GitLab B.V. and Codeberg e.V. Both are drawn on a 24 px grid and scaled into the same 14×14 host as the other marks. The strings in the source are a re-spelling, not the upstream text: every segment carries its command letter, the first move is absolute and the doubled closing `zz` of the Codeberg file is written once, its three moves after a close are absolute (`ZM x y` in place of `Zm dx dy`: WinUI's parser leaves the pen at the last point after `Z`, SVG returns it to the figure's start, and the relative form drew the two lower stripes outside the circle), because that is the path grammar the other marks in this file already use in the running application and no WinUI geometry parser can be run in a headless test. The coordinates and the order of the segments are unchanged (GitLab: one figure, Codeberg: four figures that do not overlap, so the fill rule does not matter). Re-vendor by parsing both strings and comparing the absolute segments.

## Intentional holds (2026-12-15)

- `Uno.WinUI` remains at the `Uno.Toolkit.WinUI` 11.0.1 dependency-owned minimum 7.0.29. `Microsoft.Windows.AI.MachineLearning` resolves to the Windows App SDK 2.7.2 dependency-owned minimum **2.5.103**. Preserve these upstream minima without adding independent direct pins.
- SkiaSharp and its views/native-assets/HarfBuzz bindings resolve to 3.119.4. Stable LiveCharts 2.2.0 requests 3.119.2 and Mapsui WinUI 5.3.0 requests 3.119.4; retain their stable 3.x graphics ecosystem rather than independently forcing SkiaSharp 4.159.0.
- HarfBuzzSharp/native assets resolve to 8.3.1.5 (the legacy Linux asset remains 2.8.2.3). The Svg/ ShimSkiaSharp family stays at 3.2.1 and Topten.RichTextKit at 0.4.167 with the same graphics graph, rather than independently forcing the current 5.2.5 / 0.7.176 packages and their newer graphics ecosystem.
- `CI.Microsoft.Terminal.WinUI3.Unofficial` remains 1.0.20-beta.1: no stable exists, and the vendored ABI/hosting patches depend on that exact renderer build.
- `Microsoft.Windows.CsWinRT` **2.3.1** is retained because 3.0 is preview; `WinUI.TableView` **1.5.2** because 2.0 is preview; `Uno.Toolkit.WinUI` **11.0.1** because 11.1 is preview.
- MathJax **3.2.2** is retained because 4.1.3 attempts a blob-backed worker denied by the offline renderer CSP (see the comparison above).
- CommunityToolkit **8.3.261208**, Mapsui **5.3.0**, Mermaid **13.0.0** and Windows App SDK **2.7.2** are stable upgraded pins. Do not replace them with preview/alpha packages. The app targets SDK **11.0.101** and .NET 11.
- Read-only `.slim` source pins and historical gallery provenance are not shipped runtime packages. Changing them would modify protected reference inputs or invalidate the fixture baseline.
