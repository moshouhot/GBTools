<#
.SYNOPSIS
  GBTools v1.4 P0-Only gate status validator.
  Validates schema, topology, relay policy, profile_version, implementer_thread_id uniqueness,
  and P0-Only approval_record / rounds[] predicates via scripts/Test-V14VerdictJson.ps1
  (preserving honest advisory p1/p2 counts without faking p1=0).
#>
[CmdletBinding()]
param(
    [string]$GateStatusPath = 'meta/v14_gate_status.json',
    [string]$LocalProfilePath = '.agent/reviewer-profile.md',
    [switch]$StrictProfileVersion
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$verdictScript = Join-Path $PSScriptRoot 'Test-V14VerdictJson.ps1'
if (-not (Test-Path -LiteralPath $verdictScript -PathType Leaf)) {
    throw "Missing validator: $verdictScript"
}
. $verdictScript -LoadFunctionsOnly

$gateAbs = if ([System.IO.Path]::IsPathRooted($GateStatusPath)) { $GateStatusPath } else { Join-Path $repoRoot $GateStatusPath }
$profAbs = if ([System.IO.Path]::IsPathRooted($LocalProfilePath)) { $LocalProfilePath } else { Join-Path $repoRoot $LocalProfilePath }
if (-not (Test-Path -LiteralPath $gateAbs -PathType Leaf)) { throw "Gate status file not found: $gateAbs" }

$utf8NoBom = [System.Text.UTF8Encoding]::new($false)
$gs = ([System.IO.File]::ReadAllText($gateAbs, $utf8NoBom)).TrimStart([char]0xFEFF) | ConvertFrom-Json

$errors = [System.Collections.Generic.List[string]]::new()

if ($gs.schema -ne 'project.cross_model_gate_status.v3') { $errors.Add("Unsupported schema '$($gs.schema)'.") }
if ($gs.review_policy.mode -ne 'P0_ONLY') { $errors.Add("Expected review_policy.mode='P0_ONLY', got '$($gs.review_policy.mode)'.") }

# Profile version sync check
if ($StrictProfileVersion -and (Test-Path -LiteralPath $profAbs -PathType Leaf)) {
    $profText = [System.IO.File]::ReadAllText($profAbs, $utf8NoBom)
    if ($profText -match '<!--\s*profile_version:\s*([^\s]+)\s*-->') {
        $localVer = $Matches[1]
        if ($localVer -ne $gs.profile_version) {
            $errors.Add("profile_version mismatch: gate=$($gs.profile_version) vs local=$localVer")
        }
    } else {
        $errors.Add("Local profile missing profile_version comment: $profAbs")
    }
}

# Heterogeneous family check
$ctrlFam = $gs.controller.family
$revFam = $gs.default_reviewer.family
$implFam = if ($null -ne $gs.implementer) { $gs.implementer.family } else { $null }
if ([string]::IsNullOrWhiteSpace($ctrlFam) -or [string]::IsNullOrWhiteSpace($revFam)) {
    $errors.Add("controller.family and default_reviewer.family must be non-empty.")
} elseif ($ctrlFam -eq $revFam) {
    $errors.Add("controller.family ('$ctrlFam') must differ from default_reviewer.family ('$revFam').")
}
if ($null -ne $implFam -and $implFam -eq $revFam) {
    $errors.Add("implementer.family ('$implFam') must differ from default_reviewer.family ('$revFam').")
}

# Stage checks & implementer_thread_id cross-stage uniqueness
$seenImplThreads = @{}
$stageProps = @($gs.stages.PSObject.Properties)
$promoted = 0
foreach ($sp in $stageProps) {
    $sid = $sp.Name
    $st = $sp.Value
    $life = $st.lifecycle_state
    if ($life -eq 'promotion_allowed') { $promoted++ }

    if (-not [string]::IsNullOrWhiteSpace($st.implementer_thread_id)) {
        if ($seenImplThreads.ContainsKey($st.implementer_thread_id)) {
            $errors.Add("Stage '$sid' reuses implementer_thread_id '$($st.implementer_thread_id)' from '$($seenImplThreads[$st.implementer_thread_id])'.")
        } else {
            $seenImplThreads[$st.implementer_thread_id] = $sid
        }
    }

    $rounds = @($st.rounds)
    if ($rounds.Count -ne [int]$st.review_rounds_used) {
        $errors.Add("Stage '$sid': rounds.Count ($($rounds.Count)) != review_rounds_used ($($st.review_rounds_used)).")
    }
    foreach ($r in $rounds) {
        $fence = '```'
        $jsonText = $fence + "json`n" + ($r.verdict_json | ConvertTo-Json -Depth 6) + "`n" + $fence
        $vr = Test-V14P0OnlyVerdict -Text $jsonText -RoundNum ([int]$r.round)
        if (-not $vr.valid) {
            $errors.Add("Stage '$sid' round $($r.round) invalid under P0_ONLY: $($vr.error)")
        }
    }

    $approvalValid = $false
    if ($null -ne $st.approval_record) {
        $ar = $st.approval_record
        $matchRound = @($rounds | Where-Object { [int]$_.round -eq [int]$ar.round -and $_.ref_id -eq $ar.ref_id })
        $fence = '```'
        $arJson = $fence + "json`n" + ($ar.verdict_json | ConvertTo-Json -Depth 6) + "`n" + $fence
        $avr = Test-V14P0OnlyVerdict -Text $arJson -RoundNum ([int]$ar.round)
        if ($matchRound.Count -eq 1 -and $avr.valid -and $avr.outcome -eq 'APPROVED') {
            $approvalValid = $true
        } else {
            $errors.Add("Stage '$sid': approval_record invalid under P0_ONLY (matchRound=$($matchRound.Count), valid=$($avr.valid), outcome=$($avr.outcome), err=$($avr.error)).")
        }
    }

    if ([bool]$st.independent_review_approved -ne $approvalValid) {
        $errors.Add("Stage '$sid': independent_review_approved ($($st.independent_review_approved)) != approvalValid ($approvalValid).")
    }
    if ($life -eq 'promotion_allowed' -and -not $approvalValid) {
        $errors.Add("Stage '$sid': promotion_allowed requires valid P0_ONLY approval_record.")
    }
}

$status = if ($errors.Count -eq 0) { 'PASS' } else { 'FAIL' }
$out = [ordered]@{
    status  = $status
    policy  = 'P0_ONLY'
    errors  = @($errors)
    summary = [ordered]@{
        schema          = $gs.schema
        project_name    = $gs.project_name
        active_stage    = $gs.active_stage
        stages_total    = $stageProps.Count
        stages_promoted = $promoted
        stages_in_thread = $gs.relay_policy.stages_completed_in_thread
        max_in_thread   = $gs.relay_policy.max_stages_per_thread
        profile_version = $gs.profile_version
    }
}
Write-Output ($out | ConvertTo-Json -Depth 8)
if ($errors.Count -gt 0) { exit 1 }
exit 0
