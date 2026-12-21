$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $root 'GbtTemplates.csproj'

Write-Host '=== Build BricsCAD 27 ==='
dotnet build $project -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw 'BricsCAD build failed' }

Write-Host '=== Build AutoCAD 2026 ==='
dotnet build $project -c Release -p:CadTarget=AutoCAD --nologo
if ($LASTEXITCODE -ne 0) { throw 'AutoCAD build failed' }

Write-Host ''
Write-Host 'BricsCAD : ' (Join-Path $root 'bin\BricsCAD\GbtTemplates.dll')
Write-Host 'AutoCAD  : ' (Join-Path $root 'bin\AutoCAD\GbtTemplates.AutoCAD.dll')
