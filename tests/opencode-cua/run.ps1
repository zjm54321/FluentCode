# Source-linked CUA core with real authenticated HTTP transport and inert native desktop boundary.
param([Parameter(Mandatory = $true)][string]$EvidenceRoot)
$ErrorActionPreference = 'Stop'
if (Test-Path $EvidenceRoot) { throw 'EvidenceRoot must be fresh.' }
New-Item -ItemType Directory -Path $EvidenceRoot | Out-Null
$output = (Resolve-Path $EvidenceRoot).ProviderPath
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).ProviderPath
$dotnet = (Get-Command dotnet.exe).Source
$root = Split-Path $dotnet
$sdk = Get-ChildItem (Join-Path $root 'sdk') -Directory | Where-Object Name -Like '11.*' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
$pack = Get-ChildItem (Join-Path $root 'packs/Microsoft.NETCore.App.Ref') -Directory | Where-Object Name -Like '11.*' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$sdk -or !$pack) { throw '.NET 11 SDK/reference pack required.' }
$sources = @(
    'OpenCodeRuntimeLog.cs', 'OpenCodeClient.cs', 'OpenCodeClient.Interactions.cs', 'OpenCodeClient.Agents.cs',
    'OpenCodeClient.SessionControls.cs', 'OpenCodeDtos.SessionControls.cs',
    'OpenCodeClient.Prompts.cs', 'OpenCodeClient.Attachments.cs', 'OpenCodeClient.Skills.cs', 'OpenCodeAttachment.cs', 'OpenCodeDtos.Commands.cs',
    'OpenCodeDesktopBridge.cs', 'OpenCodeClient.PluginRpc.cs', 'OpenCodeModelFavoritesRpc.cs',
    'OpenCodeDesktopBridgeGuidance.cs', 'OpenCodeServerProduct.cs', 'OpenCodeDtos.Capabilities.cs',
    'OpenCodeClient.BillionDiscovery.cs', 'OpenCodeDtos.BillionDiscovery.cs',
    'OpenCodeAuthenticationMode.cs', 'OpenCodeClientOptions.cs', 'OpenCodeSocketTransport.cs', 'OpenCodeConstants.cs', 'OpenCodeExceptions.cs',
    'OpenCodeJson.cs', 'OpenCodeInstructionNotice.cs', 'OpenCodeInstructionSource.cs',
    'OpenCodeClient.Projects.cs', 'OpenCodeDtos.Projects.cs', 'OpenCodeClient.Browser.cs', 'OpenCodeBrowserTransportErrors.cs',
    'OpenCodeDtos.Common.cs', 'OpenCodeDtos.Sessions.cs', 'OpenCodeDtos.Messages.cs',
    'OpenCodeDtos.Location.cs', 'OpenCodeDtos.Inbox.cs', 'OpenCodeDtos.Permissions.cs',
    'OpenCodeDtos.Forms.cs', 'OpenCodeDtos.Agents.cs', 'OpenCodeDtos.Models.cs'
) | ForEach-Object { Join-Path "$repo/src/FluentCode/Services/OpenCode" $_ }
$sources += @(
    'OpenCodeInteractionGate.cs', 'NotificationArgumentCodec.cs', 'NotificationInteractions.cs',
    'NotificationSource.cs', 'OpenCodeExecutionProjection.cs', 'OpenCodePageSource.cs'
) | ForEach-Object { Join-Path "$repo/src/FluentCode/Services/Notifications" $_ }
# Include the complete production CUA core, including OpenCodeCuaForegroundGuard.cs and OpenCodeCuaDisplayGuard.cs.
$sources += Get-ChildItem "$repo/src/FluentCode/Services/OpenCode/ComputerUse/*.cs" | Sort-Object FullName | ForEach-Object FullName
$sources += "$repo/src/FluentCode/Services/Configuration/AppDataPaths.cs"
$sources += "$repo/src/FluentCode/Services/OpenCode/OpenCodePeerAttachPacer.cs"
$sources += Get-ChildItem "$PSScriptRoot/*.cs" | Sort-Object FullName | ForEach-Object FullName
$assembly = Join-Path $output 'CuaTests.dll'
$arguments = @('/nologo', '/target:exe', '/langversion:latest', '/nullable:enable', '/warnaserror+', ('/out:"' + $assembly + '"'))
$arguments += Get-ChildItem (Join-Path $pack.FullName 'ref/net11.0/*.dll') | Sort-Object FullName | ForEach-Object { '/reference:"' + $_.FullName + '"' }
$arguments += $sources | ForEach-Object { '"' + $_ + '"' }
$rsp = Join-Path $output 'compile.rsp'
$arguments | Set-Content -Encoding UTF8 $rsp
'{"runtimeOptions":{"tfm":"net11.0","framework":{"name":"Microsoft.NETCore.App","version":"11.0.0"}}}' | Set-Content -Encoding UTF8 (Join-Path $output 'CuaTests.runtimeconfig.json')
& $dotnet exec (Join-Path $sdk.FullName 'Roslyn/bincore/csc.dll') "@$rsp" 2>&1 | Tee-Object -FilePath (Join-Path $output 'compile.log')
if ($LASTEXITCODE -ne 0) { throw "CUA focused compile failed: $LASTEXITCODE" }
& $dotnet $assembly $repo $output 2>&1 | Tee-Object -FilePath (Join-Path $output 'results.txt')
if ($LASTEXITCODE -ne 0) { throw "CUA focused tests failed: $LASTEXITCODE" }
Write-Output "PASS CUA wire/framing/policy/consent/staging/root-tab lifecycle; evidence $output"
