# Builds the GBTools v1.4 delivery folder: GBTools<installer>.exe + net48\ + net8.0-windows\ plugin DLLs.
# Windows PowerShell 5.1 compatible. This file is ASCII-only on purpose (PS 5.1 reads BOM-less scripts as ANSI);
# Chinese file names are built from char codes.
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$OutputDir = 'artifacts\v1.4.0',
    [switch]$SkipPluginBuild,
    # 4-part plugin version every shipped DLL must carry. Empty = read <AssemblyVersion> from GbtTemplates.csproj.
    [string]$ExpectedPluginVersion = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$RepoRoot = Split-Path -Parent $PSScriptRoot
$ExeName = 'GBTools' + [char]0x5B89 + [char]0x88C5 + [char]0x5668 + '.exe'   # "GBTools" + U+5B89 U+88C5 U+5668 (installer)
$DllName = 'GbtTemplates.AutoCAD.dll'
$Targets = @('net48', 'net8.0-windows')
$ForbiddenHostDlls = @('acmgd', 'acdbmgd', 'accoremgd', 'acmgdinternal', 'AdWindows', 'AcTcMgd', 'AcCui')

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
    # The installer is a GUI-subsystem exe: run it through Process so stdout/exit code are captured reliably.
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $Exe
    $psi.Arguments = (($Arguments | ForEach-Object { '"' + $_ + '"' }) -join ' ')
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = New-Object System.Text.UTF8Encoding($false)
    $psi.StandardErrorEncoding = New-Object System.Text.UTF8Encoding($false)
    $p = [System.Diagnostics.Process]::Start($psi)
    $errTask = $p.StandardError.ReadToEndAsync()
    $out = $p.StandardOutput.ReadToEnd()
    if (-not $p.WaitForExit(120000)) { try { $p.Kill() } catch { }; throw ('Timed out: ' + $Exe) }
    $p.WaitForExit()
    return New-Object PSObject -Property @{ ExitCode = $p.ExitCode; Out = $out; Err = $errTask.Result }
}

function Get-ProjectAssemblyVersion {
    $csproj = Join-Path $RepoRoot 'src\GbtTemplates\GbtTemplates.csproj'
    if (-not (Test-Path -LiteralPath $csproj -PathType Leaf)) { throw ('Plugin project not found: ' + $csproj) }
    [xml]$doc = Get-Content -LiteralPath $csproj -Raw
    foreach ($pg in @($doc.Project.PropertyGroup)) {
        $node = $pg.SelectSingleNode('AssemblyVersion')
        if ($null -ne $node -and $node.InnerText.Trim()) { return $node.InnerText.Trim() }
    }
    throw ('No <AssemblyVersion> in ' + $csproj)
}

function Assert-PluginDllVersion([string]$Path, [string]$Expected) {
    # Reads metadata only (no load): AssemblyVersion and the Win32 FileVersion resource must both match.
    $asmVersion = [System.Reflection.AssemblyName]::GetAssemblyName($Path).Version.ToString()
    $fileVersion = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($Path).FileVersion
    if ($asmVersion -ne $Expected) { throw ('AssemblyVersion ' + $asmVersion + ' != expected ' + $Expected + ': ' + $Path) }
    if ($fileVersion -ne $Expected) { throw ('FileVersion ' + $fileVersion + ' != expected ' + $Expected + ': ' + $Path) }
    Write-Host ('  ' + $Path + ' AssemblyVersion=' + $asmVersion + ' FileVersion=' + $fileVersion + ' OK')
}

if (-not $ExpectedPluginVersion) { $ExpectedPluginVersion = Get-ProjectAssemblyVersion }
Write-Host ('Expected plugin version: ' + $ExpectedPluginVersion)

Push-Location $RepoRoot
$staging = $null
try {
    # 1. Plugin (both target frameworks; output has no configuration subfolder).
    if (-not $SkipPluginBuild) {
        Invoke-Checked 'dotnet' @('build', 'src\GbtTemplates\GbtTemplates.csproj', '-c', $Configuration, '-p:CadTarget=AutoCAD', '--nologo')
    }
    # 2. Installer (net48, x64).
    Invoke-Checked 'dotnet' @('build', 'installer\src\GBToolsInstaller.csproj', '-c', $Configuration, '-p:Platform=x64', '--nologo')

    $exeSource = Join-Path $RepoRoot ('installer\src\bin\x64\' + $Configuration + '\net48\' + $ExeName)
    if (-not (Test-Path -LiteralPath $exeSource -PathType Leaf)) { throw ('Installer exe not found: ' + $exeSource) }
    $dllSources = @{}
    foreach ($t in $Targets) {
        $dll = Join-Path $RepoRoot ('src\GbtTemplates\bin\AutoCAD\' + $t + '\' + $DllName)
        if (-not (Test-Path -LiteralPath $dll -PathType Leaf)) { throw ('Plugin DLL not found: ' + $dll) }
        $dllSources[$t] = $dll
    }

    # 3. Stage exactly three files.
    $out = Resolve-RepoPath $OutputDir
    $parent = Split-Path -Parent $out
    if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Path $parent | Out-Null }
    $staging = Join-Path $parent ('.staging-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $staging | Out-Null
    Copy-Item -LiteralPath $exeSource -Destination (Join-Path $staging $ExeName)
    foreach ($t in $Targets) {
        New-Item -ItemType Directory -Path (Join-Path $staging $t) | Out-Null
        Copy-Item -LiteralPath $dllSources[$t] -Destination (Join-Path (Join-Path $staging $t) $DllName)
    }

    # 4. Validate staging.
    $expected = @($ExeName, ('net48\' + $DllName), ('net8.0-windows\' + $DllName)) | Sort-Object
    $actual = @(Get-ChildItem -LiteralPath $staging -Recurse -File | ForEach-Object { $_.FullName.Substring($staging.Length + 1) }) | Sort-Object
    if ($actual.Count -ne 3) { throw ('Staging must contain exactly 3 files, found ' + $actual.Count + ': ' + ($actual -join ', ')) }
    for ($i = 0; $i -lt 3; $i++) {
        if ($actual[$i] -ne $expected[$i]) { throw ('Unexpected staging file: ' + $actual[$i]) }
    }
    foreach ($f in Get-ChildItem -LiteralPath $staging -Recurse -File) {
        $base = [System.IO.Path]::GetFileNameWithoutExtension($f.Name)
        if ($ForbiddenHostDlls -contains $base) { throw ('Autodesk host DLL must not be shipped: ' + $f.Name) }
        if ($f.Extension -eq '.pdb' -or $f.Extension -eq '.config') { throw ('Forbidden file in delivery: ' + $f.Name) }
    }

    # 5. Real plugin DLL versions in staging (AssemblyVersion + FileVersion).
    foreach ($t in $Targets) {
        Assert-PluginDllVersion (Join-Path (Join-Path $staging $t) $DllName) $ExpectedPluginVersion
    }

    # 6. Smoke test the staged exe: info must succeed and report both targets valid with the expected version.
    Add-Type -AssemblyName System.Web.Extensions
    $r = Invoke-Exe (Join-Path $staging $ExeName) @('info')
    if ($r.ExitCode -ne 0) { throw ('info exited with ' + $r.ExitCode + ': ' + $r.Err) }
    $json = (New-Object System.Web.Script.Serialization.JavaScriptSerializer).DeserializeObject($r.Out)
    if ($json['ok'] -ne $true) { throw ('info returned ok=false: ' + $r.Out) }
    $seen = @{}
    foreach ($t in $json['targets']) {
        if ($t['exists'] -ne $true -or $t['valid'] -ne $true) { throw ('Target ' + $t['id'] + ' invalid: ' + $t['reason']) }
        if ($t['version'] -ne $ExpectedPluginVersion) { throw ('Target ' + $t['id'] + ' version ' + $t['version'] + ' != expected ' + $ExpectedPluginVersion) }
        $seen[[string]$t['id']] = $true
        Write-Host ('  ' + $t['id'] + ' ' + $t['version'] + ' OK')
    }
    if (@($json['targets']).Count -ne 2) { throw 'info must report exactly 2 targets.' }
    foreach ($t in $Targets) { if (-not $seen.ContainsKey($t)) { throw ('info did not report target ' + $t) } }

    # 7. Promote. An existing output folder is replaced only if it holds nothing but delivery files.
    if (Test-Path -LiteralPath $out) {
        $old = @(Get-ChildItem -LiteralPath $out -Recurse -File | ForEach-Object { $_.FullName.Substring($out.Length + 1) })
        foreach ($f in $old) {
            if ($expected -notcontains $f) { throw ('Refusing to replace ' + $out + ': unexpected file ' + $f) }
        }
        Remove-Item -LiteralPath $out -Recurse -Force
    }
    Move-Item -LiteralPath $staging -Destination $out
    $staging = $null
    Write-Host ('BUILD OK -> ' + $out)
}
finally {
    if ($staging -and (Test-Path -LiteralPath $staging)) { Remove-Item -LiteralPath $staging -Recurse -Force }
    Pop-Location
}
