# Offline tests of the saved title-bar tabs and drag rectangles. Production code linked; no NuGet, client or WinUI.
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$dotnet = (Get-Command dotnet.exe).Source
$dotnetRoot = Split-Path $dotnet
$sdk = Get-ChildItem (Join-Path $dotnetRoot 'sdk') -Directory | Where-Object Name -Like '11.*' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
$referencePack = Get-ChildItem (Join-Path $dotnetRoot 'packs/Microsoft.NETCore.App.Ref') -Directory | Where-Object Name -Like '11.*' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$sdk -or !$referencePack) { throw '.NET 11 SDK/reference pack required.' }
$output = Join-Path ([IO.Path]::GetTempPath()) ('opencode-tabs-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $output | Out-Null
$production = @(
    (Join-Path "$repo/src/FluentCode/Services/OpenCode" 'OpenCodeSavedTabs.cs'),
    (Join-Path "$repo/src/FluentCode/Pages/OpenCode" 'OpenCodeSessionCatalogDepth.cs'),
    (Join-Path "$repo/src/FluentCode/Pages/OpenCode" 'OpenCodeAccessibilityText.cs'),
    (Join-Path "$repo/src/FluentCode/Pages/OpenCode" 'OpenCodeCommandPalette.cs'),
    (Join-Path "$repo/src/FluentCode/Pages" 'OpenCodePage.Accessibility.cs'),
    (Join-Path "$repo/src/FluentCode" 'TitleBarDragRegionCalculator.cs')
)
$testSources = @((Join-Path $PSScriptRoot 'Program.cs'), (Join-Path $PSScriptRoot 'TitleBarDragRegionCalculatorTests.cs'), (Join-Path $PSScriptRoot 'WindowAccessibilityTests.cs'), (Join-Path $PSScriptRoot 'CommandPaletteTests.cs'))
Write-Output "Evidence directory: $output"

$assembly = Join-Path $output 'OpenCodeTabsTests.dll'
$arguments = @('/nologo', '/target:exe', '/langversion:latest', '/nullable:enable', '/warnaserror+', ('/out:"' + $assembly + '"'))
$arguments += Get-ChildItem (Join-Path $referencePack.FullName 'ref/net11.0/*.dll') | ForEach-Object { '/reference:"' + $_.FullName + '"' }
$arguments += ($production + $testSources) | ForEach-Object { '"' + $_ + '"' }
$responseFile = Join-Path $output 'compile.rsp'
$arguments | Set-Content -Encoding UTF8 $responseFile
$runtime = Join-Path $output 'OpenCodeTabsTests.runtimeconfig.json'
'{"runtimeOptions":{"tfm":"net11.0","framework":{"name":"Microsoft.NETCore.App","version":"11.0.0"}}}' | Set-Content -Encoding UTF8 $runtime
$inputs = @($production + $testSources + @($PSCommandPath, $responseFile, $runtime, $dotnet, (Join-Path $sdk.FullName 'Roslyn/bincore/csc.dll')) + @(Get-ChildItem (Join-Path $referencePack.FullName 'ref/net11.0/*.dll')).FullName) | Sort-Object -Unique
Get-FileHash -LiteralPath $inputs -Algorithm SHA256 | Select-Object Path, Hash | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $output 'source-hashes-before.json')
& $dotnet exec (Join-Path $sdk.FullName 'Roslyn/bincore/csc.dll') "@$responseFile" 2>&1 | Tee-Object -FilePath (Join-Path $output 'compile.log')
if ($LASTEXITCODE -ne 0) { throw "Headless compilation failed: $LASTEXITCODE" }
Write-Output "Headless compilation passed (SDK $($sdk.Name); warnings treated as errors)."
$env:FC_TABS_REPO = $repo # Source contracts only; this runner never initializes WinUI.
& $dotnet $assembly 2>&1 | Tee-Object -FilePath (Join-Path $output 'test.log')
if ($LASTEXITCODE -ne 0) { throw "Headless tests failed: $LASTEXITCODE" }
Get-FileHash -LiteralPath $inputs -Algorithm SHA256 | Select-Object Path, Hash | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $output 'source-hashes.json')
if ([IO.File]::ReadAllText((Join-Path $output 'source-hashes-before.json')) -ne [IO.File]::ReadAllText((Join-Path $output 'source-hashes.json'))) { throw 'Saved-tab inputs changed during validation.' }

# The rename path links its actual page flow and source/gate/client. Only WinUI and unrelated page actors are doubles.
$tabsPath = Join-Path $repo 'src/FluentCode/Pages/OpenCodePage.Tabs.cs'
$tabs = [IO.File]::ReadAllText($tabsPath)
$entry = [regex]::Matches($tabs, '(?ms)^    private sealed class SessionTabEntry\([^\r\n]+\)\r?\n    \{.*?^    \}')
if ($entry.Count -ne 1) { throw 'Missing/ambiguous production SessionTabEntry.' }
$members = @($entry[0].Value)
foreach ($name in @('CreateSessionTabMenu', 'ApplySessionTabState', 'SetTabItemStatus', 'ActivateSessionTab',
    'RememberSessionTabForReconnect', 'TryResumeSessionTab')) {
    $match = [regex]::Matches($tabs, ('(?ms)^    private [^\r\n]*\b' + [regex]::Escape($name) + '\([^\r\n]*\)\r?\n    \{.*?^    \}'))
    if ($match.Count -ne 1) { throw "Missing/ambiguous production tab rename member: $name" }
    $members += $match[0].Value
}
$tabMembers = Join-Path $output 'TabRename.PageMembers.cs'
$rightMetadata = [IO.File]::ReadAllText("$repo/src/FluentCode/Pages/OpenCodePage.RightPanelMetadata.cs")
foreach ($name in @('RefreshRightPanelMetadata', 'OnRightPanelSessionMetadata')) {
    $match = [regex]::Matches($rightMetadata, ('(?ms)^    (?:private|partial) [^\r\n]*\b' + [regex]::Escape($name) + '\([^\r\n]*\)\r?\n    \{.*?^    \}'))
    if ($match.Count -ne 1) { throw "Missing/ambiguous right metadata member: $name" }
    $members += $match[0].Value
}
"using System; using System.Collections.Generic; using System.Globalization; using FluentCode.Services.OpenCode; using FluentCode.Pages.OpenCode; using Microsoft.UI.Xaml; using Microsoft.UI.Xaml.Automation; using Microsoft.UI.Xaml.Automation.Peers; using Microsoft.UI.Xaml.Controls; namespace FluentCode.Pages; public sealed partial class OpenCodePage {`n" +
    ($members -join "`n") + "`n}" | Set-Content -Encoding UTF8 $tabMembers
$renameSources = @((Get-ChildItem "$repo/src/FluentCode/Services/OpenCode/*.cs" | Where-Object Name -NE 'OpenCodePairingService.cs' | Sort-Object FullName).FullName)
$renameSources += @(Get-ChildItem "$repo/src/FluentCode/Models/*.cs" | ForEach-Object FullName)
$renameSources += Join-Path "$repo/src/FluentCode/Services/Appearance" 'AppFontSettings.cs'
foreach ($name in @('SettingsService.cs', 'ConfigurationJson.cs', 'ConfigurationExceptions.cs', 'AtomicFile.cs', 'AppDataPaths.cs', 'OpenCodePinnedSessions.cs')) {
    $renameSources += Join-Path "$repo/src/FluentCode/Services/Configuration" $name
}
$renameSources += Join-Path "$repo/src/FluentCode/Services/OpenCode/Connection" 'SshConnectionTarget.cs'
foreach ($name in @('OpenCodeInteractionGate.cs', 'OpenCodePageSource.cs', 'OpenCodeExecutionProjection.cs', 'NotificationInteractions.cs',
    'NotificationArgumentCodec.cs', 'NotificationActivationInfo.cs', 'NotificationSource.cs', 'AgentSwitchCoordinator.cs')) {
    $renameSources += Join-Path $repo "src/FluentCode/Services/Notifications/$name"
}
foreach ($relative in @('Pages/OpenCode/OpenCodeSessionControlCoordinator.cs', 'Pages/OpenCode/OpenCodeOperationRecoveryCopy.cs',
    'Pages/OpenCode/OpenCodeRightPanelPresentation.cs',
    'Pages/OpenCodePage.HomeActions.cs', 'Pages/OpenCodePage.TabRename.cs', 'Pages/OpenCodePage.SessionMetadataSync.cs')) {
    $renameSources += Join-Path "$repo/src/FluentCode" $relative
}
$renameSources += @($tabMembers, (Join-Path $PSScriptRoot 'TabRename.TestHost.cs'), (Join-Path $PSScriptRoot 'TabRenameTests.cs'))
$renameSources += @((Join-Path $PSScriptRoot 'SessionMetadata.TestHost.cs'), (Join-Path $PSScriptRoot 'SessionMetadataTests.cs'))
$renameAssembly = Join-Path $output 'OpenCodeTabRenameTests.dll'
$renameArguments = @('/nologo', '/target:exe', '/langversion:latest', '/nullable:enable', '/warnaserror+', ('/out:"' + $renameAssembly + '"'))
$renameArguments += Get-ChildItem (Join-Path $referencePack.FullName 'ref/net11.0/*.dll') | ForEach-Object { '/reference:"' + $_.FullName + '"' }
$renameArguments += $renameSources | ForEach-Object { '"' + $_ + '"' }
$renameRsp = Join-Path $output 'rename-compile.rsp'
$renameArguments | Set-Content -Encoding UTF8 $renameRsp
$renameRuntime = Join-Path $output 'OpenCodeTabRenameTests.runtimeconfig.json'
'{"runtimeOptions":{"tfm":"net11.0","framework":{"name":"Microsoft.NETCore.App","version":"11.0.0"}}}' | Set-Content -Encoding UTF8 $renameRuntime
$renameInputs = @($renameSources + @($tabsPath, $PSCommandPath, $renameRsp, $renameRuntime, $dotnet,
    (Join-Path $sdk.FullName 'Roslyn/bincore/csc.dll')) + @(Get-ChildItem (Join-Path $referencePack.FullName 'ref/net11.0/*.dll')).FullName) | Sort-Object -Unique
Get-FileHash -LiteralPath $renameInputs -Algorithm SHA256 | Select-Object Path, Hash | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $output 'rename-source-hashes-before.json')
& $dotnet exec (Join-Path $sdk.FullName 'Roslyn/bincore/csc.dll') "@$renameRsp" 2>&1 | Tee-Object -FilePath (Join-Path $output 'rename-compile.log')
if ($LASTEXITCODE -ne 0) { throw "Tab rename compilation failed: $LASTEXITCODE" }
& $dotnet $renameAssembly 2>&1 | Tee-Object -FilePath (Join-Path $output 'rename-test.log')
if ($LASTEXITCODE -ne 0) { throw "Tab rename tests failed: $LASTEXITCODE" }
Get-FileHash -LiteralPath $renameInputs -Algorithm SHA256 | Select-Object Path, Hash | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $output 'rename-source-hashes.json')
if ([IO.File]::ReadAllText((Join-Path $output 'rename-source-hashes-before.json')) -ne [IO.File]::ReadAllText((Join-Path $output 'rename-source-hashes.json'))) { throw 'Tab rename inputs changed during validation.' }
