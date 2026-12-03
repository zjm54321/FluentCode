# The card probe's element mode (tests/card-probe/ElementProbe.cs): the product's real terminal card, browser card and
# terminal tile in the probe's hidden window, one picture and one line of numbers per scene. Not part of
# tests/run-suite.py. It is card-probe.ps1 with a job file instead of cards: the window, its conditions (outside every
# monitor, never activated, never topmost, not in the taskbar or Alt+Tab, no input, ends by itself within 50 seconds,
# the launcher ends the tree at 60), the capture and the evidence test are that script's and that program's.
# Run it under the build lock:  bash /tmp/opencode/lane.sh run <lane> powershell.exe -NoProfile -ExecutionPolicy Bypass
#   -File tests/card-probe/element-probe.ps1 -Build -Out <dir> [-Surface terminal,browser] [-Theme dark] [-Scale 0]
#   -Out      directory for the pictures and probe-theme-scale.log (SCENE, DATA, EVIDENCE lines). Use one per product build.
#   -Surface  terminal, terminal-narrow, browser, tile (default: these four); one probe process each. revertbar = the
#             staged-revert bar (revert-bar.elements), only when named. dots = an experiment that is not a product
#             view (one dot built six ways), only when named
#   -Scenes   a job file of your own instead (*.elements; the format is at the top of ElementProbe.cs)
#   -Theme, -Scale, -App, -Build, -RequireAwake: as in card-probe.ps1. -Scale 0 = a real window at the monitor's
#             scale, the only pictures that can be evidence; 100, 125, ... = XAML's own render at that scale, numbers only.
# To compare two builds, run it once per build (-App <publish folder>) into two directories and compare the DATA lines.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Out,
    [ValidateSet('terminal','terminal-narrow','browser','tile','revertbar','dots')][string[]]$Surface = @('terminal','terminal-narrow','browser','tile'),
    [string]$Scenes = '',
    [ValidateSet('light','dark')][string]$Theme = 'light',
    [ValidateRange(0,300)][int]$Scale = 125,
    [ValidateRange(320,4000)][int]$Width = 960,
    [string]$App = '',
    [switch]$Build,
    [switch]$RequireAwake
)
$ErrorActionPreference = 'Stop'
# Each job is one probe process: at most ten scenes, about two seconds each.
$jobs = [ordered]@{
    'terminal' = @(
        'terminal-rest surface=terminal w=760 h=320',
        'terminal-over-find surface=terminal w=760 h=320 over=OpenCodePersistentPtyFind',
        'terminal-press-find surface=terminal w=760 h=320 press=OpenCodePersistentPtyFind',
        'terminal-inside-row surface=terminal w=760 h=320 inside=name:build',
        'terminal-inside-shown-row surface=terminal w=760 h=320 inside=name:server')
    'terminal-narrow' = @(
        'terminal-520 surface=terminal w=520 h=320',
        'terminal-500 surface=terminal w=500 h=320',
        'terminal-480 surface=terminal w=480 h=320',
        'terminal-460 surface=terminal w=460 h=320',
        'terminal-420 surface=terminal w=420 h=320',
        'terminal-380 surface=terminal w=380 h=320',
        'terminal-340 surface=terminal w=340 h=320',
        'terminal-nolist-760 surface=terminal w=760 h=320 list=0')
    'browser' = @(
        'browser-rest surface=browser w=860 h=200',
        'browser-over-refresh surface=browser w=860 h=200 over=glyph:E72C',
        'browser-press-refresh surface=browser w=860 h=200 press=glyph:E72C',
        'browser-over-more surface=browser w=860 h=200 over=glyph:E712',
        'browser-disabled surface=browser w=860 h=200 disable=glyph:E72B,glyph:E72A',
        'browser-600 surface=browser w=600 h=200',
        'browser-540 surface=browser w=540 h=200')
    'tile' = @(
        'tile-rest surface=tile',
        'tile-over surface=tile over=OpenCodePersistentPtyButton')
    # Not in the default set: the staged-revert bar in five states at two column widths.
    'revertbar' = @(Get-Content (Join-Path $PSScriptRoot 'revert-bar.elements') | Where-Object { $_.Trim() -and $_.Trim()[0] -ne '#' })
    # Not a product view and not in the default set: the same dot built six ways (ElementProbe.cs, Dots).
    'dots' = @(
        'dots surface=dots')
}
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$Out = (Resolve-Path $Out).Path
$files = @(if ($Scenes) { (Resolve-Path $Scenes).Path } else {
    foreach ($name in $Surface) { $file = Join-Path $Out ($name + '.elements'); [IO.File]::WriteAllLines($file, [string[]]$jobs[$name]); $file }
})
$worst = 0; $first = $true
foreach ($file in $files) {
    $pass = @{ Out = $Out; Cards = $file; Theme = $Theme; Scale = $Scale; Width = $Width }
    if ($App) { $pass.App = $App }
    if ($Build -and $first) { $pass.Build = $true }
    if ($RequireAwake) { $pass.RequireAwake = $true }
    $first = $false
    & (Join-Path $PSScriptRoot 'card-probe.ps1') @pass
    if ($LASTEXITCODE -eq 5) { exit 5 } # The display is asleep and -RequireAwake was given: nothing was started.
    if ($LASTEXITCODE -ne 0) { $worst = $LASTEXITCODE }
}
exit $worst
