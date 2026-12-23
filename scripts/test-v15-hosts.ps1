# V1.5 host verification: runs GBTSELFTEST serially in each AutoCAD Core Console.
# Keep this file 7-bit ASCII (Windows PowerShell 5.1 reads BOM-less files as ANSI).
[CmdletBinding()]
param(
    [string]$PluginRoot = "src\GbtTemplates\bin\AutoCAD",
    [string]$EvidenceDir = "",
    [string[]]$Hosts = @("2018", "2024", "2025", "2026"),
    [int]$TimeoutSeconds = 180
)

$ErrorActionPreference = "Stop"

$HostTable = @{
    "2018" = @{ Tfm = "net48"; Exe = "D:\Program Files\Autodesk\AutoCAD_2018.1.2\AutoCAD 2018\accoreconsole.exe" }
    "2024" = @{ Tfm = "net48"; Exe = "D:\Program Files\Autodesk\AutoCAD 2024.1.9\AutoCAD 2024\accoreconsole.exe" }
    "2025" = @{ Tfm = "net8.0-windows"; Exe = "D:\Program Files\Autodesk\AutoCAD 2025.1.4\AutoCAD 2025\accoreconsole.exe" }
    "2026" = @{ Tfm = "net8.0-windows"; Exe = "D:\Program Files\Autodesk\AutoCAD 2026.1.2\AutoCAD 2026\accoreconsole.exe" }
}
$SectionHeader = "== 12 modern UI isolation and pack restyle"
# Localized "unknown command" text, built from code points to keep the file ASCII.
$UnknownCommandZh = -join [char[]](0x672A, 0x77E5, 0x547D, 0x4EE4)

function Invoke-CoreConsole {
    param([string]$Exe, [string]$Script, [int]$Seconds)

    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $Exe
    $info.Arguments = '/s "' + $Script + '"'
    $info.WorkingDirectory = Split-Path -Parent $Script
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.StandardOutputEncoding = [System.Text.Encoding]::Unicode
    $info.StandardErrorEncoding = [System.Text.Encoding]::Unicode

    $process = [System.Diagnostics.Process]::Start($info)
    try {
        # Both pipes are drained while waiting, otherwise a full buffer stalls the host.
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        $timedOut = -not $process.WaitForExit($Seconds * 1000)
        if ($timedOut) {
            $process.Kill()
            [void]$process.WaitForExit(10000)
        }
        $text = ""
        foreach ($task in @($stdout, $stderr)) {
            if ($task.Wait(10000)) { $text += $task.Result }
        }
        $code = $null
        if ($process.HasExited) { $code = $process.ExitCode }
        return @{ TimedOut = $timedOut; ExitCode = $code; Output = $text }
    }
    finally {
        if (-not $process.HasExited) { $process.Kill() }
        $process.Dispose()
    }
}

function Test-Report {
    param([string]$Report, [string]$Dll, [System.Collections.Generic.List[string]]$Problems)

    if (-not (Test-Path -LiteralPath $Report -PathType Leaf)) {
        $Problems.Add("report was not written")
        return 0
    }
    $lines = [System.IO.File]::ReadAllLines($Report, [System.Text.Encoding]::UTF8)
    if ($lines.Length -eq 0) {
        $Problems.Add("report is empty")
        return 0
    }

    $assembly = @($lines | Where-Object { $_.StartsWith("assembly=") })
    if ($assembly.Count -ne 1) {
        $Problems.Add("report has no single assembly= header")
    }
    else {
        $loaded = [System.IO.Path]::GetFullPath($assembly[0].Substring(9).Trim())
        if ($loaded -ne [System.IO.Path]::GetFullPath($Dll)) { $Problems.Add("report came from another assembly: $loaded") }
    }

    $inSection = $false
    $found = $false
    $passed = 0
    foreach ($line in $lines) {
        if ($line.StartsWith("== ") -or $line.StartsWith("RESULT=")) {
            $inSection = $line -eq $SectionHeader
            if ($inSection) { $found = $true }
            continue
        }
        if ($inSection -and $line.StartsWith("PASS ")) { $passed++ }
    }
    if (-not $found) { $Problems.Add("section 12 is missing") }
    elseif ($passed -eq 0) { $Problems.Add("section 12 has no PASS line") }

    $failed = @($lines | Where-Object { $_.StartsWith("FAIL ") })
    if ($failed.Count -gt 0) { $Problems.Add("$($failed.Count) FAIL line(s), first: $($failed[0])") }
    if ($lines -notcontains "RESULT=PASS failures=0") { $Problems.Add("RESULT=PASS failures=0 is missing") }
    return $passed
}

function Invoke-HostRun {
    param([string]$Year, [string]$RunRoot, [string]$Plugins, [string]$Evidence)

    $problems = New-Object System.Collections.Generic.List[string]
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    $source = ""
    $hash = ""
    $passed = 0
    $previousReport = $env:GBT_SELFTEST_REPORT_PATH
    try {
        $entry = $HostTable[$Year]
        if ($null -eq $entry) { throw "unknown host year '$Year'" }
        $source = Join-Path (Join-Path $Plugins $entry.Tfm) "GbtTemplates.AutoCAD.dll"
        if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw "plugin DLL not found: $source" }
        if (-not (Test-Path -LiteralPath $entry.Exe -PathType Leaf)) { throw "host not found: $($entry.Exe)" }

        $hostDir = Join-Path $RunRoot $Year
        [void](New-Item -ItemType Directory -Path $hostDir)
        $dll = Join-Path $hostDir "GbtTemplates.AutoCAD.dll"
        Copy-Item -LiteralPath $source -Destination $dll
        $hash = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
        if ((Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash -ne $hash) { throw "copied DLL hash differs from source" }

        $report = Join-Path $hostDir "selftest-$Year.txt"
        $env:GBT_SELFTEST_REPORT_PATH = $report
        $scr = Join-Path $hostDir "run.scr"
        $commands = @("NETLOAD", ('"' + $dll.Replace("\", "/") + '"'), "GBTPANEL", "GBTRIBBON", "GBTUIACTION", "GBTSELFTEST")
        [System.IO.File]::WriteAllText($scr, (($commands -join "`r`n") + "`r`n"), [System.Text.Encoding]::ASCII)

        $run = Invoke-CoreConsole -Exe $entry.Exe -Script $scr -Seconds $TimeoutSeconds
        if ($run.TimedOut) { $problems.Add("timed out after $TimeoutSeconds s") }
        elseif ($run.ExitCode -ne 0) { $problems.Add("exit code $($run.ExitCode)") }
        if ($run.Output.Contains("Unknown command") -or $run.Output.Contains($UnknownCommandZh)) {
            $problems.Add("console reports an unknown command")
        }
        if ($Evidence) {
            [System.IO.File]::WriteAllText((Join-Path $Evidence "console-$Year.txt"), $run.Output, [System.Text.Encoding]::UTF8)
            if (Test-Path -LiteralPath $report) {
                Copy-Item -LiteralPath $report -Destination (Join-Path $Evidence "selftest-$Year.txt") -Force
            }
        }
        $passed = Test-Report -Report $report -Dll $dll -Problems $problems
    }
    catch {
        $problems.Add($_.Exception.Message)
    }
    finally {
        $env:GBT_SELFTEST_REPORT_PATH = $previousReport
    }

    $watch.Stop()
    $verdict = "PASS"
    if ($problems.Count -gt 0) { $verdict = "FAIL" }
    $prefix = ""
    if ($hash) { $prefix = $hash.Substring(0, 12) }
    Write-Host ("[{0}] AutoCAD {1}  section12PASS={2}  elapsed={3:N1}s  sha256={4}" -f $verdict, $Year, $passed, $watch.Elapsed.TotalSeconds, $prefix)
    Write-Host "       dll: $source"
    foreach ($problem in $problems) { Write-Host "       - $problem" }
    return ($problems.Count -eq 0)
}

$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not [System.IO.Path]::IsPathRooted($PluginRoot)) { $PluginRoot = Join-Path $repoRoot $PluginRoot }

# "powershell -File ... -Hosts 2018,2024" passes one comma-joined string.
$years = @($Hosts | ForEach-Object { $_ -split "," } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
if ($years.Count -eq 0) { throw "No host selected." }

$evidence = ""
if ($EvidenceDir) {
    $evidence = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($EvidenceDir)
    [void](New-Item -ItemType Directory -Path $evidence -Force)
    # Stale files from an earlier run must not pass for this run's evidence.
    foreach ($year in $years) {
        foreach ($name in @("selftest-$year.txt", "console-$year.txt")) {
            $old = Join-Path $evidence $name
            if (Test-Path -LiteralPath $old -PathType Leaf) { Remove-Item -LiteralPath $old -Force }
        }
    }
}

$runRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("gbt_v15_hosts_" + [guid]::NewGuid().ToString("N").Substring(0, 12))
if ($runRoot -match "[^\x20-\x7E]") { throw "TEMP must be an ASCII path for the script file: $runRoot" }

$failures = 0
try {
    [void](New-Item -ItemType Directory -Path $runRoot)
    foreach ($year in $years) {
        if (-not (Invoke-HostRun -Year $year -RunRoot $runRoot -Plugins $PluginRoot -Evidence $evidence)) { $failures++ }
    }
}
finally {
    if (Test-Path -LiteralPath $runRoot) {
        Remove-Item -LiteralPath $runRoot -Recurse -Force -ErrorAction SilentlyContinue
        if (Test-Path -LiteralPath $runRoot) { Write-Warning "Could not remove $runRoot" }
    }
}

Write-Host "$($years.Count - $failures) of $($years.Count) host(s) passed."
if ($failures -gt 0) { exit 1 }
exit 0
