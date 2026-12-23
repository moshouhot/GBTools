# Builds and verifies the unified GBTools v1.5.0 local delivery folder (strictly 4 files):
#   GBTools<installer>.exe
#   GBTools<studio>.exe
#   net48\GbtTemplates.AutoCAD.dll
#   net8.0-windows\GbtTemplates.AutoCAD.dll
# Windows PowerShell 5.1 compatible. Pure 7-bit ASCII only (Chinese file names built from char codes).
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$OutputDir = 'artifacts\v1.5.0',
    [string]$ExpectedPluginVersion = '',
    [switch]$SkipHostTests,
    [string]$HostEvidenceDir = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$RepoRoot = Split-Path -Parent $PSScriptRoot
$InstallerExeName = 'GBTools' + [char]0x5B89 + [char]0x88C5 + [char]0x5668 + '.exe'
$StudioExeName = 'GBTools' + [char]0x9662 + [char]0x6807 + [char]0x7BA1 + [char]0x7406 + [char]0x5668 + '.exe'
$DllName = 'GbtTemplates.AutoCAD.dll'
$Targets = @('net48', 'net8.0-windows')
$ForbiddenHostDlls = @('acmgd', 'acdbmgd', 'accoremgd', 'acmgdinternal', 'AdWindows', 'AcWindows', 'AcTcMgd', 'AcCui')

function Resolve-RepoPath([string]$Path) {
    if ([System.IO.Path]::IsPathRooted($Path)) { return [System.IO.Path]::GetFullPath($Path) }
    return [System.IO.Path]::GetFullPath((Join-Path $RepoRoot $Path))
}

function Invoke-PsScript([string]$ScriptRelativePath, [string[]]$Arguments) {
    $scriptFull = Resolve-RepoPath $ScriptRelativePath
    if (-not (Test-Path -LiteralPath $scriptFull -PathType Leaf)) {
        throw ('Script not found: ' + $scriptFull)
    }
    $allArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $scriptFull) + $Arguments
    Write-Host ('> powershell.exe ' + $ScriptRelativePath + ' ' + ($Arguments -join ' '))
    & powershell.exe @allArgs
    if ($LASTEXITCODE -ne 0) {
        throw ($ScriptRelativePath + ' failed with exit code ' + $LASTEXITCODE)
    }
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
    $asmVersion = [System.Reflection.AssemblyName]::GetAssemblyName($Path).Version.ToString()
    $fileVersion = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($Path).FileVersion
    if ($asmVersion -ne $Expected) { throw ('AssemblyVersion ' + $asmVersion + ' != expected ' + $Expected + ': ' + $Path) }
    if ($fileVersion -ne $Expected) { throw ('FileVersion ' + $fileVersion + ' != expected ' + $Expected + ': ' + $Path) }
    Write-Host ('  [OK] ' + $Path + ' AssemblyVersion=' + $asmVersion + ' FileVersion=' + $fileVersion)
}

if (-not $ExpectedPluginVersion) { $ExpectedPluginVersion = Get-ProjectAssemblyVersion }
$Out = (Resolve-RepoPath $OutputDir).TrimEnd('\')
$Parent = Split-Path -Parent $Out
$ExpectedFiles = @(
    $InstallerExeName,
    $StudioExeName,
    ('net48\' + $DllName),
    ('net8.0-windows\' + $DllName)
) | Sort-Object

Write-Host ('=== GBTools v1.5.0 Unified Local Release Build ===')
Write-Host ('Configuration         : ' + $Configuration)
Write-Host ('OutputDir             : ' + $Out)
Write-Host ('ExpectedPluginVersion : ' + $ExpectedPluginVersion)

$stageRoot = $null
Push-Location $RepoRoot
try {
    # 1. Build dual-TFM AutoCAD plugin and run dual-TFM plugin unit tests.
    Invoke-PsScript 'scripts\build-all.ps1' @('-Configuration', $Configuration)

    # 2. Create run-scoped staging directories.
    if (-not (Test-Path -LiteralPath $Parent)) { New-Item -ItemType Directory -Path $Parent | Out-Null }
    $stageRoot = Join-Path $Parent ('.v15-stage-' + [guid]::NewGuid().ToString('N'))
    $installerStage = Join-Path $stageRoot 'installer'
    $studioStage = Join-Path $stageRoot 'studio'
    $candidate = Join-Path $stageRoot 'candidate'
    New-Item -ItemType Directory -Path $stageRoot | Out-Null
    New-Item -ItemType Directory -Path $candidate | Out-Null

    # 3. Build and validate installer (3-file contract) and pack studio (1-file contract) in isolated stages.
    Invoke-PsScript 'scripts\build-installer.ps1' @(
        '-Configuration', $Configuration,
        '-OutputDir', $installerStage,
        '-SkipPluginBuild',
        '-ExpectedPluginVersion', $ExpectedPluginVersion
    )
    Invoke-PsScript 'scripts\build-studio.ps1' @(
        '-Configuration', $Configuration,
        '-OutputDir', $studioStage
    )

    Invoke-PsScript 'installer\tests\check-delivery.ps1' @(
        '-ExePath', (Join-Path $installerStage $InstallerExeName),
        '-ExpectedPluginVersion', $ExpectedPluginVersion
    )
    Invoke-PsScript 'tools\tests\check-studio.ps1' @(
        '-ExePath', (Join-Path $studioStage $StudioExeName)
    )

    # 4. Assemble unified 4-file candidate directory.
    Copy-Item -LiteralPath (Join-Path $installerStage $InstallerExeName) -Destination (Join-Path $candidate $InstallerExeName)
    Copy-Item -LiteralPath (Join-Path $studioStage $StudioExeName) -Destination (Join-Path $candidate $StudioExeName)
    foreach ($t in $Targets) {
        $dstDir = Join-Path $candidate $t
        New-Item -ItemType Directory -Path $dstDir | Out-Null
        Copy-Item -LiteralPath (Join-Path (Join-Path $installerStage $t) $DllName) -Destination (Join-Path $dstDir $DllName)
    }

    # 5. Strictly validate candidate directory contents (exactly 4 files, zero PDB/config/host DLLs).
    $actualFiles = @(Get-ChildItem -LiteralPath $candidate -Recurse -Force -File | ForEach-Object { $_.FullName.Substring($candidate.Length + 1) }) | Sort-Object
    if ($actualFiles.Count -ne 4) {
        throw ('Candidate must contain exactly 4 files, found ' + $actualFiles.Count + ': ' + ($actualFiles -join ', '))
    }
    for ($i = 0; $i -lt 4; $i++) {
        if ($actualFiles[$i] -ne $ExpectedFiles[$i]) {
            throw ('Unexpected candidate file: ' + $actualFiles[$i] + ' (expected ' + $ExpectedFiles[$i] + ')')
        }
    }
    foreach ($f in Get-ChildItem -LiteralPath $candidate -Recurse -File) {
        $base = [System.IO.Path]::GetFileNameWithoutExtension($f.Name)
        if ($ForbiddenHostDlls -contains $base) { throw ('Forbidden Autodesk host DLL in candidate: ' + $f.Name) }
        if ($f.Extension -eq '.pdb' -or $f.Extension -eq '.config' -or $f.Extension -eq '.xml') {
            throw ('Forbidden file in candidate: ' + $f.Name)
        }
    }
    foreach ($t in $Targets) {
        Assert-PluginDllVersion (Join-Path (Join-Path $candidate $t) $DllName) $ExpectedPluginVersion
    }

    # 6. Re-verify both black-box delivery checks directly against the unified 4-file candidate.
    Invoke-PsScript 'installer\tests\check-delivery.ps1' @(
        '-ExePath', (Join-Path $candidate $InstallerExeName),
        '-ExpectedPluginVersion', $ExpectedPluginVersion
    )
    Invoke-PsScript 'tools\tests\check-studio.ps1' @(
        '-ExePath', (Join-Path $candidate $StudioExeName)
    )

    # 7. Atomic publish into OutputDir (refuse if existing directory contains any unexpected file).
    $backup = $null
    if (Test-Path -LiteralPath $Out) {
        if (-not (Test-Path -LiteralPath $Out -PathType Container)) {
            throw ('Output path exists and is not a directory: ' + $Out)
        }
        $existingDirs = @(Get-ChildItem -LiteralPath $Out -Recurse -Force -Directory | ForEach-Object { $_.FullName.Substring($Out.Length + 1) })
        foreach ($dirRel in $existingDirs) {
            if ($Targets -notcontains $dirRel) {
                throw ('Refusing to overwrite ' + $Out + ': unexpected directory present: ' + $dirRel)
            }
        }
        $existing = @(Get-ChildItem -LiteralPath $Out -Recurse -Force -File | ForEach-Object { $_.FullName.Substring($Out.Length + 1) })
        foreach ($rel in $existing) {
            if ($ExpectedFiles -notcontains $rel) {
                throw ('Refusing to overwrite ' + $Out + ': unexpected file present: ' + $rel)
            }
        }
        $backup = Join-Path $Parent ('.v15-old-' + [guid]::NewGuid().ToString('N'))
        [System.IO.Directory]::Move($Out, $backup)
    }
    try {
        [System.IO.Directory]::Move($candidate, $Out)
    }
    catch {
        if ($backup -and (Test-Path -LiteralPath $backup)) {
            [System.IO.Directory]::Move($backup, $Out)
        }
        throw
    }
    if ($backup -and (Test-Path -LiteralPath $backup)) {
        Remove-Item -LiteralPath $backup -Recurse -Force
    }
    Write-Host ('RELEASE DIRECTORY READY -> ' + $Out)

    # 8. Run 4-host live AutoCAD self-tests directly against the shipped DLLs in OutputDir.
    if (-not $SkipHostTests) {
        $hostArgs = @('-PluginRoot', $Out)
        if ($HostEvidenceDir) {
            $hostArgs += @('-EvidenceDir', (Resolve-RepoPath $HostEvidenceDir))
        }
        Invoke-PsScript 'scripts\test-v15-hosts.ps1' $hostArgs
    }

    Write-Host ('=== V1.5.0 UNIFIED LOCAL RELEASE PASS -> ' + $Out + ' ===')
}
finally {
    if ($stageRoot -and (Test-Path -LiteralPath $stageRoot)) {
        Remove-Item -LiteralPath $stageRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
    Pop-Location
}
