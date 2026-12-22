<#
.SYNOPSIS
  GBTools v1.4 P0-Only verdict JSON extractor and predicate validator.
  Extracts ONLY the last fenced ```json block from reviewer reply text.
  Under user-approved P0_ONLY policy:
  - APPROVED: verdict == "APPROVED" && p0 == 0 && open_blockers.Count == 0 && roundScopeOk (real advisory p1/p2 preserved honestly).
  - review_failed: verdict == "review_failed" && p0 > 0 && open_blockers.Count > 0 && roundScopeOk.
  - Exits 0 on valid verdict; exits 2 on invalid_verdict (fail-closed, never consumes a round).
#>
param(
  [string]$ReplyPath = '',
  [string]$ReplyText = '',
  [int]$Round = 0,
  [switch]$LoadFunctionsOnly
)

$ErrorActionPreference = 'Stop'

function Test-IsWholeNumber {
  param($Value)
  if ($null -eq $Value -or ($Value -is [bool])) { return $false }
  return ($Value -is [int] -or $Value -is [long] -or $Value -is [int32] -or $Value -is [int64])
}

function Test-V14P0OnlyVerdict {
  param(
    [string]$Text,
    [Parameter(Mandatory = $true)][int]$RoundNum
  )

  if ([string]::IsNullOrWhiteSpace($Text)) {
    return [ordered]@{
      valid = $false; outcome = 'invalid_verdict'; consumes_round = $false
      halt_reason = 'invalid_verdict'; error = 'Reviewer reply is empty.'; round = $RoundNum; verdict_json = $null
    }
  }

  $normText = ($Text -replace "`r`n", "`n") -replace "`r", "`n"
  $pattern = '(?ims)^[ \t]*```[ \t]*json[ \t]*\n(.*?)\n[ \t]*```[ \t]*$'
  $matches = [regex]::Matches($normText, $pattern)
  if ($matches.Count -eq 0) {
    return [ordered]@{
      valid = $false; outcome = 'invalid_verdict'; consumes_round = $false
      halt_reason = 'invalid_verdict'; error = 'No fenced ```json code block found in reviewer reply.'; round = $RoundNum; verdict_json = $null
    }
  }

  $lastJsonRaw = $matches[$matches.Count - 1].Groups[1].Value.Trim()
  $parsed = $null
  try {
    $parsed = $lastJsonRaw | ConvertFrom-Json
  } catch {
    return [ordered]@{
      valid = $false; outcome = 'invalid_verdict'; consumes_round = $false
      halt_reason = 'invalid_verdict'; error = "Last fenced json block failed JSON parsing: $($_.Exception.Message)"; round = $RoundNum; verdict_json = $null
    }
  }

  if ($null -eq $parsed -or $parsed -is [System.Array] -or ($parsed -isnot [PSCustomObject])) {
    return [ordered]@{
      valid = $false; outcome = 'invalid_verdict'; consumes_round = $false
      halt_reason = 'invalid_verdict'; error = 'Last fenced json block must be a JSON object.'; round = $RoundNum; verdict_json = $null
    }
  }

  $requiredKeys = @('verdict', 'p0', 'p1', 'p2', 'scope_lock_applied', 'open_blockers')
  $propNames = @($parsed.PSObject.Properties.Name)
  foreach ($rk in $requiredKeys) {
    if ($rk -notin $propNames) {
      return [ordered]@{
        valid = $false; outcome = 'invalid_verdict'; consumes_round = $false
        halt_reason = 'invalid_verdict'; error = "Missing required verdict key '$rk'."; round = $RoundNum; verdict_json = $parsed
      }
    }
  }

  $verdict = $parsed.PSObject.Properties['verdict'].Value
  $p0 = $parsed.PSObject.Properties['p0'].Value
  $p1 = $parsed.PSObject.Properties['p1'].Value
  $p2 = $parsed.PSObject.Properties['p2'].Value
  $scopeLock = $parsed.PSObject.Properties['scope_lock_applied'].Value
  $openBlockers = $parsed.PSObject.Properties['open_blockers'].Value

  if (-not ($verdict -is [string])) {
    return [ordered]@{ valid = $false; outcome = 'invalid_verdict'; consumes_round = $false; halt_reason = 'invalid_verdict'; error = 'Field verdict must be a string.'; round = $RoundNum; verdict_json = $parsed }
  }
  if (-not (Test-IsWholeNumber $p0) -or $p0 -lt 0 -or
      -not (Test-IsWholeNumber $p1) -or $p1 -lt 0 -or
      -not (Test-IsWholeNumber $p2) -or $p2 -lt 0) {
    return [ordered]@{ valid = $false; outcome = 'invalid_verdict'; consumes_round = $false; halt_reason = 'invalid_verdict'; error = 'Fields p0, p1, and p2 must be non-negative integers.'; round = $RoundNum; verdict_json = $parsed }
  }
  if (-not ($scopeLock -is [bool])) {
    return [ordered]@{ valid = $false; outcome = 'invalid_verdict'; consumes_round = $false; halt_reason = 'invalid_verdict'; error = 'Field scope_lock_applied must be a boolean.'; round = $RoundNum; verdict_json = $parsed }
  }
  if (-not ($openBlockers -is [System.Array])) {
    return [ordered]@{ valid = $false; outcome = 'invalid_verdict'; consumes_round = $false; halt_reason = 'invalid_verdict'; error = 'Field open_blockers must be a JSON array.'; round = $RoundNum; verdict_json = $parsed }
  }
  foreach ($blk in $openBlockers) {
    if (-not ($blk -is [string]) -or [string]::IsNullOrWhiteSpace($blk)) {
      return [ordered]@{ valid = $false; outcome = 'invalid_verdict'; consumes_round = $false; halt_reason = 'invalid_verdict'; error = 'Each entry in open_blockers must be a non-empty string.'; round = $RoundNum; verdict_json = $parsed }
    }
  }

  $roundScopeOk = ($RoundNum -eq 1) -or ($scopeLock -eq $true)
  $isApproved = ($verdict -ceq 'APPROVED') -and ($p0 -eq 0) -and ($openBlockers.Count -eq 0) -and $roundScopeOk
  $isFailed = ($verdict -ceq 'review_failed') -and ($p0 -gt 0) -and ($openBlockers.Count -gt 0) -and $roundScopeOk

  if ($isApproved) {
    return [ordered]@{ valid = $true; outcome = 'APPROVED'; consumes_round = $true; halt_reason = $null; error = $null; round = $RoundNum; policy = 'P0_ONLY'; verdict_json = $parsed }
  }
  if ($isFailed) {
    return [ordered]@{ valid = $true; outcome = 'review_failed'; consumes_round = $true; halt_reason = $null; error = $null; round = $RoundNum; policy = 'P0_ONLY'; verdict_json = $parsed }
  }

  $reasonParts = [System.Collections.Generic.List[string]]::new()
  if (-not $roundScopeOk) { $reasonParts.Add("Round $RoundNum requires scope_lock_applied=true") }
  if ($verdict -ceq 'APPROVED' -and (($p0 -gt 0) -or ($openBlockers.Count -gt 0))) {
    $reasonParts.Add('P0_ONLY APPROVED requires p0=0 and empty open_blockers')
  } elseif ($verdict -ceq 'review_failed' -and (($p0 -eq 0) -or ($openBlockers.Count -eq 0))) {
    $reasonParts.Add('P0_ONLY review_failed requires p0 > 0 and non-empty open_blockers')
  } elseif (($verdict -cne 'APPROVED') -and ($verdict -cne 'review_failed')) {
    $reasonParts.Add("Unknown verdict value '$verdict'")
  }
  if ($reasonParts.Count -eq 0) { $reasonParts.Add('Verdict JSON failed P0_ONLY predicate.') }

  return [ordered]@{ valid = $false; outcome = 'invalid_verdict'; consumes_round = $false; halt_reason = 'invalid_verdict'; error = ($reasonParts -join '; '); round = $RoundNum; policy = 'P0_ONLY'; verdict_json = $parsed }
}

if ($LoadFunctionsOnly) { return }
if ($Round -lt 1 -or $Round -gt 100) { throw "Provide -Round between 1 and 100 (got $Round)." }

$prevConsoleOutEnc = [Console]::OutputEncoding
$prevOutputEnc = $OutputEncoding
$utf8NoBom = [System.Text.UTF8Encoding]::new($false)
try {
  [Console]::OutputEncoding = $utf8NoBom
  $OutputEncoding = $utf8NoBom
  $textToCheck = $ReplyText
  if (-not [string]::IsNullOrWhiteSpace($ReplyPath)) {
    if (-not (Test-Path -LiteralPath $ReplyPath -PathType Leaf)) { throw "ReplyPath not found: $ReplyPath" }
    $textToCheck = ([System.IO.File]::ReadAllText($ReplyPath, $utf8NoBom)).TrimStart([char]0xFEFF)
  }
  $res = Test-V14P0OnlyVerdict -Text $textToCheck -RoundNum $Round
  Write-Output ($res | ConvertTo-Json -Depth 8)
  if ($res.valid) { exit 0 }
  exit 2
} finally {
  [Console]::OutputEncoding = $prevConsoleOutEnc
  $OutputEncoding = $prevOutputEnc
}
