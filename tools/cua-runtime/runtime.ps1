# Shared offline integrity/copy contract. The manifest cannot hash itself.
Set-StrictMode -Version Latest

function Read-CuaRuntimeManifest([string]$Directory) {
    $Directory = (Resolve-Path -LiteralPath $Directory).Path
    $versions = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'runtime-versions.json') | ConvertFrom-Json
    $manifest = Get-Content -Raw -LiteralPath (Join-Path $Directory 'cua-runtime-manifest.json') | ConvertFrom-Json
    foreach ($key in @('upstreamRepo', 'upstreamCommit', 'upstreamTag', 'helperExe', 'runtimeId', 'targetFramework', 'license')) {
        if ($manifest.$key -cne $versions.$key) { throw "CUA runtime manifest pin mismatch: $key" }
    }
    if ($manifest.schemaVersion -ne 1 -or @($manifest.files).Count -eq 0) { throw 'Invalid CUA runtime manifest.' }
    $entries = @{}
    foreach ($entry in $manifest.files) {
        if ($entry.path -notmatch '^[^\\:]+$' -or @($entry.path.Split('/') | Where-Object { !$_ -or $_.StartsWith('.') }).Count -ne 0 `
            -or $entry.path -eq 'cua-runtime-manifest.json' -or $entries.ContainsKey($entry.path) `
            -or $entry.sha256 -cnotmatch '^[0-9a-f]{64}$' -or $entry.bytes -lt 0) {
            throw "Invalid CUA runtime file entry: $($entry.path)"
        }
        $entries[$entry.path] = $entry
    }
    $files = @(Get-ChildItem -LiteralPath $Directory -Force -Recurse)
    if (@($files | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count) { throw 'CUA runtime must not contain reparse points.' }
    $files = @($files | Where-Object { !$_.PSIsContainer -and $_.FullName -ne (Join-Path $Directory 'cua-runtime-manifest.json') })
    if ($files.Count -ne $entries.Count) { throw 'CUA runtime file set differs from its manifest.' }
    foreach ($file in $files) {
        $relative = [IO.Path]::GetRelativePath($Directory, $file.FullName).Replace('\', '/')
        if (!$entries.ContainsKey($relative)) { throw "Unmanifested CUA runtime file: $relative" }
        $entry = $entries[$relative]
        if ($file.Length -ne $entry.bytes -or (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant() -cne $entry.sha256) {
            throw "CUA runtime integrity failed: $relative"
        }
    }
    foreach ($required in @($versions.helperExe, ($versions.helperExe + '.config'), 'CuaProtocol.dll', 'protocol.schema.json', 'LICENSE')) {
        if (!$entries.ContainsKey($required)) { throw "CUA runtime payload is incomplete: $required" }
    }
    return $manifest
}

function Copy-CuaRuntime([string]$Source, [string]$Destination) {
    $null = Read-CuaRuntimeManifest $Source
    $sourcePath = (Resolve-Path -LiteralPath $Source).Path.TrimEnd('\', '/')
    $requestedPath = [IO.Path]::GetFullPath($Destination).TrimEnd('\', '/')
    $parent = (Resolve-Path -LiteralPath (Split-Path -Parent $requestedPath)).Path
    $targetPath = Join-Path $parent ([IO.Path]::GetFileName($requestedPath))
    if ([IO.Path]::GetFileName($targetPath) -cne 'CuaRuntime' -or $targetPath -eq $sourcePath `
        -or $sourcePath.StartsWith($targetPath + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) `
        -or $targetPath.StartsWith($sourcePath + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'CUA copy requires a separate destination named CuaRuntime.'
    }
    # Replace the entire known payload; stale net48 binding dependencies must not survive.
    if (Test-Path -LiteralPath $targetPath) {
        if ((Get-Item -LiteralPath $targetPath -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'CUA destination must not be a reparse point.' }
        Remove-Item -LiteralPath $targetPath -Recurse -Force
    }
    New-Item -ItemType Directory -Path $targetPath | Out-Null
    Get-ChildItem -LiteralPath $sourcePath -Force | Copy-Item -Destination $targetPath -Recurse -Force
    $null = Read-CuaRuntimeManifest $targetPath
}
