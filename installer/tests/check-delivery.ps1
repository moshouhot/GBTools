# Black-box delivery check for the built GBTools installer exe (Windows PowerShell 5.1).
# Every registry-touching case uses --demo-dir in an isolated temp folder: this script NEVER writes the live Windows registry.
# ASCII-only on purpose (PS 5.1 reads BOM-less scripts as ANSI); Chinese names are built from char codes.
# JSON is parsed with JavaScriptSerializer because ConvertFrom-Json in PS 5.1 rejects the empty "" (default value) key.
[CmdletBinding()]
param(
    [string]$ExePath = ('artifacts\v1.4.0\GBTools' + [char]0x5B89 + [char]0x88C5 + [char]0x5668 + '.exe'),
    # 4-part plugin version the real delivery DLLs must carry. Empty = read <AssemblyVersion> from GbtTemplates.csproj.
    [string]$ExpectedPluginVersion = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
Add-Type -AssemblyName System.Web.Extensions

$RepoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (-not [System.IO.Path]::IsPathRooted($ExePath)) { $ExePath = Join-Path $RepoRoot $ExePath }
$ExePath = [System.IO.Path]::GetFullPath($ExePath)
if (-not (Test-Path -LiteralPath $ExePath -PathType Leaf)) { Write-Host ('Installer exe not found: ' + $ExePath); exit 1 }
$SourceDir = Split-Path -Parent $ExePath
$ExeName = Split-Path -Leaf $ExePath
$DllName = 'GbtTemplates.AutoCAD.dll'
$SrcDll = @{ 'net48' = (Join-Path $SourceDir ('net48\' + $DllName)); 'net8.0-windows' = (Join-Path $SourceDir ('net8.0-windows\' + $DllName)) }
foreach ($k in $SrcDll.Keys) { if (-not (Test-Path -LiteralPath $SrcDll[$k])) { Write-Host ('Plugin DLL not found: ' + $SrcDll[$k]); exit 1 } }

if (-not $ExpectedPluginVersion) {
    $csproj = Join-Path $RepoRoot 'src\GbtTemplates\GbtTemplates.csproj'
    if (-not (Test-Path -LiteralPath $csproj -PathType Leaf)) { Write-Host ('Plugin project not found: ' + $csproj); exit 1 }
    [xml]$csprojXml = Get-Content -LiteralPath $csproj -Raw
    foreach ($pg in @($csprojXml.Project.PropertyGroup)) {
        $node = $pg.SelectSingleNode('AssemblyVersion')
        if ($null -ne $node -and $node.InnerText.Trim()) { $ExpectedPluginVersion = $node.InnerText.Trim(); break }
    }
    if (-not $ExpectedPluginVersion) { Write-Host ('No <AssemblyVersion> in ' + $csproj); exit 1 }
}
Write-Host ('Expected plugin version: ' + $ExpectedPluginVersion)

$Ser = New-Object System.Web.Script.Serialization.JavaScriptSerializer
$Ser.MaxJsonLength = [int]::MaxValue
$Ser.RecursionLimit = 256
$Utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$ChineseDir = [string]([char]0x4E2D) + [char]0x6587 + ' ' + [char]0x6D4B + [char]0x8BD5 + [char]0x76EE + [char]0x5F55   # "Chinese test dir" with a space
$Root = Join-Path ([System.IO.Path]::GetTempPath()) ('GBToolsDeliveryCheck-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $Root | Out-Null

$Std = 'R24.3/ACAD-7101:804'
$StdKey = 'HKCU\Software\Autodesk\AutoCAD\R24.3\ACAD-7101:804\Applications\GBTools'
$Conflict = 'R24.2/ACAD-6101:804'
$ConflictKey = 'HKCU\Software\Autodesk\AutoCAD\R24.2\ACAD-6101:804\Applications\GBTools'

# ------------------------------------------------------------------ helpers

function Assert([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }

function New-Delivery([string]$Name, [string]$Net48 = 'net48', [string]$Net8 = 'net8.0-windows') {
    # $Net48/$Net8: source DLL to place at that target ('' = absent). Values may be 'net48', 'net8.0-windows' or a file path.
    $dir = Join-Path $Root $Name
    New-Item -ItemType Directory -Path $dir | Out-Null
    Copy-Item -LiteralPath $ExePath -Destination (Join-Path $dir $ExeName)
    $map = @{ 'net48' = $Net48; 'net8.0-windows' = $Net8 }
    foreach ($t in $map.Keys) {
        $src = $map[$t]
        if (-not $src) { continue }
        if ($SrcDll.ContainsKey($src)) { $src = $SrcDll[$src] }
        New-Item -ItemType Directory -Path (Join-Path $dir $t) | Out-Null
        Copy-Item -LiteralPath $src -Destination (Join-Path (Join-Path $dir $t) $DllName)
    }
    return $dir
}

function Invoke-Installer([string]$Dir, [string[]]$Arguments, [string]$WorkingDirectory = $Root) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = Join-Path $Dir $ExeName
    $psi.Arguments = (($Arguments | ForEach-Object { '"' + $_ + '"' }) -join ' ')
    $psi.WorkingDirectory = $WorkingDirectory
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = $Utf8NoBom
    $psi.StandardErrorEncoding = $Utf8NoBom
    $p = [System.Diagnostics.Process]::Start($psi)
    $errTask = $p.StandardError.ReadToEndAsync()
    $out = $p.StandardOutput.ReadToEnd()
    if (-not $p.WaitForExit(120000)) { try { $p.Kill() } catch { }; throw ('Installer timed out: ' + ($Arguments -join ' ')) }
    $p.WaitForExit()
    $json = $null
    if ($out.Trim()) { $json = $Ser.DeserializeObject($out) }
    return New-Object PSObject -Property @{ ExitCode = $p.ExitCode; Out = $out; Err = $errTask.Result; Json = $json }
}

function Expect([object]$Result, [int]$ExitCode, [string]$What) {
    Assert ($Result.ExitCode -eq $ExitCode) ($What + ': expected exit ' + $ExitCode + ', got ' + $Result.ExitCode + ' ' + $Result.Out + ' ' + $Result.Err)
    Assert ($null -ne $Result.Json) ($What + ': no JSON on stdout')
}

function Get-Target([object]$Json, [string]$Id) { foreach ($t in $Json['targets']) { if ($t['id'] -eq $Id) { return $t } }; return $null }

function Assert-Target([object]$Json, [string]$Id, [bool]$Exists, [bool]$Valid) {
    $t = Get-Target $Json $Id
    Assert ($null -ne $t) ('missing target ' + $Id)
    Assert ($t['exists'] -eq $Exists) ($Id + ': exists=' + $t['exists'] + ', expected ' + $Exists)
    Assert ($t['valid'] -eq $Valid) ($Id + ': valid=' + $t['valid'] + ', expected ' + $Valid + ' (' + $t['reason'] + ')')
}

function New-Demo([string]$Dir, [string]$Name) {
    $demo = Join-Path $Root $Name
    Expect (Invoke-Installer $Dir @('--demo-dir', $demo, 'demo-init')) 0 'demo-init'
    return $demo
}

function Read-Registry([string]$Demo) { return $Ser.DeserializeObject([System.IO.File]::ReadAllText((Join-Path $Demo 'registry.json'), $Utf8NoBom)) }
function Read-Bytes([string]$Demo) { return [Convert]::ToBase64String([System.IO.File]::ReadAllBytes((Join-Path $Demo 'registry.json'))) }

function Get-Node([object]$Tree, [string]$Path) {
    $n = $Tree
    foreach ($seg in $Path.Split('\')) {
        if ($null -eq $n) { return $null }
        $c = $n['Children']
        if ($null -eq $c -or -not $c.ContainsKey($seg)) { return $null }
        $n = $c[$seg]
    }
    return $n
}

function Canon([object]$Value) {
    # Order-independent canonical text of a deserialized JSON value (sorted keys, ordinal).
    if ($null -eq $Value) { return 'null' }
    if ($Value -is [string]) { return $Ser.Serialize($Value) }
    if ($Value -is [System.Collections.IDictionary]) {
        [string[]]$keys = @($Value.Keys)
        [Array]::Sort($keys, [StringComparer]::Ordinal)
        $parts = foreach ($k in $keys) { $Ser.Serialize($k) + ':' + (Canon $Value[$k]) }
        return '{' + (@($parts) -join ',') + '}'
    }
    if ($Value -is [System.Collections.IEnumerable]) {
        $parts = foreach ($item in $Value) { Canon $item }
        return '[' + (@($parts) -join ',') + ']'
    }
    return $Ser.Serialize($Value)
}

function Get-Instance([object]$Json, [string]$Id) { foreach ($i in $Json['instances']) { if ($i['id'] -eq $Id) { return $i } }; return $null }

function Write-Utf8([string]$Path, [string]$Text) { [System.IO.File]::WriteAllText($Path, $Text, $Utf8NoBom) }

# ------------------------------------------------------------------ cases

$Cases = New-Object System.Collections.ArrayList
function Case([string]$Id, [string]$Title, [scriptblock]$Body) { [void]$Cases.Add(@{ Id = $Id; Title = $Title; Body = $Body }) }

Case 'I01' 'exe alone: both targets missing' {
    $d = New-Delivery 'i01' '' ''
    $r = Invoke-Installer $d @('info'); Expect $r 0 'info'
    Assert ($r.Json['ok'] -eq $true) 'info ok=false'
    Assert-Target $r.Json 'net48' $false $false
    Assert-Target $r.Json 'net8.0-windows' $false $false
}
Case 'I02' 'only net48 present' {
    $d = New-Delivery 'i02' 'net48' ''
    $r = Invoke-Installer $d @('info'); Expect $r 0 'info'
    Assert-Target $r.Json 'net48' $true $true
    Assert-Target $r.Json 'net8.0-windows' $false $false
}
Case 'I03' 'only net8.0-windows present' {
    $d = New-Delivery 'i03' '' 'net8.0-windows'
    $r = Invoke-Installer $d @('info'); Expect $r 0 'info'
    Assert-Target $r.Json 'net48' $false $false
    Assert-Target $r.Json 'net8.0-windows' $true $true
}
Case 'I04' 'full delivery: both valid' {
    $d = New-Delivery 'i04'
    $r = Invoke-Installer $d @('info'); Expect $r 0 'info'
    Assert ($r.Json['ok'] -eq $true) 'info ok=false'
    Assert-Target $r.Json 'net48' $true $true
    Assert-Target $r.Json 'net8.0-windows' $true $true
}
Case 'V01' 'real delivery DLLs carry the expected plugin version' {
    # Positive check on the real delivery only; mismatch/missing cases (I01-I06) are not version-checked.
    foreach ($k in @('net48', 'net8.0-windows')) {
        $asmVersion = [System.Reflection.AssemblyName]::GetAssemblyName($SrcDll[$k]).Version.ToString()
        $fileVersion = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($SrcDll[$k]).FileVersion
        Assert ($asmVersion -eq $ExpectedPluginVersion) ($k + ': AssemblyVersion ' + $asmVersion + ' != ' + $ExpectedPluginVersion)
        Assert ($fileVersion -eq $ExpectedPluginVersion) ($k + ': FileVersion ' + $fileVersion + ' != ' + $ExpectedPluginVersion)
    }
    $d = New-Delivery 'v01'
    $r = Invoke-Installer $d @('info'); Expect $r 0 'info'
    Assert ($r.Json['ok'] -eq $true) 'info ok=false'
    foreach ($k in @('net48', 'net8.0-windows')) {
        Assert-Target $r.Json $k $true $true
        $v = (Get-Target $r.Json $k)['version']
        Assert ($v -eq $ExpectedPluginVersion) ($k + ': info version ' + $v + ' != ' + $ExpectedPluginVersion)
    }
}
Case 'I05' 'swapped DLLs: both invalid' {
    $d = New-Delivery 'i05' 'net8.0-windows' 'net48'
    $r = Invoke-Installer $d @('info'); Expect $r 0 'info'
    Assert-Target $r.Json 'net48' $true $false
    Assert-Target $r.Json 'net8.0-windows' $true $false
}
Case 'I06' 'native kernel32.dll as plugin: invalid' {
    $d = New-Delivery 'i06' (Join-Path $env:SystemRoot 'System32\kernel32.dll') 'net8.0-windows'
    $r = Invoke-Installer $d @('info'); Expect $r 0 'info'
    Assert-Target $r.Json 'net48' $true $false
    Assert-Target $r.Json 'net8.0-windows' $true $true
}
Case 'I07' 'Chinese path with space, cwd = TEMP' {
    $d = New-Delivery $ChineseDir
    $r = Invoke-Installer $d @('info') $env:TEMP; Expect $r 0 'info'
    Assert-Target $r.Json 'net48' $true $true
    Assert-Target $r.Json 'net8.0-windows' $true $true
    Assert ($r.Json['baseDirectory'].TrimEnd('\') -eq $d) ('baseDirectory mismatch: ' + $r.Json['baseDirectory'])
    $expected = Join-Path $d ('net48\' + $DllName)
    Assert ((Get-Target $r.Json 'net48')['path'] -eq $expected) ('net48 path mismatch: ' + (Get-Target $r.Json 'net48')['path'])
}

# Demo cases run from the Chinese-path delivery (created by I07).
$Main = Join-Path $Root $ChineseDir

Case 'I08' 'preview is read-only' {
    $demo = New-Demo $Main 'demo-i08'
    $before = Read-Bytes $demo
    $r = Invoke-Installer $Main @('--demo-dir', $demo, 'install', $Std); Expect $r 0 'install preview'
    Assert ($r.Json['applied'] -eq $false -and $r.Json['canApply'] -eq $true) 'install preview flags'
    Expect (Invoke-Installer $Main @('--demo-dir', $demo, 'install', $Conflict, '--replace')) 0 'replace preview'
    Expect (Invoke-Installer $Main @('--demo-dir', $demo, 'uninstall', $Std)) 0 'uninstall preview'
    Expect (Invoke-Installer $Main @('--demo-dir', $demo, 'recover')) 0 'recover preview'
    Assert ((Read-Bytes $demo) -eq $before) 'registry.json changed by preview'
    Assert (-not (Test-Path -LiteralPath (Join-Path $demo 'state.json'))) 'state.json created by preview'
}
Case 'I09' 'install --apply twice is idempotent' {
    $demo = New-Demo $Main 'demo-i09'
    Expect (Invoke-Installer $Main @('--demo-dir', $demo, 'install', $Std, '--apply')) 0 'install 1'
    Expect (Invoke-Installer $Main @('--demo-dir', $demo, 'install', $Std, '--apply')) 0 'install 2'
    $l = Invoke-Installer $Main @('--demo-dir', $demo, 'list'); Expect $l 0 'list'
    Assert ((Get-Instance $l.Json $Std)['status'] -eq 'registered') ('status: ' + (Get-Instance $l.Json $Std)['status'])
    $node = Get-Node (Read-Registry $demo) $StdKey
    Assert ($null -ne $node) 'GBTools key missing'
    Assert ($node['Values'].Count -eq 4) ('expected 4 values, found ' + $node['Values'].Count)
    Assert ($node['Values']['LOADER']['Text'] -eq (Join-Path $Main ('net48\' + $DllName))) ('LOADER: ' + $node['Values']['LOADER']['Text'])
    Assert ($node['Values']['MANAGED']['Number'] -eq 1 -and $node['Values']['LOADCTRLS']['Number'] -eq 2) 'MANAGED/LOADCTRLS'
}
Case 'I10' 'conflict without --replace fails, bytes unchanged' {
    $demo = New-Demo $Main 'demo-i10'
    $before = Read-Bytes $demo
    Expect (Invoke-Installer $Main @('--demo-dir', $demo, 'install', $Conflict, '--apply')) 1 'install conflict'
    Assert ((Read-Bytes $demo) -eq $before) 'registry.json changed by refused install'
}
Case 'I11' 'conflict --replace, reinstall, uninstall restores original tree' {
    $demo = New-Demo $Main 'demo-i11'
    $original = Canon (Read-Registry $demo)
    $legacy = Canon (Get-Node (Read-Registry $demo) $ConflictKey)
    Expect (Invoke-Installer $Main @('--demo-dir', $demo, 'install', $Conflict, '--replace', '--apply')) 0 'replace'
    Assert ((Canon (Get-Node (Read-Registry $demo) $ConflictKey)) -ne $legacy) 'conflict key not replaced'
    Expect (Invoke-Installer $Main @('--demo-dir', $demo, 'install', $Conflict, '--apply')) 0 'repeat install'
    Expect (Invoke-Installer $Main @('--demo-dir', $demo, 'uninstall', $Conflict, '--apply')) 0 'uninstall'
    Assert ((Canon (Read-Registry $demo)) -eq $original) 'registry tree not restored exactly'
}
Case 'I12' 'uninstall works after the source DLL is deleted' {
    $d = New-Delivery 'i12'
    $demo = New-Demo $d 'demo-i12'
    Expect (Invoke-Installer $d @('--demo-dir', $demo, 'install', $Std, '--apply')) 0 'install'
    Remove-Item -LiteralPath (Join-Path $d ('net48\' + $DllName)) -Force
    Expect (Invoke-Installer $d @('--demo-dir', $demo, 'uninstall', $Std, '--apply')) 0 'uninstall'
    Assert ($null -eq (Get-Node (Read-Registry $demo) $StdKey)) 'GBTools key still present'
}
Case 'I14' 'recover rolls back an interrupted install' {
    $demo = New-Demo $Main 'demo-i14'
    Expect (Invoke-Installer $Main @('--demo-dir', $demo, 'install', $Std, '--apply')) 0 'install'
    $after = Get-Node (Read-Registry $demo) $StdKey
    Remove-Item -LiteralPath (Join-Path $demo 'state.json') -Force    # transaction never committed
    $pending = @{
        TransactionId = [guid]::NewGuid().ToString('D'); Command = 'install'
        Targets = @(@{ InstanceId = $Std; RegistryPath = $StdKey; Action = 'create'; Before = $null; After = $after; Applied = $true })
    }
    Write-Utf8 (Join-Path $demo 'pending.json') ($Ser.Serialize($pending))
    $blocked = Invoke-Installer $Main @('--demo-dir', $demo, 'install', $Std, '--apply')
    Assert ($blocked.ExitCode -eq 1) ('install must be blocked while pending.json exists, got ' + $blocked.ExitCode)
    $p = Invoke-Installer $Main @('--demo-dir', $demo, 'recover'); Expect $p 0 'recover preview'
    Assert ($p.Json['recoveryRequired'] -eq $true) 'recover preview: recoveryRequired'
    Expect (Invoke-Installer $Main @('--demo-dir', $demo, 'recover', '--apply')) 0 'recover'
    Assert ($null -eq (Get-Node (Read-Registry $demo) $StdKey)) 'Before (absent) not restored'
    Assert (-not (Test-Path -LiteralPath (Join-Path $demo 'pending.json'))) 'pending.json not removed'
}
Case 'I15' 'external edit blocks uninstall and is preserved' {
    $demo = New-Demo $Main 'demo-i15'
    Expect (Invoke-Installer $Main @('--demo-dir', $demo, 'install', $Std, '--apply')) 0 'install'
    $tree = Read-Registry $demo
    (Get-Node $tree $StdKey)['Values']['LOADER']['Text'] = 'C:\Elsewhere\Other.dll'
    Write-Utf8 (Join-Path $demo 'registry.json') ($Ser.Serialize($tree))
    $edited = Read-Bytes $demo
    Expect (Invoke-Installer $Main @('--demo-dir', $demo, 'uninstall', $Std, '--apply')) 1 'uninstall drifted'
    Assert ((Read-Bytes $demo) -eq $edited) 'external edit was not preserved'
}
Case 'I17' 'cmd.exe redirection gives UTF-8 JSON; --pack is rejected outside install' {
    $outFile = Join-Path $Root 'i17-info.json'
    $exe = Join-Path $Main $ExeName
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = Join-Path $env:SystemRoot 'System32\cmd.exe'
    $psi.Arguments = '/d /s /c "start "" /b /wait "' + $exe + '" info > "' + $outFile + '""'
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.WorkingDirectory = $env:TEMP
    $p = [System.Diagnostics.Process]::Start($psi)
    if (-not $p.WaitForExit(120000)) { try { $p.Kill() } catch { }; throw 'cmd.exe timed out' }
    Assert ($p.ExitCode -eq 0) ('cmd exit ' + $p.ExitCode)
    $bytes = [System.IO.File]::ReadAllBytes($outFile)
    Assert ($bytes.Length -gt 0) 'redirected output is empty'
    Assert (-not ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF)) 'redirected output has a BOM'
    $text = (New-Object System.Text.UTF8Encoding($false, $true)).GetString($bytes)   # throws on invalid UTF-8
    $json = $Ser.DeserializeObject($text)
    Assert ($json['ok'] -eq $true) 'redirected info ok=false'
    Assert ($json['baseDirectory'].TrimEnd('\') -eq $Main) ('redirected baseDirectory: ' + $json['baseDirectory'])
    $r = Invoke-Installer $Main @('info', '--pack')
    Assert ($r.ExitCode -eq 2) ('--pack exit ' + $r.ExitCode)
}
Case 'I18' '--pack preview, archive apply, source deleted, uninstall restores selection (demo only)' {
    $demo = New-Demo $Main 'demo-i18'
    $packDir = Join-Path $Root 'i18-pack'
    New-Item -ItemType Directory -Path $packDir | Out-Null
    $v = [version]$ExpectedPluginVersion
    $minPlugin = '' + $v.Major + '.' + $v.Minor + '.' + $v.Build

    # Minimal valid pack; Chinese text stays as JSON \u escapes so this script remains ASCII.
    $fieldsM = (1..12 | ForEach-Object { '"\u673A\u68B0\u5B57\u6BB5' + $_ + '"' }) -join ','
    $fieldsA = (1..12 | ForEach-Object { '"\u5EFA\u7B51\u5B57\u6BB5' + $_ + '"' }) -join ','
    $files = [ordered]@{
        'disciplines.json' = '{"items":[{"name":"\u673A\u68B0","code":"JX","fields":[' + $fieldsM + '],"decimals":2,"textFactor":1,"useSlashTicks":false},{"name":"\u5EFA\u7B51","code":"JZ","fields":[' + $fieldsA + '],"decimals":2,"textFactor":1,"useSlashTicks":true}]}'
        'layers.json' = '{"common":[{"name":"STD-\u7C97\u5B9E\u7EBF","aci":7,"linetype":"Continuous","lineWeightHundredthsMm":50,"isPlottable":true},{"name":"STD-\u4E2D\u5FC3\u7EBF","aci":1,"linetype":"center","lineWeightHundredthsMm":25,"isPlottable":true}],"groups":[{"discipline":"\u5EFA\u7B51","layers":[{"name":"STD-\u5899\u4F53","aci":7,"linetype":"Continuous","lineWeightHundredthsMm":70,"isPlottable":true}]}]}'
        'styles.json' = '{"text":{"fontMode":"TTF","ttfFontFile":"\u4EFF\u5B8B_GB2312.ttf","shxFontFile":"gbenor.shx","bigFontFile":"gbcbig.shx"},"dimension":{"arrowScale":1,"tickScale":0.5}}'
        'titleblocks.json' = '{"items":[]}'
        'checks.json' = '{"items":[{"id":"layer-standard","severity":"warning","enabled":true}]}'
    }
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $entries = foreach ($name in $files.Keys) {
        $path = Join-Path $packDir $name
        Write-Utf8 $path $files[$name]
        $hash = [System.BitConverter]::ToString($sha.ComputeHash([System.IO.File]::ReadAllBytes($path))).Replace('-', '').ToLowerInvariant()
        '{"path":"' + $name + '","sha256":"' + $hash + '"}'
    }
    $sha.Dispose()
    $manifest = '{"schemaVersion":1,"id":"acme.delivery-pack","name":"Delivery Check Pack","version":"1.0.0","minPluginVersion":"' + $minPlugin + '","defaultDiscipline":"\u673A\u68B0","disciplines":["\u673A\u68B0","\u5EFA\u7B51"],"files":[' + (@($entries) -join ',') + ']}'
    Write-Utf8 (Join-Path $packDir 'manifest.json') $manifest
    $archive = Join-Path $Root 'i18.gbtpack'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory($packDir, $archive)

    $cache = Join-Path $demo 'GBTools\packs'
    $selection = Join-Path $cache 'selection.json'

    $p = Invoke-Installer $Main @('--demo-dir', $demo, 'install', $Std, '--pack', $packDir); Expect $p 0 'pack preview'
    Assert ($p.Json['ok'] -eq $true -and $p.Json['canApply'] -eq $true) ('preview flags: ' + $p.Out)
    Assert ($p.Json['pack']['packId'] -eq 'acme.delivery-pack') ('preview packId: ' + $p.Out)
    Assert (-not (Test-Path -LiteralPath $selection)) 'selection.json created by preview'

    $a = Invoke-Installer $Main @('--demo-dir', $demo, 'install', $Std, '--apply', '--pack', $archive); Expect $a 0 'pack apply'
    Assert ($a.Json['ok'] -eq $true) ('apply ok=false: ' + $a.Out)
    Assert (Test-Path -LiteralPath $selection -PathType Leaf) 'selection.json missing'
    Assert (Test-Path -LiteralPath (Join-Path $cache 'acme.delivery-pack\current.json') -PathType Leaf) 'current.json missing'
    $l = Invoke-Installer $Main @('--demo-dir', $demo, 'list'); Expect $l 0 'list'
    Assert ($l.Json['packBinding']['packId'] -eq 'acme.delivery-pack') ('list packBinding: ' + $l.Out)

    Remove-Item -LiteralPath $archive -Force
    $materialized = @(Get-ChildItem -LiteralPath (Join-Path $demo 'GBTools\pack-sources') -Recurse -Filter 'manifest.json')
    Assert ($materialized.Count -gt 0) 'materialized pack source missing after the archive was deleted'

    $u = Invoke-Installer $Main @('--demo-dir', $demo, 'uninstall', $Std, '--apply'); Expect $u 0 'pack uninstall'
    Assert ($u.Json['ok'] -eq $true) ('uninstall ok=false: ' + $u.Out)
    Assert (-not (Test-Path -LiteralPath $selection)) 'selection.json not restored to absent'
}

# ------------------------------------------------------------------ run

$passed = 0
$failed = New-Object System.Collections.ArrayList
try {
    foreach ($c in $Cases) {
        try {
            & $c.Body
            $passed++
            Write-Host ('PASS ' + $c.Id + '  ' + $c.Title)
        }
        catch {
            [void]$failed.Add($c.Id)
            Write-Host ('FAIL ' + $c.Id + '  ' + $c.Title + ': ' + $_.Exception.Message) -ForegroundColor Red
        }
    }
}
finally {
    try { Remove-Item -LiteralPath $Root -Recurse -Force } catch { Write-Host ('(could not remove ' + $Root + ')') }
}

$total = $Cases.Count
if ($failed.Count -eq 0) {
    Write-Host ('DELIVERY CHECK PASS (' + $passed + '/' + $total + ')') -ForegroundColor Green
    exit 0
}
Write-Host ('DELIVERY CHECK FAIL (' + $passed + '/' + $total + '): ' + ($failed -join ', ')) -ForegroundColor Red
exit 1
