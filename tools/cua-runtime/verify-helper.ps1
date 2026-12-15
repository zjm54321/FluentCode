[CmdletBinding()]
param(
    [string]$RuntimeDirectory = (Join-Path $PSScriptRoot 'dist\win-x64'),
    [Parameter(Mandatory)][string]$ReportPath
)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Live CUA helper verification requires Windows.' }
. (Join-Path $PSScriptRoot 'runtime.ps1')
$manifest = Read-CuaRuntimeManifest $RuntimeDirectory
$processName = [IO.Path]::GetFileNameWithoutExtension($manifest.helperExe)
if (@(Get-Process -Name $processName -ErrorAction SilentlyContinue).Count) {
    throw 'Existing CUA helper processes must be closed by their owner before isolated verification.'
}
$stage = Join-Path ([IO.Path]::GetTempPath()) ('fc-cua-verify-' + [guid]::NewGuid().ToString('N'))
$copy = Join-Path $stage 'CuaRuntime'
$connector = $null; $pipe = $null; $reader = $null; $writer = $null
$success = $false
$frames = [Collections.Generic.List[object]]::new()

function Read-Frame([string]$Label) {
    $task = $reader.ReadLineAsync()
    if (!$task.Wait(30000)) { throw "Timed out reading CUA $Label." }
    $line = $task.GetAwaiter().GetResult()
    if ($null -eq $line) { throw "CUA EOF while reading $Label." }
    if ([Text.Encoding]::UTF8.GetByteCount($line) -gt 1048576) { throw 'CUA response exceeds verification limit.' }
    $json = $line | ConvertFrom-Json
    $frames.Add([ordered]@{ Label = $Label; Direction = 'helper -> client'; Json = $line })
    return $json
}
function Write-Frame([string]$Label, [object]$Frame) {
    $line = $Frame | ConvertTo-Json -Depth 8 -Compress
    $writer.WriteLine($line)
    $writer.Flush()
    $frames.Add([ordered]@{ Label = $Label; Direction = 'client -> helper'; Json = $line })
}

try {
    New-Item -ItemType Directory -Path $stage | Out-Null
    Copy-CuaRuntime $RuntimeDirectory $copy
    $null = Read-CuaRuntimeManifest $copy
    $exe = Join-Path $copy $manifest.helperExe
    $runtimeKey = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
    $launcherId = [guid]::NewGuid().ToString('N')
    $arguments = @('--serve', '--instance-id', $launcherId, '--runtime-key', $runtimeKey, '--connect-timeout-ms', '30000', '--grace-ms', '5000')
    $start = [Diagnostics.ProcessStartInfo]::new($exe)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WorkingDirectory = $copy
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($argument in $arguments) { $start.ArgumentList.Add($argument) }
    $connector = [Diagnostics.Process]::new()
    $connector.StartInfo = $start
    $null = $connector.Start()
    $stderr = $connector.StandardError.ReadToEndAsync()
    $startupTask = $connector.StandardOutput.ReadLineAsync()
    if (!$startupTask.Wait(35000)) { throw 'Timed out waiting for CUA connector ready.' }
    $startupLine = $startupTask.GetAwaiter().GetResult()
    if (!$startupLine) { throw ('CUA connector did not become ready: ' + $stderr.GetAwaiter().GetResult()) }
    $startup = $startupLine | ConvertFrom-Json
    $frames.Add([ordered]@{ Label = 'connector stdout ready'; Direction = 'helper -> client'; Json = $startupLine })
    $user = [Security.Principal.WindowsIdentity]::GetCurrent()
    try { $scopeText = $user.User.Value + ':' + [Diagnostics.Process]::GetCurrentProcess().SessionId } finally { $user.Dispose() }
    $scope = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($scopeText))).ToLowerInvariant()
    $pipeName = "dsh-cua-$scope-$runtimeKey"
    if ($startup.type -cne 'ready' -or $startup.protocol -ne 1 -or $startup.runtimeKey -cne $runtimeKey `
        -or $startup.launcherId -cne $launcherId -or $startup.endpoint -cne ('\\.\pipe\' + $pipeName)) { throw 'CUA connector identity/endpoint mismatch.' }
    $server = Get-Process -Id $startup.pid
    if ($server.Path -ine $exe) { throw 'CUA pipe server executable differs from the staged helper.' }
    $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', $pipeName, [IO.Pipes.PipeDirection]::InOut, [IO.Pipes.PipeOptions]::Asynchronous)
    $pipe.Connect(10000)
    $utf8 = [Text.UTF8Encoding]::new($false, $true)
    $reader = [IO.StreamReader]::new($pipe, $utf8, $false, 4096, $true)
    $writer = [IO.StreamWriter]::new($pipe, $utf8, 4096, $true)
    $writer.NewLine = "`n"
    $policy = [ordered]@{ quietForMs = 100; maxWaitMs = 1000; events = 'all' }
    $config = [ordered]@{
        maxRequestBytes = 1048576; maxResponseBytes = 1048576; axTimeoutMs = 5000
        textEventIntervalMs = 100; screenshotTimeoutMs = 5000; timeoutMs = 10000
        graceMs = 5000; pollIntervalMs = 100; maxClickHoldMs = 1000
        inputGap = [ordered]@{ show = 'off'; activate = $policy; useSystemInput = $policy }
        recentActivityWindowMs = 'off'
    }
    Write-Frame 'hello' ([ordered]@{ type = 'hello'; protocol = 1; runtimeKey = $runtimeKey; config = $config })
    $ready = Read-Frame 'ready'
    if ($ready.type -cne 'ready' -or $ready.protocol -ne 1 -or $ready.runtimeKey -cne $runtimeKey `
        -or $ready.pid -ne $startup.pid -or $ready.instanceId -cne $startup.instanceId) { throw 'CUA hello/ready identity mismatch.' }
    Write-Frame 'getCapabilities request' ([ordered]@{ id = 'r47-capabilities'; method = 'getCapabilities'; params = @{} })
    $response = Read-Frame 'getCapabilities response'
    if ($response.id -cne 'r47-capabilities' -or $response.PSObject.Properties.Name -contains 'error' `
        -or $response.result.permissions.accessibility -isnot [bool] -or $response.result.permissions.screenRecording -isnot [bool] `
        -or ($null -ne $response.result.sessionLocked -and $response.result.sessionLocked -isnot [bool])) { throw 'Invalid getCapabilities response.' }
    Write-Frame 'close' ([ordered]@{ type = 'close' })
    $closed = Read-Frame 'closed'
    if ($closed.type -cne 'closed') { throw 'Missing clean CUA closed acknowledgement.' }
    $writer.Dispose(); $writer = $null
    $reader.Dispose(); $reader = $null
    $pipe.Dispose(); $pipe = $null
    # No --host-pid: the connector alone owns this test's kill-on-close Job handle.
    $connector.StandardInput.WriteLine()
    $connector.StandardInput.Close()
    if (!$connector.WaitForExit(10000) -or $connector.ExitCode -ne 0) { throw 'CUA connector did not exit cleanly.' }
    if (!$server.WaitForExit(10000)) { throw 'CUA shared service did not exit with its final lease/job owner.' }
    $leftovers = @(Get-Process -Name $processName -ErrorAction SilentlyContinue)
    if ($leftovers.Count -ne 0) { throw "CUA helper processes remain: $($leftovers.Id -join ', ')" }
    $logPath = Join-Path $copy 'dsh-cua-windows.log'
    $logBytes = if (Test-Path -LiteralPath $logPath) { (Get-Item -LiteralPath $logPath).Length } else { 0 }
    $result = [ordered]@{
        Passed = $true; UpstreamCommit = $manifest.upstreamCommit; BuildSdk = $manifest.buildSdk
        HelperExe = $manifest.helperExe; PayloadFiles = @($manifest.files).Count
        PayloadBytes = ($manifest.files | Measure-Object bytes -Sum).Sum
        StagedDirectory = $copy; Arguments = $arguments; PipeName = $pipeName; Endpoint = $startup.endpoint
        ConnectorPid = $connector.Id; ServerPid = $startup.pid; ConnectorExitCode = $connector.ExitCode
        LeftoverHelperProcesses = $leftovers.Count; Capabilities = $response.result; Frames = $frames
        StandardError = $stderr.GetAwaiter().GetResult(); ExceptionLogBytes = $logBytes
    }
    $ReportPath = [IO.Path]::GetFullPath($ReportPath)
    New-Item -ItemType Directory -Path (Split-Path -Parent $ReportPath) -Force | Out-Null
    $result | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath ($ReportPath + '.json') -Encoding utf8
    $lines = [Collections.Generic.List[string]]::new()
    $lines.Add('# Verified CUA helper protocol')
    $lines.Add('')
    $lines.Add("Commit: ``$($manifest.upstreamCommit)``; helper: ``$($manifest.helperExe)``; build SDK: ``$($manifest.buildSdk)``.")
    $lines.Add("All $(@($manifest.files).Count) payload files matched SHA-256 and byte length before and after writable staging (manifest excludes itself).")
    $lines.Add("Launch: ``$($manifest.helperExe) $($arguments -join ' ')``")
    $lines.Add("Staged executable/CWD: ``$copy``")
    $lines.Add("Observed endpoint: ``$($startup.endpoint)``")
    $lines.Add('Format: `\\.\pipe\dsh-cua-{lowercase SHA256(UTF8(current user SID + ":" + Windows session ID))}-{lowercase SHA256(helper exe bytes)}`.')
    $lines.Add('The --serve connector internally starts `--shared-server --runtime-key <exe SHA256> --connect-timeout-ms 30000 --grace-ms 5000` and holds a lease/lifetime Job. It emits ready on stdout; desktop JSONL goes over the named pipe, not connector stdin.')
    $lines.Add('Frames are strict UTF-8 without BOM, one JSON value plus LF. hello accepts exactly type/protocol/runtimeKey/config; operation requests use id/method/params. No screenshot, application selection, GUI action, clipboard access or input injection was requested.')
    foreach ($frame in $frames) {
        $lines.Add('')
        $lines.Add("## $($frame.Label) ($($frame.Direction))")
        $lines.Add('```json')
        $lines.Add($frame.Json)
        $lines.Add('```')
    }
    $lines.Add('')
    $lines.Add("Cleanup: closed acknowledgement received, pipe disposed, connector stdin newline/EOF, connector exit $($connector.ExitCode); shared server exited; leftover helper processes: $($leftovers.Count).")
    $lines.Add("Upstream has no log-path CLI option. --shared-server appends first-chance/unhandled exception diagnostics to ``dsh-cua-windows.log`` beside the exe ($logBytes bytes observed). Always stage the complete payload to a writable per-user data directory before launch; never run directly inside WindowsApps.")
    $lines.Add('The manifest pins payload integrity locally; it is not a signature or remote trust mechanism. A runtime key hashes only the executable, so verify every dependency before launching.')
    $lines | Set-Content -LiteralPath $ReportPath -Encoding utf8
    $success = $true
    $result | ConvertTo-Json -Depth 10
} finally {
    if ($writer) { $writer.Dispose() }
    if ($reader) { $reader.Dispose() }
    if ($pipe) { $pipe.Dispose() }
    if ($connector) {
        if (!$connector.HasExited) {
            $connector.Kill($true)
            $null = $connector.WaitForExit(10000)
        }
        $connector.Dispose()
    }
    # Failure cleanup only touches executables staged in this invocation's unique directory.
    foreach ($process in @(Get-Process -Name $processName -ErrorAction SilentlyContinue | Where-Object { $_.Path -ieq (Join-Path $copy $manifest.helperExe) })) {
        $process.Kill()
        $null = $process.WaitForExit(10000)
    }
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
    if (!$success) { Write-Warning 'CUA live verification failed; no successful protocol report was written.' }
}
