param([string]$EvidenceRoot)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$dotnet = (Get-Command dotnet.exe).Source
$root = Split-Path $dotnet
$sdk = Get-ChildItem "$root/sdk" -Directory | Where-Object Name -Like '11.*' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
$pack = Get-ChildItem "$root/packs/Microsoft.NETCore.App.Ref" -Directory | Where-Object Name -Like '11.*' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
$output = if ($EvidenceRoot) { Join-Path $EvidenceRoot 'tab-lifecycle' } else { Join-Path ([IO.Path]::GetTempPath()) ('automation-lifecycle-' + [guid]::NewGuid().ToString('N')) }
if (Test-Path $output) { throw 'New lifecycle evidence directory required.' }
New-Item -ItemType Directory $output | Out-Null
$members = foreach ($entry in @(
    @{ File = 'OpenCodePage.AutomationsTab.cs'; Names = @('ApplyUtilitySurfaces', 'SyncAutomationsSurface', 'KeepAutomationsSelected', 'CanRefreshAutomations', 'UpdateAutomationVisibility') },
    @{ File = 'OpenCodePage.SettingsTab.cs'; Names = @('SyncSettingsSurface', 'SetSettingsSurface') }
)) {
    $source = [IO.File]::ReadAllText((Join-Path "$repo/src/FluentCode/Pages" $entry.File))
    foreach ($name in $entry.Names) {
        $pattern = '(?ms)^    private [^\r\n]*\b' + [regex]::Escape($name) + '\([^)]*\)(?: => [^\r\n]*(?:\r?\n        [^\r\n]*)?;|\r?\n    \{.*?^    \})'
        $matches = [regex]::Matches($source, $pattern)
        if ($matches.Count -ne 1) { throw "Missing/ambiguous automation lifecycle member: $name" }
        $matches[0].Value
    }
}
$generated = Join-Path $output 'Lifecycle.Methods.cs'
"using System; using Microsoft.UI.Xaml; internal sealed partial class Lifecycle {`n" + ($members -join "`n") + "`n}" | Set-Content -Encoding UTF8 $generated
$assembly = Join-Path $output 'Lifecycle.dll'
$arguments = @('/nologo', '/target:exe', '/langversion:latest', '/nullable:enable', '/warnaserror+', ('/out:"' + $assembly + '"'))
$arguments += Get-ChildItem "$($pack.FullName)/ref/net11.0/*.dll" | ForEach-Object { '/reference:"' + $_.FullName + '"' }
$arguments += @($generated, (Join-Path $PSScriptRoot 'Lifecycle.cs')) | ForEach-Object { '"' + $_ + '"' }
$rsp = Join-Path $output 'compile.rsp'
$arguments | Set-Content -Encoding UTF8 $rsp
& $dotnet exec "$($sdk.FullName)/Roslyn/bincore/csc.dll" "@$rsp"
if ($LASTEXITCODE -ne 0) { throw 'Lifecycle compile failed.' }
'{"runtimeOptions":{"tfm":"net11.0","framework":{"name":"Microsoft.NETCore.App","version":"11.0.0"}}}' | Set-Content -Encoding UTF8 (Join-Path $output 'Lifecycle.runtimeconfig.json')
& $dotnet $assembly
if ($LASTEXITCODE -ne 0) { throw 'Lifecycle tests failed.' }
