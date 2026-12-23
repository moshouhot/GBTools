# Builds the GBTools v1.5.0 pack studio delivery folder: exactly one net48 x64 exe.
# Windows PowerShell 5.1 compatible. This file is ASCII-only on purpose (PS 5.1 reads BOM-less scripts as ANSI);
# the Chinese exe name is built from char codes.
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$OutputDir = 'artifacts\v1.5.0-studio'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$RepoRoot = Split-Path -Parent $PSScriptRoot
$ExeName = 'GBTools' + [char]0x9662 + [char]0x6807 + [char]0x7BA1 + [char]0x7406 + [char]0x5668 + '.exe'
$ExpectedVersion = '1.5.0'

function Invoke-Checked([string]$File, [string[]]$Arguments) {
    Write-Host ('> ' + $File + ' ' + ($Arguments -join ' '))
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw ($File + ' failed with exit code ' + $LASTEXITCODE) }
}

function Resolve-RepoPath([string]$Path) {
    if ([System.IO.Path]::IsPathRooted($Path)) { return [System.IO.Path]::GetFullPath($Path) }
    return [System.IO.Path]::GetFullPath((Join-Path $RepoRoot $Path))
}

function Invoke-Exe([string]$Exe, [string[]]$Arguments) {
    # GUI-subsystem exe: run it through Process and keep the raw stdout bytes to check the encoding.
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $Exe
    $psi.Arguments = (($Arguments | ForEach-Object { '"' + $_ + '"' }) -join ' ')
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardErrorEncoding = New-Object System.Text.UTF8Encoding($false)
    $p = [System.Diagnostics.Process]::Start($psi)
    $errTask = $p.StandardError.ReadToEndAsync()
    $buffer = New-Object System.IO.MemoryStream
    $copy = $p.StandardOutput.BaseStream.CopyToAsync($buffer)
    if (-not $p.WaitForExit(120000)) { try { $p.Kill() } catch { }; throw ('Timed out: ' + $Exe) }
    $p.WaitForExit()
    $copy.Wait()
    $bytes = $buffer.ToArray()
    if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) {
        throw 'stdout must be UTF-8 without BOM.'
    }
    $strict = New-Object System.Text.UTF8Encoding($false, $true)
    return New-Object PSObject -Property @{ ExitCode = $p.ExitCode; Out = $strict.GetString($bytes); Err = $errTask.Result }
}

Push-Location $RepoRoot
$staging = $null
try {
    # 1. Build the studio (net48, x64).
    Invoke-Checked 'dotnet' @('build', 'tools\src\GBToolsPackStudio.csproj', '-c', $Configuration, '-p:Platform=x64', '--nologo')

    $exeSource = Join-Path $RepoRoot ('tools\src\bin\x64\' + $Configuration + '\net48\' + $ExeName)
    if (-not (Test-Path -LiteralPath $exeSource -PathType Leaf)) { throw ('Studio exe not found: ' + $exeSource) }

    # 2. Stage exactly one file.
    $out = (Resolve-RepoPath $OutputDir).TrimEnd('\')
    $parent = Split-Path -Parent $out
    if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Path $parent | Out-Null }
    $staging = Join-Path $parent ('.staging-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $staging | Out-Null
    Copy-Item -LiteralPath $exeSource -Destination (Join-Path $staging $ExeName)

    $actual = @(Get-ChildItem -LiteralPath $staging -Recurse -Force)
    if ($actual.Count -ne 1 -or $actual[0].Name -ne $ExeName) {
        throw ('Staging must contain only ' + $ExeName + ', found: ' + (($actual | ForEach-Object { $_.Name }) -join ', '))
    }

    # 3. Smoke test the staged exe (it must run without any file beside it).
    Add-Type -AssemblyName System.Web.Extensions
    $v = Invoke-Exe (Join-Path $staging $ExeName) @('--version')
    if ($v.ExitCode -ne 0) { throw ('--version exited with ' + $v.ExitCode + ': ' + $v.Err) }
    $json = (New-Object System.Web.Script.Serialization.JavaScriptSerializer).DeserializeObject($v.Out)
    if ($json['ok'] -ne $true) { throw ('--version returned ok=false: ' + $v.Out) }
    if ($json['version'] -ne $ExpectedVersion) { throw ('--version reported ' + $json['version'] + ', expected ' + $ExpectedVersion) }

    $h = Invoke-Exe (Join-Path $staging $ExeName) @('--help')
    if ($h.ExitCode -ne 0) { throw ('--help exited with ' + $h.ExitCode + ': ' + $h.Err) }
    if (-not $h.Out.Contains($ExeName) -or -not $h.Out.Contains('--build-pack')) { throw ('Unexpected --help output: ' + $h.Out) }

    # 4. Promote. An existing output folder is replaced only if it holds nothing but the studio exe.
    $old = $null
    if (Test-Path -LiteralPath $out) {
        if (-not (Test-Path -LiteralPath $out -PathType Container)) { throw ('Output path is a file: ' + $out) }
        foreach ($item in @(Get-ChildItem -LiteralPath $out -Force)) {
            if ($item.PSIsContainer -or $item.Name -ne $ExeName) {
                throw ('Refusing to replace ' + $out + ': unexpected entry ' + $item.Name)
            }
        }
        $old = Join-Path $parent ('.old-' + [guid]::NewGuid().ToString('N'))
        [System.IO.Directory]::Move($out, $old)
    }
    try { [System.IO.Directory]::Move($staging, $out) }
    catch {
        if ($old) { [System.IO.Directory]::Move($old, $out) }
        throw
    }
    $staging = $null
    if ($old) { Remove-Item -LiteralPath $old -Recurse -Force }
    Write-Host ('BUILD OK -> ' + (Join-Path $out $ExeName))
}
finally {
    if ($staging -and (Test-Path -LiteralPath $staging)) { Remove-Item -LiteralPath $staging -Recurse -Force }
    Pop-Location
}
