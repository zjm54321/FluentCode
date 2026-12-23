param([Parameter(Mandatory=$true)][string]$EvidenceRoot)
$ErrorActionPreference='Stop'
$repo=(Resolve-Path (Join-Path $PSScriptRoot '../..')).ProviderPath
$dotnet=(Get-Command dotnet.exe).Source;$root=Split-Path $dotnet
$sdk=Get-ChildItem "$root/sdk" -Directory|Where-Object Name -Like '11.*'|Sort-Object {[version]$_.Name} -Descending|Select-Object -First 1
$pack=Get-ChildItem "$root/packs/Microsoft.NETCore.App.Ref" -Directory|Where-Object Name -Like '11.*'|Sort-Object {[version]$_.Name} -Descending|Select-Object -First 1
if(!$sdk -or !$pack){throw '.NET 11 required.'}
New-Item -ItemType Directory -Path $EvidenceRoot|Out-Null
$sources=@('OpenCodeBrowserContracts.cs','OpenCodeBrowserPolicy.cs','OpenCodeBrowserNavigation.cs','OpenCodeBrowserInput.cs','OpenCodeBrowserSnapshot.cs','OpenCodeBrowserText.cs','OpenCodeBrowserGeometry.cs','OpenCodeBrowserFrames.cs','OpenCodeBrowserFrameGeometry.cs','OpenCodeBrowserInspection.cs','OpenCodeBrowserProfileAnalysis.cs','OpenCodeBrowserSelectionPolicy.cs')|ForEach-Object{"$repo/src/FluentCode/Services/OpenCode/Browser/$_"}
$sources+="$PSScriptRoot/SelectionTests.cs"
$sources+="$PSScriptRoot/FrameTests.cs"
@('OpenCodeBrowserPeerManager.cs','OpenCodeBrowserPeer.cs','OpenCodeBrowserPeerBinding.cs','OpenCodeBrowserEventFeed.cs','OpenCodeBrowserAttachmentLease.cs')|ForEach-Object{$sources+="$repo/src/FluentCode/Services/OpenCode/Browser/$_"}
$sources+="$repo/src/FluentCode/Pages/OpenCodePage.BrowserPeer.cs"
$sources+="$repo/src/FluentCode/Pages/OpenCodePage.BrowserChildren.cs"
$sources+="$PSScriptRoot/ChildPeerHost.cs"
$sources+="$PSScriptRoot/ChildPeerTests.cs"
$sources+="$repo/src/FluentCode/Services/OpenCode/OpenCodeRuntimeLog.cs"
$sources+="$repo/src/FluentCode/Services/OpenCode/OpenCodePeerAttachPacer.cs"
$sources+="$repo/src/FluentCode/Services/OpenCode/OpenCodeBrowserTransportErrors.cs"
$transport=[IO.File]::ReadAllText("$repo/src/FluentCode/Services/OpenCode/OpenCodeClient.Browser.cs")
$rpcException=Join-Path $EvidenceRoot 'BrowserRpcException.cs'
"namespace FluentCode.Services.OpenCode;`n" + $transport.Substring($transport.IndexOf('public sealed class OpenCodeBrowserRpcException')) |
    Set-Content -Encoding UTF8 $rpcException
$sources+=$rpcException
$sources+="$repo/src/FluentCode/Pages/OpenCode/OpenCodeBrowserOverlayLayout.cs"
$sources+="$repo/src/FluentCode/Pages/OpenCode/OpenCodeBrowserSelectionScript.cs"
$sources+="$repo/src/FluentCode/Pages/OpenCode/OpenCodeBrowserSelectionViewport.cs"
$sources+="$PSScriptRoot/Program.cs"
$lifetimeMembers = @()
foreach ($group in @(
    @{ File = 'Services/OpenCode/Browser/OpenCodeBrowserWorkspace.cs'; Class = 'internal static partial class BrowserMoveProbe'; Names = @('Move', 'DetachSurface') },
    @{ File = 'Pages/OpenCode/OpenCodeWorkingIndicator.cs'; Class = 'internal sealed partial class IndicatorVisibilityProbe'; Names = @('WatchVisibility', 'AncestorsVisible', 'UnwatchVisibility') })) {
    $source = [IO.File]::ReadAllText("$repo/src/FluentCode/$($group.File)")
    $methods = foreach ($name in $group.Names) {
        $matches = [regex]::Matches($source, "(?ms)^    private [^\r\n]*\b$name\(.*?^    \}\r?$")
        if ($matches.Count -ne 1) { throw "Missing/ambiguous native lifetime method: $name" }
        $matches[0].Value
    }
    $lifetimeMembers += "$($group.Class) {`n" + ($methods -join "`n") + "`n}"
}
$lifetimeSource = Join-Path $EvidenceRoot 'NativeLifetimeMembers.cs'
"using System; using System.Runtime.InteropServices; using Microsoft.UI.Xaml; using Microsoft.UI.Xaml.Controls; using Microsoft.UI.Xaml.Media;`n" +
    ($lifetimeMembers -join "`n") | Set-Content -Encoding UTF8 $lifetimeSource
$sources += @($lifetimeSource, "$PSScriptRoot/NativeLifetime.TestHost.cs")
$dll=Join-Path $EvidenceRoot 'BrowserEngineTests.dll';$rsp=Join-Path $EvidenceRoot 'compile.rsp'
$refs=@(Get-ChildItem "$($pack.FullName)/ref/net11.0/*.dll"|ForEach-Object FullName)
$args2=@('/nologo','/target:exe','/langversion:latest','/nullable:enable','/warnaserror+',('/out:"'+$dll+'"'))
$args2+=$refs|ForEach-Object{'/reference:"'+$_+'"'};$args2+=$sources|ForEach-Object{'"'+$_+'"'};$args2|Set-Content -Encoding UTF8 $rsp
$compiler=Join-Path $sdk.FullName 'Roslyn/bincore/csc.dll'
& $dotnet exec $compiler "@$rsp" 2>&1|Tee-Object -FilePath (Join-Path $EvidenceRoot 'compile.txt');if($LASTEXITCODE -ne 0){throw "Browser engine compile failed: $LASTEXITCODE"}
'{"runtimeOptions":{"tfm":"net11.0","framework":{"name":"Microsoft.NETCore.App","version":"11.0.0"}}}'|Set-Content -Encoding UTF8 (Join-Path $EvidenceRoot 'BrowserEngineTests.runtimeconfig.json')
& $dotnet $dll $repo 2>&1|Tee-Object -FilePath (Join-Path $EvidenceRoot 'results.txt');if($LASTEXITCODE -ne 0){throw "Browser engine tests failed: $LASTEXITCODE"}
Write-Output "PASS source-linked browser policy/input/snapshot/capture analysis; evidence $EvidenceRoot"
