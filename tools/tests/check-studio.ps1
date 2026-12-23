# Black-box delivery check of the pack studio exe: CLI contract and project -> xlsx -> release -> archive round trip.
# Windows PowerShell 5.1 compatible. This file is ASCII-only on purpose (PS 5.1 reads BOM-less scripts as ANSI);
# Chinese names are built from char codes.
[CmdletBinding()]
param(
    [string]$ExePath = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$RepoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$ExeName = 'GBTools' + [char]0x9662 + [char]0x6807 + [char]0x7BA1 + [char]0x7406 + [char]0x5668 + '.exe'
if (-not $ExePath) { $ExePath = Join-Path $RepoRoot ('artifacts\v1.5.0-studio\' + $ExeName) }
if (-not (Test-Path -LiteralPath $ExePath -PathType Leaf)) { throw ('Studio exe not found: ' + $ExePath) }
$ExePath = (Resolve-Path -LiteralPath $ExePath).ProviderPath

# Isolated directory with Chinese characters and spaces in its name.
$work = Join-Path ([System.IO.Path]::GetTempPath()) ('gbt studio ' + [char]0x4EA4 + [char]0x4ED8 + ' ' + [char]0x68C0 + [char]0x67E5 + ' ' + [guid]::NewGuid().ToString('N'))

function Invoke-Studio([int]$Expected, [string[]]$Arguments) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $exe
    $psi.Arguments = (($Arguments | ForEach-Object { '"' + $_ + '"' }) -join ' ')
    $psi.WorkingDirectory = $work
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardErrorEncoding = New-Object System.Text.UTF8Encoding($false)
    $p = [System.Diagnostics.Process]::Start($psi)
    $errTask = $p.StandardError.ReadToEndAsync()
    $buffer = New-Object System.IO.MemoryStream
    $copy = $p.StandardOutput.BaseStream.CopyToAsync($buffer)
    if (-not $p.WaitForExit(180000)) { try { $p.Kill() } catch { }; throw ('Timed out: ' + ($Arguments -join ' ')) }
    $p.WaitForExit()
    $copy.Wait()
    $bytes = $buffer.ToArray()
    if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) {
        throw 'stdout must be UTF-8 without BOM.'
    }
    $text = (New-Object System.Text.UTF8Encoding($false, $true)).GetString($bytes)
    if ($p.ExitCode -ne $Expected) {
        throw (($Arguments -join ' ') + ': exit ' + $p.ExitCode + ', expected ' + $Expected + [Environment]::NewLine + $text + $errTask.Result)
    }
    Write-Host ('  OK exit ' + $Expected + ': ' + $Arguments[0])
    return $text
}

function Invoke-StudioJson([int]$Expected, [string[]]$Arguments) {
    $text = Invoke-Studio $Expected $Arguments
    $json = (New-Object System.Web.Script.Serialization.JavaScriptSerializer).DeserializeObject($text)
    if ($json['ok'] -ne ($Expected -eq 0)) { throw (($Arguments -join ' ') + ': unexpected ok value: ' + $text) }
    return $json
}

function Assert-File([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw ('Expected output file is missing: ' + $Path) }
}

Add-Type -AssemblyName System.Web.Extensions
try {
    New-Item -ItemType Directory -Path $work | Out-Null
    $exe = Join-Path $work $ExeName
    Copy-Item -LiteralPath $ExePath -Destination $exe

    $proj = Join-Path $work 'project one'
    $proj2 = Join-Path $work 'project two'
    $book = Join-Path $work 'standard book.xlsx'
    $release = Join-Path $work 'release out'
    $pack = Join-Path $work 'demo pack.gbtpack'
    $name = 'Demo ' + [char]0x8BBE + [char]0x8BA1 + [char]0x9662

    $version = Invoke-StudioJson 0 @('--version')
    if ($version['version'] -ne '1.5.0') { throw ('Unexpected version: ' + $version['version']) }

    $help = Invoke-Studio 0 @('--help')
    if ($help.TrimStart().StartsWith('{') -or -not $help.Contains($ExeName) -or -not $help.Contains('--build-pack')) {
        throw ('Unexpected --help output: ' + $help)
    }

    Invoke-StudioJson 2 @('--unknown-flag') | Out-Null

    $created = Invoke-StudioJson 0 @('--new-project', '--id', 'demo-inst', '--name', $name, '--out', $proj)
    if ($created['packId'] -ne 'demo-inst') { throw ('Unexpected packId: ' + $created['packId']) }
    Assert-File (Join-Path $proj 'project.json')

    Invoke-StudioJson 0 @('--validate', $proj) | Out-Null
    Invoke-StudioJson 0 @('--export-xlsx', $proj, '--out', $book) | Out-Null
    Assert-File $book
    Invoke-StudioJson 0 @('--import-xlsx', $book, '--project', $proj, '--out', $proj2) | Out-Null
    Assert-File (Join-Path $proj2 'project.json')

    Invoke-StudioJson 0 @('--build-pack', $proj2, '--out', $release, '--archive', $pack) | Out-Null
    $manifest = Join-Path $release 'manifest.json'
    Assert-File $manifest
    Assert-File $pack
    Invoke-StudioJson 0 @('--validate', $release) | Out-Null
    Invoke-StudioJson 0 @('--validate', $pack) | Out-Null

    # An existing release must be refused and left untouched.
    $before = (Get-FileHash -LiteralPath $manifest).Hash
    Invoke-StudioJson 1 @('--build-pack', $proj2, '--out', $release) | Out-Null
    if ((Get-FileHash -LiteralPath $manifest).Hash -ne $before) { throw 'The existing release was modified.' }
}
finally {
    if (Test-Path -LiteralPath $work) {
        try { Remove-Item -LiteralPath $work -Recurse -Force }
        catch { Write-Warning ('Could not remove ' + $work + ': ' + $_.Exception.Message) }
    }
}
Write-Host 'STUDIO DELIVERY CHECK PASS'
