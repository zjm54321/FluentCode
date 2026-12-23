# Dedicated automation contract/state-machine/native runner sharing the production-core compile seam.
param([string]$EvidenceRoot)
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot '../opencode-observations/run.ps1') -EvidenceRoot $EvidenceRoot -AutomationOnly
if (!$?) { throw 'Automation tests failed.' }
& (Join-Path $PSScriptRoot 'lifecycle.ps1') -EvidenceRoot $EvidenceRoot
if (!$?) { throw 'Automation tab lifecycle tests failed.' }
