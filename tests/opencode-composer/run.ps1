# Offline production-linked CORE only. No restore, build, GUI, service or model.
param([string]$EvidenceRoot, [string]$SourceRoot)
$ErrorActionPreference = 'Stop'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
if ($SourceRoot) { $repo = (Resolve-Path $SourceRoot).Path }
$dotnet = (Get-Command dotnet.exe).Source
$dotnetRoot = Split-Path $dotnet
$sdk = Get-ChildItem (Join-Path $dotnetRoot 'sdk') -Directory | Where-Object Name -Like '11.*' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
$pack = Get-ChildItem (Join-Path $dotnetRoot 'packs/Microsoft.NETCore.App.Ref') -Directory | Where-Object Name -Like '11.*' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$sdk -or !$pack) { throw '.NET 11 SDK/reference pack required.' }
$base = [IO.Path]::GetTempPath()
if ($EvidenceRoot) { $base = $EvidenceRoot }
$output = Join-Path $base ('opencode-composer-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $output | Out-Null
$env:TEMP = Join-Path $output 'temp'
New-Item -ItemType Directory -Path $env:TEMP | Out-Null
$env:TMP = $env:TEMP
$assembly = Join-Path $output 'OpenCodeComposerTests.dll'
$arguments = @('/nologo', '/target:exe', '/langversion:latest', '/nullable:enable', '/warnaserror+', ('/out:"' + $assembly + '"'))
$references = @(Get-ChildItem (Join-Path $pack.FullName 'ref/net11.0/*.dll'))
$arguments += $references | ForEach-Object { '/reference:"' + $_.FullName + '"' }
$sources = @(Get-ChildItem "$repo/src/FluentCode/Services/OpenCode/*.cs" | Where-Object Name -NE 'OpenCodePairingService.cs')
$sources += Get-Item "$repo/src/FluentCode/Pages/OpenCode/OpenCodeComposerController.BrowserAttachments.cs"
$sources += Get-Item "$repo/src/FluentCode/Pages/OpenCode/OpenCodeComposerDocument.cs"
$sources += Get-Item "$repo/src/FluentCode/Pages/OpenCode/OpenCodeComposerNativeGeometry.cs"
$sources += Get-Item "$repo/tests/opencode-composer/NativeGeometry.cs"
$sources += Get-Item "$repo/tests/opencode-composer/DocumentModel.cs"
$sources += Get-Item "$repo/src/FluentCode/Pages/OpenCode/OpenCodeWorkingFamily.cs"
$sources += Get-Item "$repo/src/FluentCode/Pages/OpenCode/OpenCodeAccessibilityText.cs"
$sources += Get-Item "$repo/src/FluentCode/Pages/OpenCode/OpenCodeRightPanelPresentation.cs"
$sources += Get-Item "$repo/tests/opencode-composer/AccessibilityTests.cs"
# Exercise the real metadata render body without initializing visual styles or native WinUI.
$panelSource = [IO.File]::ReadAllText("$repo/src/FluentCode/Pages/OpenCode/OpenCodeRightPanelView.cs")
$panelRender = [regex]::Matches($panelSource, '(?ms)^    public void RenderSession\([^\r\n]*\)\r?\n    \{.*?^    \}')
if ($panelRender.Count -ne 1) { throw 'Missing/ambiguous production right-panel RenderSession.' }
$panelExtracted = Join-Path $output 'RightPanelAccessibility.Extracted.cs'
"using System;using FluentCode.Services.OpenCode;using Microsoft.UI.Xaml;using Microsoft.UI.Xaml.Controls;using Microsoft.UI.Xaml.Automation;namespace FluentCode.Pages.OpenCode;internal sealed partial class OpenCodeRightPanelView {`n" + $panelRender[0].Value + "`n}" | Set-Content -Encoding UTF8 $panelExtracted
$sources += Get-Item $panelExtracted
foreach ($name in @('OpenCodeComposerCharTriggers.cs', 'OpenCodeAgentMentionScope.cs', 'OpenCodeComposerComposition.cs', 'OpenCodeComposerContracts.cs', 'OpenCodeComposerController.cs', 'OpenCodeComposerController.Continuation.cs', 'OpenCodeComposerController.Slots.cs', 'OpenCodeComposerController.Chips.cs', 'OpenCodeLinkChipParser.cs', 'OpenCodeSessionLinkHost.cs', 'OpenCodeFaviconCache.cs', 'OpenCodeComposerEditorSync.cs', 'OpenCodeComposerViewLifetime.cs', 'OpenCodeComposerAttachmentLoader.cs', 'OpenCodeComposerInputPolicy.cs', 'OpenCodeComposerSplash.cs', 'OpenCodeSessionControlCoordinator.cs')) {
    $sources += Get-Item "$repo/src/FluentCode/Pages/OpenCode/$name"
}
foreach ($name in @('OpenCodeInteractionGate.cs', 'OpenCodePageSource.cs', 'OpenCodeExecutionProjection.cs', 'NotificationInteractions.cs', 'NotificationArgumentCodec.cs', 'NotificationActivationInfo.cs', 'NotificationSource.cs')) {
    $sources += Get-Item "$repo/src/FluentCode/Services/Notifications/$name"
}
$sources += Get-Item "$repo/src/FluentCode/Pages/OpenCode/OpenCodeSideQuestion.cs"
$sources += Get-Item "$repo/src/FluentCode/Pages/OpenCode/OpenCodeComposerController.PromptRecovery.cs"
$sources += Get-Item "$repo/tests/opencode-composer/PromptRecovery.cs"
$sources += Get-Item "$repo/src/FluentCode/Services/LinkChips/OpenCodeLinkStatusService.cs"
foreach ($name in @('Program.cs', 'SyncProtocol.cs', 'ImeComposition.cs', 'BuiltinFoundation.cs', 'ContinuationAdapter.cs', 'DraftSlots.cs', 'Splash.cs', 'PresentationResources.cs', 'SideQuestions.cs', 'CharTriggers.cs', 'LinkChips.cs', 'LinkStatus.cs', 'SessionLinks.cs', 'SessionChips.cs', 'SessionChipInput.cs', 'SessionLinkWindows.cs')) {
    $sources += Get-Item (Join-Path "$repo/tests/opencode-composer" $name)
}
$arguments += $sources | ForEach-Object { '"' + $_.FullName + '"' }
$rsp = Join-Path $output 'compile.rsp'
$arguments | Set-Content -Encoding UTF8 $rsp
'{"runtimeOptions":{"tfm":"net11.0","framework":{"name":"Microsoft.NETCore.App","version":"11.0.0"}}}' | Set-Content -Encoding UTF8 (Join-Path $output 'OpenCodeComposerTests.runtimeconfig.json')
$compiler = Join-Path $sdk.FullName 'Roslyn/bincore/csc.dll'
Write-Output "Evidence directory: $output"
& $dotnet exec $compiler "@$rsp" | Tee-Object -FilePath (Join-Path $output 'compile.txt')
if ($LASTEXITCODE -ne 0) { throw "Core compile failed: $LASTEXITCODE" }
$env:FC_SPLASH_REPO = $repo # Retained splash/character-trigger wiring checks read production sources.
& $dotnet $assembly | Tee-Object -FilePath (Join-Path $output 'results.txt')
if ($LASTEXITCODE -ne 0) { throw "Core tests failed: $LASTEXITCODE" }
