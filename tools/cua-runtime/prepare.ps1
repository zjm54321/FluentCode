[CmdletBinding()]
param(
    # Optional Git checkout; git archive exports only the exact pinned commit.
    [string]$UpstreamSourceDir,
    [string]$DotNetPath = 'dotnet.exe'
)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT' -or ![Environment]::Is64BitOperatingSystem) { throw 'CUA runtime preparation requires Windows x64.' }
. (Join-Path $PSScriptRoot 'runtime.ps1')
$versions = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'runtime-versions.json') -Raw | ConvertFrom-Json
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$destination = Join-Path $PSScriptRoot 'dist\win-x64'
$work = Join-Path $root ('artifacts\cua-runtime-prepare-' + [guid]::NewGuid().ToString('N'))
$payload = Join-Path $work 'payload'
$oldProgress = $ProgressPreference
try {
    $ProgressPreference = 'SilentlyContinue'
    New-Item -ItemType Directory -Path $work | Out-Null
    $archive = Join-Path $work 'upstream.zip'
    $extract = Join-Path $work 'source'
    if ($UpstreamSourceDir) {
        $checkout = (Resolve-Path -LiteralPath $UpstreamSourceDir).Path
        $commit = & git.exe -C $checkout rev-parse HEAD
        if ($LASTEXITCODE -ne 0 -or $commit -cne $versions.upstreamCommit) { throw 'UpstreamSourceDir must be a Git checkout at the pinned upstream commit.' }
        & git.exe -C $checkout archive --format=zip "--output=$archive" $versions.upstreamCommit
        if ($LASTEXITCODE -ne 0) { throw 'Could not export the pinned upstream commit.' }
        Expand-Archive -LiteralPath $archive -DestinationPath $extract
        $source = $extract
    } else {
        $url = "https://codeload.github.com/$($versions.upstreamRepo)/zip/$($versions.upstreamCommit)"
        Invoke-WebRequest -Uri $url -OutFile $archive
        if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant() -cne $versions.upstreamArchiveSha256) {
            throw 'Pinned upstream commit archive SHA-256 verification failed.'
        }
        Expand-Archive -LiteralPath $archive -DestinationPath $extract
        $source = Join-Path $extract ('deepseek-harness-' + $versions.upstreamCommit)
    }
    $package = Join-Path $source $versions.packagePath
    $packageJson = Get-Content -Raw -LiteralPath (Join-Path $package 'package.json') | ConvertFrom-Json
    if ($packageJson.version -cne '0.3.0-rc.2') { throw 'Pinned CUA package version mismatch.' }
    $project = Join-Path $package 'native\entry\CuaWindows.csproj'
    [xml]$projectXml = Get-Content -Raw -LiteralPath $project
    if ($projectXml.Project.PropertyGroup.AssemblyName + '.exe' -cne $versions.helperExe `
        -or $projectXml.Project.PropertyGroup.TargetFramework -cne $versions.targetFramework) { throw 'Pinned helper output/framework mismatch.' }
    $license = Join-Path $source 'LICENSE'
    if ((Get-Content -LiteralPath $license -Raw) -notmatch 'MIT License[\r\n]+[\r\n]+Copyright \(c\) 2026 DeepSeek') { throw 'Pinned upstream MIT license mismatch.' }
    # Build in a new isolated source tree and an empty publish directory, never over old DLLs.
    New-Item -ItemType Directory -Path $payload | Out-Null
    Push-Location $source
    try {
        $sdk = & $DotNetPath --version
        if ($LASTEXITCODE -ne 0) { throw 'The installed .NET SDK is unavailable.' }
        & $DotNetPath publish $project --configuration Release --framework $versions.targetFramework `
            --runtime $versions.runtimeId --output $payload --verbosity minimal `
            -p:RestoreLockedMode=true -p:NuGetAudit=false -p:DebugType=None -p:DebugSymbols=false
        if ($LASTEXITCODE -ne 0) { throw "Pinned net48 helper publish failed (exit $LASTEXITCODE)." }
    } finally { Pop-Location }
    Copy-Item -LiteralPath (Join-Path $package 'native\protocol.schema.json') -Destination $payload
    Copy-Item -LiteralPath $license -Destination $payload
    $files = @(Get-ChildItem -LiteralPath $payload -Recurse -File -Force | Sort-Object FullName | ForEach-Object {
        [ordered]@{
            path = [IO.Path]::GetRelativePath($payload, $_.FullName).Replace('\', '/')
            sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
            bytes = $_.Length
        }
    })
    $manifest = [ordered]@{ schemaVersion = 1 }
    foreach ($key in @('upstreamRepo', 'upstreamCommit', 'upstreamTag', 'helperExe', 'runtimeId', 'targetFramework', 'license')) { $manifest[$key] = $versions.$key }
    $manifest['buildSdk'] = $sdk.Trim()
    $manifest['files'] = $files
    $manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $payload 'cua-runtime-manifest.json') -Encoding utf8
    $null = Read-CuaRuntimeManifest $payload
    # Only the fixed ignored output is removed, after the complete new candidate has passed.
    if (Test-Path -LiteralPath $destination) {
        if ((Get-Item -LiteralPath $destination -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'CUA prepared destination must not be a reparse point.' }
        Remove-Item -LiteralPath $destination -Recurse -Force
    }
    New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
    Move-Item -LiteralPath $payload -Destination $destination
    [ordered]@{ Prepared = $destination; BuildSdk = $sdk.Trim(); HelperExe = $versions.helperExe; PayloadFiles = $files.Count; PayloadBytes = ($files | ForEach-Object { $_['bytes'] } | Measure-Object -Sum).Sum } | ConvertTo-Json
} finally {
    $ProgressPreference = $oldProgress
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
}
