param(
    [switch]$IncludeBricsCAD,
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'src\GbtTemplates\GbtTemplates.csproj'
$tests = Join-Path $repo 'tests\GbtTemplates.Tests\GbtTemplates.Tests.csproj'
$projectDir = Split-Path -Parent $project

Write-Host '=== Build AutoCAD (net48: 2015-2024, net8.0-windows: 2025-2026) ==='
dotnet build $project -c $Configuration -p:CadTarget=AutoCAD --nologo
if ($LASTEXITCODE -ne 0) { throw 'AutoCAD build failed' }

foreach ($tfm in @('net48', 'net8.0-windows')) {
    $out = Join-Path $projectDir "bin\AutoCAD\$tfm"
    $dll = Join-Path $out 'GbtTemplates.AutoCAD.dll'
    if (-not (Test-Path $dll)) { throw "Missing output: $dll" }
    # Allowlist: any other DLL (AcMgd, AcCoreMgd, AcDbMgd, AcWindows, AdWindows, AcCui, AcTcMgd, third party) is a leak.
    $allowed = (Get-Item -LiteralPath $dll).FullName
    $leaked = @(Get-ChildItem -LiteralPath $out -Recurse -File -Filter '*.dll' | Where-Object { $_.FullName -ne $allowed })
    if ($leaked.Count -gt 0) { throw "Unexpected DLLs in ${out}: $($leaked.FullName -join ', ')" }
    Write-Host "AutoCAD $tfm : $dll"
}

Write-Host '=== Test (net48 + net8.0-windows) ==='
dotnet test $tests -c $Configuration --nologo
if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }

if ($IncludeBricsCAD) {
    Write-Host '=== Build BricsCAD (net8.0-windows) ==='
    # Separate intermediate dir so restore/compile state never mixes with the AutoCAD build.
    dotnet build $project -c $Configuration -p:CadTarget=BricsCAD '-p:BaseIntermediateOutputPath=obj\BricsCAD\' --nologo
    if ($LASTEXITCODE -ne 0) { throw 'BricsCAD build failed' }
    Write-Host 'BricsCAD : ' (Join-Path $projectDir 'bin\BricsCAD\GbtTemplates.dll')
}
