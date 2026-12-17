# Real production OpenCodePage.ViewAcknowledgement.cs + real OpenCodePageSource / message DTOs /
# OpenCodeExecutionStateReader; only the WinUI/XAML page surface and the App glue are stubbed by the
# test host. Same headless .NET 11 pattern as tests/message-pagination; no restore, UI, or new
# dependencies, no live HTTP.
param([string]$EvidenceRoot = '')
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$dotnet = (Get-Command dotnet.exe).Source
$dotnetRoot = Split-Path $dotnet
$sdk = Get-ChildItem (Join-Path $dotnetRoot 'sdk') -Directory | Where-Object Name -Like '11.*' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
$referencePack = Get-ChildItem (Join-Path $dotnetRoot 'packs/Microsoft.NETCore.App.Ref') -Directory | Where-Object Name -Like '11.*' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$sdk -or !$referencePack) { throw '.NET 11 SDK/reference pack required.' }
$output = if ($EvidenceRoot) { $EvidenceRoot } else { Join-Path ([IO.Path]::GetTempPath()) ('opencode-view-ack-' + [guid]::NewGuid().ToString('N')) }
New-Item -ItemType Directory -Path $output | Out-Null
$assembly = Join-Path $output 'ViewAckTests.dll'
$arguments = @('/nologo', '/target:exe', '/langversion:latest', '/nullable:enable', '/warnaserror+', ('/out:"' + $assembly + '"'))
$arguments += Get-ChildItem (Join-Path $referencePack.FullName 'ref/net11.0/*.dll') | ForEach-Object { '/reference:"' + $_.FullName + '"' }
# Compile against the real Windows enum; startup policy tests never request/disable an OS task.
$arguments += '/nowarn:1701,1702'
$windows = Join-Path $env:USERPROFILE '.nuget/packages/microsoft.windows.sdk.net.ref/10.0.28000.87/lib/net9.0'
foreach ($name in @('Microsoft.Windows.SDK.NET.dll', 'WinRT.Runtime.dll')) {
    $reference = Join-Path $windows $name
    $arguments += '/reference:"' + $reference + '"'
    Copy-Item -LiteralPath $reference -Destination $output
}
foreach ($name in @('BackgroundWindowLifetime.cs', 'WindowsStartupTaskService.cs')) {
    $arguments += '"' + (Join-Path $repo "src/FluentCode/Services/Background/$name") + '"'
}
# Full production OpenCode transport (all partials) minus the unrelated pairing service; real source/DTOs/reader.
$arguments += Get-ChildItem (Join-Path $repo 'src/FluentCode/Services/OpenCode/*.cs') | Where-Object Name -NE 'OpenCodePairingService.cs' | ForEach-Object { '"' + $_.FullName + '"' }
foreach ($name in @('OpenCodeInteractionGate.cs', 'OpenCodePageSource.cs', 'OpenCodeExecutionProjection.cs', 'NotificationInteractions.cs', 'NotificationArgumentCodec.cs', 'NotificationActivationInfo.cs', 'NotificationSource.cs')) {
    $arguments += '"' + (Join-Path $repo "src/FluentCode/Services/Notifications/$name") + '"'
}
$arguments += '"' + (Join-Path $repo 'src/FluentCode/Pages/OpenCode/OpenCodeSessionTracking.cs') + '"'
$arguments += '"' + (Join-Path $repo 'src/FluentCode/Pages/OpenCodePage.ViewAcknowledgement.cs') + '"'
foreach ($name in @('OpenCodePage.ViewVisibility.cs', 'OpenCodePage.MessageBinding.cs', 'OpenCodePage.MessagePagination.cs', 'OpenCodePage.Foreground.cs')) {
    $arguments += '"' + (Join-Path $repo "src/FluentCode/Pages/$name") + '"'
}
$pagePath = Join-Path $repo 'src/FluentCode/Pages/OpenCodePage.xaml.cs'
$builtinPath = Join-Path $repo 'src/FluentCode/Pages/OpenCodePage.BuiltinActions.cs'
$members = foreach ($pair in @(@($pagePath, 'CreateOperationToken'), @($pagePath, 'OrderMessages'), @($pagePath, 'IsScrollContextCurrent'), @($builtinPath, 'ResetAcceptedHistoryProjection'))) {
    $text = [IO.File]::ReadAllText($pair[0])
    $matches = [regex]::Matches($text, ('(?m)^    private [^\r\n]*\b' + $pair[1] + '\('))
    if ($matches.Count -ne 1) { throw "Missing/ambiguous member $($pair[1])" }
    $start = $matches[0].Index
    $opening = $text.IndexOf('{', $start); $arrow = $text.IndexOf('=>', $start)
    $block = if ($opening -ge 0 -and ($arrow -lt 0 -or $opening -lt $arrow)) {
        [regex]::Match($text.Substring($start), '(?ms)\A.*?^    \}\r?$')
    } else { [regex]::Match($text.Substring($start), '(?ms)\A.*?=>[^;]*;') }
    if (!$block.Success) { throw "Missing member body $($pair[1])" }
    $block.Value
}
$generated = Join-Path $output 'PageMembers.cs'
'using System; using System.Collections.Generic; using System.Threading; using FluentCode.Services.OpenCode; using FluentCode.Services.Notifications; namespace FluentCode.Pages; public sealed partial class OpenCodePage {' + "`n" + ($members -join "`n") + "`n}" | Set-Content -Encoding UTF8 $generated
$arguments += '"' + $generated + '"'
# Link the real shell truth table and terminal-task gate; only window/clock/App side effects are inert.
$shellMembers = foreach ($pair in @(
    @((Join-Path $repo 'src/FluentCode/MainWindow.OpenCode.cs'), 'ShellWindow_VisibilityChanged'),
    @((Join-Path $repo 'src/FluentCode/MainWindow.OpenCode.cs'), 'UpdateOpenCodeWindowVisibility'),
    @((Join-Path $repo 'src/FluentCode/MainWindow.OpenCode.cs'), 'PushOpenCodeWindowVisibility'),
    @((Join-Path $repo 'src/FluentCode/MainWindow.OpenCode.cs'), 'PushOpenCodeWindowActivation'),
    @((Join-Path $repo 'src/FluentCode/MainWindow.Taskbar.cs'), 'AcknowledgeTerminalTasksWhenVisible'))) {
    $text = [IO.File]::ReadAllText($pair[0])
    $matches = [regex]::Matches($text, ('(?m)^    private [^\r\n]*\b' + $pair[1] + '\('))
    if ($matches.Count -ne 1) { throw "Missing/ambiguous shell member $($pair[1])" }
    $block = [regex]::Match($text.Substring($matches[0].Index), '(?ms)\A.*?^    \}\r?$')
    if (!$block.Success) { throw "Missing shell member body $($pair[1])" }
    $block.Value
}
$shellGenerated = Join-Path $output 'ShellMembers.cs'
'using System; using System.Linq; using Microsoft.UI.Xaml; using Microsoft.UI.Windowing; namespace FluentCode; public sealed partial class MainWindow {' + "`n" + ($shellMembers -join "`n") + "`n}" | Set-Content -Encoding UTF8 $shellGenerated
$arguments += '"' + $shellGenerated + '"'
$arguments += Get-ChildItem (Join-Path $PSScriptRoot '*.cs') | ForEach-Object { '"' + $_.FullName + '"' }
$responseFile = Join-Path $output 'compile.rsp'
$arguments | Set-Content -Encoding UTF8 $responseFile
$runtime = Join-Path $output 'ViewAckTests.runtimeconfig.json'
'{"runtimeOptions":{"tfm":"net11.0","framework":{"name":"Microsoft.NETCore.App","version":"11.0.0"}}}' | Set-Content -Encoding UTF8 $runtime
& $dotnet exec (Join-Path $sdk.FullName 'Roslyn/bincore/csc.dll') "@$responseFile" 2>&1 | Tee-Object -FilePath (Join-Path $output 'compile.log')
if ($LASTEXITCODE -ne 0) { throw "Headless compilation failed: $LASTEXITCODE" }
Write-Output 'Headless compilation passed (warnings treated as errors).'
& $dotnet $assembly 2>&1 | Tee-Object -FilePath (Join-Path $output 'tests.log')
if ($LASTEXITCODE -ne 0) { throw "Headless tests failed: $LASTEXITCODE" }
Write-Output "Evidence directory: $output"
