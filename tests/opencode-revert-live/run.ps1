# Source-linked console host only: no restore, NuGet, application build, or window.
param(
    [Parameter(Mandatory = $true)][string]$EvidenceRoot,
    [Parameter(Mandatory = $true)][string]$BaseUrl,
    [Parameter(Mandatory = $true)][string]$PasswordFile,
    [Parameter(Mandatory = $true)][string]$Directory,
    [Parameter(Mandatory = $true)][string]$DirectoryUnc
)
$ErrorActionPreference = 'Stop'
$watch = [Diagnostics.Stopwatch]::StartNew()
$exitCode = 2
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).ProviderPath
$EvidenceRoot = [IO.Path]::GetFullPath($EvidenceRoot)
$artifacts = [IO.Path]::GetFullPath((Join-Path $repo 'artifacts')) + [IO.Path]::DirectorySeparatorChar
if (!$EvidenceRoot.StartsWith($artifacts, [StringComparison]::OrdinalIgnoreCase)) { throw 'Evidence must be inside this clone/artifacts.' }
if (Test-Path $EvidenceRoot) { throw 'Use a NEW evidence directory; previous results are immutable.' }
New-Item -ItemType Directory -Path $EvidenceRoot | Out-Null
try {
    $scratch = Join-Path $EvidenceRoot 'temp'
    New-Item -ItemType Directory -Path $scratch | Out-Null
    $env:TEMP = $scratch
    $env:TMP = $scratch
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    $env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
    $dotnet = (Get-Command dotnet.exe).Source
    $root = Split-Path $dotnet
    $sdk = Get-ChildItem (Join-Path $root 'sdk') -Directory | Where-Object Name -Like '10.*' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    $pack = Get-ChildItem (Join-Path $root 'packs/Microsoft.NETCore.App.Ref') -Directory | Where-Object Name -Like '10.*' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    if (!$sdk -or !$pack) { throw 'Cached .NET 10 SDK/reference pack required; no installation attempted.' }
    $compiler = Join-Path $sdk.FullName 'Roslyn/bincore/csc.dll'
    $refs = @(Get-ChildItem (Join-Path $pack.FullName 'ref/net10.0/*.dll') | Sort-Object FullName)
    $sources = @((Get-ChildItem "$repo/src/FluentCode/Services/OpenCode/*.cs" | Where-Object Name -NE 'OpenCodePairingService.cs' | Sort-Object FullName).FullName)
    foreach ($name in @('OpenCodeInteractionGate.cs', 'OpenCodePageSource.cs', 'OpenCodeExecutionProjection.cs', 'NotificationInteractions.cs', 'NotificationArgumentCodec.cs', 'NotificationActivationInfo.cs', 'NotificationSource.cs', 'AgentSwitchCoordinator.cs')) {
        $sources += Join-Path $repo "src/FluentCode/Services/Notifications/$name"
    }
    $sources += Join-Path $repo 'src/FluentCode/Pages/OpenCode/OpenCodeSessionControlCoordinator.cs'
    $sources += Join-Path $repo 'src/FluentCode/Pages/OpenCode/OpenCodeOperationRecoveryCopy.cs'
    $sources += Join-Path $PSScriptRoot 'LiveProgram.cs'
    $assembly = Join-Path $EvidenceRoot 'RevertLive.dll'
    $arguments = @('/nologo', '/target:exe', '/langversion:latest', '/nullable:enable', '/warnaserror+', ('/out:"' + $assembly + '"'))
    $arguments += $refs | ForEach-Object { '/reference:"' + $_.FullName + '"' }
    $arguments += $sources | ForEach-Object { '"' + $_ + '"' }
    $rsp = Join-Path $EvidenceRoot 'compile.rsp'
    $arguments | Set-Content -Encoding UTF8 $rsp
    Write-Output "Compiler: $compiler; refs: $($pack.FullName)"
    & $dotnet exec $compiler "@$rsp" 2>&1 | Tee-Object -FilePath (Join-Path $EvidenceRoot 'compile.txt')
    if ($LASTEXITCODE -ne 0) { throw "Compile failed: $LASTEXITCODE" }
    '{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}' | Set-Content -Encoding UTF8 (Join-Path $EvidenceRoot 'RevertLive.runtimeconfig.json')
    & $dotnet $assembly '--evidence' $EvidenceRoot '--base-url' $BaseUrl '--password-file' $PasswordFile '--directory' $Directory '--directory-unc' $DirectoryUnc 2>&1 | Tee-Object -FilePath (Join-Path $EvidenceRoot 'results.txt')
    $exitCode = $LASTEXITCODE
} catch {
    # These errors contain only toolchain paths/status; the password is never loaded in PowerShell.
    Write-Output "STOP Windows harness: $($_.Exception.Message)"
} finally {
    $watch.Stop()
    $seconds = [Math]::Round($watch.Elapsed.TotalSeconds, 3)
    @{ exit = $exitCode; locked_seconds = $seconds } | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $EvidenceRoot 'windows-run.json')
    Write-Output "LOCKED_SECONDS=$seconds"
    Write-Output "WINDOWS_EXIT=$exitCode"
    Write-Output "Evidence directory: $EvidenceRoot"
}
exit $exitCode
