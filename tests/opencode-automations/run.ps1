# Dedicated automation contract/state-machine/native runner sharing the production-core compile seam.
param([string]$EvidenceRoot)
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot '../opencode-observations/run.ps1') -EvidenceRoot $EvidenceRoot -AutomationOnly
if (!$?) { throw 'Automation tests failed.' }
