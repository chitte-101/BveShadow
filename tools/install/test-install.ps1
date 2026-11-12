# Tests install.ps1 and restore.ps1 on a fake BveEx 2.0 folder. Never touches the real BVE folder.
#   powershell -NoProfile -ExecutionPolicy Bypass -File test-install.ps1 -Package <dist folder with BveShadow-<version>.zip> -Work <empty folder>
# The fake Extensions folder copies the layout of an interim install (BveShadow.dll, ini, rules, logs,
# BveShadow.Routes with the 16 samples, BveShadow.Vehicles\Presets with the first shipped presets), plus a route file of the user's own,
# files of other extensions, and a diagnostics folder. Each case installs, checks, restores, and checks that every file is back.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Package,
    [Parameter(Mandatory = $true)][string]$Work,
    [string]$Repo
)

$ErrorActionPreference = 'Stop'
if (-not $Repo) { $Repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot) }
$Package = [IO.Path]::GetFullPath($Package)
$Work = [IO.Path]::GetFullPath($Work)
if ($Work -like 'C:\Users\Public\Documents\BveEx*') { throw 'Work must not be the real BveEx folder.' }
$install = Join-Path $Package 'install.ps1'
$restore = Join-Path $Package 'restore.ps1'
foreach ($f in $install, $restore) { if (-not (Test-Path -LiteralPath $f)) { throw "missing $f" } }

$zip = Get-ChildItem -LiteralPath $Package -Filter 'BveShadow-*.zip' -File | Where-Object { $_.Name -notlike '*-src.zip' } | Select-Object -First 1
$pkg = Join-Path $Work 'pkg'
if (Test-Path -LiteralPath $Work) { Remove-Item -LiteralPath $Work -Recurse -Force }
New-Item -ItemType Directory -Path $pkg -Force | Out-Null
Expand-Archive -LiteralPath $zip.FullName -DestinationPath $pkg
$pkg = Join-Path $pkg 'BveShadow'
$routeNames = @(Get-ChildItem -LiteralPath (Join-Path $pkg 'samples\BveShadow.Routes') -Filter '*.txt' | ForEach-Object { $_.Name })

$script:failures = 0
$script:checks = 0
function Check([bool]$ok, [string]$what) {
    $script:checks++
    if ($ok) { Write-Host "  ok   $what" } else { Write-Host "  FAIL $what"; $script:failures++ }
}
function Hash([string]$path) { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }

function New-Fake([string]$name) {
    $root = Join-Path $Work $name
    $ext = Join-Path $root 'BveEx\2.0\Extensions'
    New-Item -ItemType Directory -Path $ext -Force | Out-Null
    $utf8 = New-Object Text.UTF8Encoding $false
    foreach ($f in 'BveShadow.dll', 'BveShadow.ini', 'BveShadow.rules.txt', 'BveShadow.log', 'BveShadow.previous.log', 'BveVisualTool.dll', 'TsHud.dll') {
        [IO.File]::WriteAllText((Join-Path $ext $f), "old $f", $utf8)
    }
    New-Item -ItemType Directory -Path (Join-Path $ext 'BveShadow.Routes') | Out-Null
    foreach ($r in $routeNames) { [IO.File]::WriteAllText((Join-Path $ext "BveShadow.Routes\$r"), '', $utf8) }
    [IO.File]::WriteAllText((Join-Path $ext 'BveShadow.Routes\MyRoute.txt'), 'my own route file', $utf8)
    $presets = Join-Path $ext 'BveShadow.Vehicles\Presets'
    New-Item -ItemType Directory -Path $presets -Force | Out-Null
    foreach ($p in 'C-ATS.txt', 'keisei.txt') {
        # The interim install's copies: the first shipped version, saved with CRLF.
        $bytes = [IO.File]::ReadAllBytes((Join-Path $Repo "tests\BveShadow.Tests\Fixtures\OldPresets\e97be3b\$p"))
        $crlf = New-Object 'System.Collections.Generic.List[byte]'
        for ($i = 0; $i -lt $bytes.Length; $i++) {
            if ($bytes[$i] -eq 10 -and ($i -eq 0 -or $bytes[$i - 1] -ne 13)) { $crlf.Add(13) }
            $crlf.Add($bytes[$i])
        }
        [IO.File]::WriteAllBytes((Join-Path $presets $p), $crlf.ToArray())
    }
    New-Item -ItemType Directory -Path (Join-Path $ext 'diagnostics\seq-1') -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $ext 'diagnostics\seq-1\scene.txt'), 'diag', $utf8)
    New-Item -ItemType Directory -Path (Join-Path $ext '_BveShadowBackup\old') -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $ext '_BveShadowBackup\old\BveShadow.dll'), 'older', $utf8)
    $xml = '<?xml version="1.0" encoding="utf-8"?>' + "`r`n" + '<LoadedExtensions><Extensions><Extension Path="BveShadow.dll" Class="BveShadow.ShadowExtension" IsEnabled="true" /></Extensions></LoadedExtensions>'
    [IO.File]::WriteAllText((Join-Path $root 'BveEx\2.0\LoadedExtensions.xml'), $xml, $utf8)
    return (Join-Path $root 'BveEx\2.0')
}

function Listing([string]$bveRoot) {
    Get-ChildItem -LiteralPath $bveRoot -Recurse -Force | Where-Object { $_.FullName -notlike (Join-Path $bveRoot '_Release202611Backup') + '*' } | Sort-Object FullName | ForEach-Object {
        $rel = $_.FullName.Substring($bveRoot.Length + 1)
        if ($_.PSIsContainer) { "D $rel" } else { "F $rel " + (Hash $_.FullName) }
    }
}

function Run-Install([string]$bveRoot, [string[]]$more) {
    $out = & powershell -NoProfile -ExecutionPolicy Bypass -File $install -Package $Package -BveExRoot $bveRoot -IgnoreRunningBve @more 2>&1
    $code = $LASTEXITCODE
    $out | ForEach-Object { Write-Host "    | $_" }
    Check ($code -eq 0) "install.ps1 $($more -join ' ') exit 0"
    $backups = @(Get-ChildItem -LiteralPath (Join-Path $bveRoot '_Release202611Backup') -Directory | Sort-Object LastWriteTime)
    return $backups[-1].FullName
}

function Run-Restore([string]$backup) {
    $out = & powershell -NoProfile -ExecutionPolicy Bypass -File $restore $backup -IgnoreRunningBve 2>&1
    $code = $LASTEXITCODE
    $out | ForEach-Object { Write-Host "    | $_" }
    Check ($code -eq 0) 'restore.ps1 exit 0'
}

function Ours([string]$ext) {
    @(Get-ChildItem -LiteralPath $ext -Recurse -Force | Where-Object { $_.FullName.Substring($ext.Length + 1) -like 'BveShadow*' -and -not $_.PSIsContainer } | ForEach-Object { $_.FullName.Substring($ext.Length + 1) } | Sort-Object)
}

# --- Case 1: Full ---
Write-Host 'Case 1: Full'
$root = New-Fake 'full'
$ext = Join-Path $root 'Extensions'
$original = Listing $root
$backup = Run-Install $root @('-Mode', 'Full')
Check ((Hash "$ext\BveShadow.dll") -eq (Hash "$pkg\BveShadow.dll")) 'dll is the package dll'
Check ((Hash "$ext\BveShadow.ini") -eq (Hash "$pkg\BveShadow.ini")) 'ini is the package ini'
Check ((Hash "$ext\BveShadow.rules.txt") -eq (Hash "$pkg\BveShadow.rules.txt")) 'rules is the package rules'
Check ((Hash "$ext\BveShadow.README.md") -eq (Hash "$pkg\README.md")) 'README as BveShadow.README.md'
$routesOk = $true
foreach ($r in $routeNames) { if ((Hash "$ext\BveShadow.Routes\$r") -ne (Hash "$pkg\samples\BveShadow.Routes\$r")) { $routesOk = $false } }
Check $routesOk "all $($routeNames.Count) route samples replaced"
Check ((Get-Content -LiteralPath "$ext\BveShadow.Routes\MyRoute.txt" -Raw) -eq 'my own route file') 'own route file kept'
Check (-not (Test-Path "$ext\BveShadow.Vehicles")) 'old shipped presets removed, empty folders removed'
Check (Test-Path "$ext\BveShadow.log") 'log left in place'
Check ((Get-Content -LiteralPath "$ext\diagnostics\seq-1\scene.txt" -Raw) -eq 'diag') 'diagnostics untouched'
Check ((Get-Content -LiteralPath "$ext\BveVisualTool.dll" -Raw) -eq 'old BveVisualTool.dll') 'other extensions untouched'
Check (Test-Path "$backup\files\BveShadow.Vehicles\Presets\keisei.txt") 'backup holds the presets'
Check (Test-Path "$backup\LoadedExtensions.xml") 'backup holds LoadedExtensions.xml'
Run-Restore $backup
Check ((Compare-Object @($original) @(Listing $root)) -eq $null) 'restore gives the original listing and contents'

# --- Case 2: Full -Ini, with an edited preset and an empty (switch-off) preset ---
Write-Host 'Case 2: Full -Ini, edited and empty presets'
$root = New-Fake 'full-ini'
$ext = Join-Path $root 'Extensions'
Add-Content -LiteralPath "$ext\BveShadow.Vehicles\Presets\C-ATS.txt" -Value '; my edit'
[IO.File]::WriteAllBytes("$ext\BveShadow.Vehicles\Presets\keisei.txt", [byte[]]@())
$myIni = Join-Path $Work 'my.ini'
[IO.File]::WriteAllText($myIni, "; my ini`r`nQuality = high`r`n")
$original = Listing $root
$backup = Run-Install $root @('-Mode', 'Full', '-Ini', $myIni)
Check ((Hash "$ext\BveShadow.ini") -eq (Hash $myIni)) 'ini is the -Ini file'
Check (Test-Path "$ext\BveShadow.Vehicles\Presets\C-ATS.txt") 'edited preset kept'
Check (Test-Path "$ext\BveShadow.Vehicles\Presets\keisei.txt") 'empty preset kept'
Run-Restore $backup
Check ((Compare-Object @($original) @(Listing $root)) -eq $null) 'restore gives the original listing and contents'

# --- Case 3: DllOnly, then BveShadow writes a log (the user pressed the save button) ---
Write-Host 'Case 3: DllOnly'
$root = New-Fake 'dllonly'
$ext = Join-Path $root 'Extensions'
$original = Listing $root
$backup = Run-Install $root @('-Mode', 'DllOnly')
$left = Ours $ext
Check (($left -join ',') -eq 'BveShadow.dll,BveShadow.Routes\MyRoute.txt') "only the dll and the own route file are left ($($left -join ', '))"
Check ((Hash "$ext\BveShadow.dll") -eq (Hash "$pkg\BveShadow.dll")) 'dll is the package dll'
Check (-not (Test-Path "$ext\BveShadow.Vehicles")) 'no Presets copies'
[IO.File]::WriteAllText("$ext\BveShadow.log", 'saved log')
Run-Restore $backup
Check ((Compare-Object @($original) @(Listing $root)) -eq $null) 'restore gives the original listing and contents'

# --- Case 4: DllOnly -KeepPresets on a folder without logs and without BveShadow.Routes ---
Write-Host 'Case 4: DllOnly -KeepPresets'
$root = New-Fake 'dllonly-keep'
$ext = Join-Path $root 'Extensions'
Remove-Item "$ext\BveShadow.log", "$ext\BveShadow.previous.log" -Force
Remove-Item "$ext\BveShadow.Routes" -Recurse -Force
$original = Listing $root
$backup = Run-Install $root @('-Mode', 'DllOnly', '-KeepPresets')
Check (Test-Path "$ext\BveShadow.Vehicles\Presets\C-ATS.txt") 'presets kept'
Check (-not (Test-Path "$ext\BveShadow.ini")) 'ini removed'
[IO.File]::WriteAllText("$ext\BveShadow.log", 'saved log')
[IO.File]::WriteAllText("$ext\BveShadow.previous.log", 'saved log')
Run-Restore $backup
Check ((Compare-Object @($original) @(Listing $root)) -eq $null) 'restore gives the original listing and contents'

# --- Case 5: fresh folder (no BveShadow yet), Full then restore ---
Write-Host 'Case 5: Full into a folder without BveShadow'
$root = Join-Path $Work 'fresh\BveEx\2.0'
New-Item -ItemType Directory -Path (Join-Path $root 'Extensions') -Force | Out-Null
[IO.File]::WriteAllText((Join-Path $root 'Extensions\TsHud.dll'), 'x')
$original = Listing $root
$backup = Run-Install $root @('-Mode', 'Full')
Check (Test-Path (Join-Path $root 'Extensions\BveShadow.Routes')) 'route samples installed'
Run-Restore $backup
Check ((Compare-Object @($original) @(Listing $root)) -eq $null) 'restore gives the original listing and contents'

# --- Case 6: the guards ---
Write-Host 'Case 6: guards'
# The refused runs write their message to stderr; that must not stop this script.
$ErrorActionPreference = 'Continue'
$out = & powershell -NoProfile -ExecutionPolicy Bypass -File $install -Mode Full -Package $Package -IgnoreRunningBve 2>&1
Check ($LASTEXITCODE -ne 0) 'install refuses -IgnoreRunningBve on the real folder'
$out = & powershell -NoProfile -ExecutionPolicy Bypass -File $install -Mode DllOnly -Ini $myIni -Package $Package -BveExRoot (Join-Path $Work 'fresh\BveEx\2.0') -IgnoreRunningBve 2>&1
Check ($LASTEXITCODE -ne 0) 'install refuses -Ini with DllOnly'
$out = & powershell -NoProfile -ExecutionPolicy Bypass -File $restore (Join-Path $Work 'pkg') -IgnoreRunningBve 2>&1
Check ($LASTEXITCODE -ne 0) 'restore refuses a folder that is not a backup'

Write-Host ''
Write-Host "$($script:checks) checks, $($script:failures) failed"
if ($script:failures) { exit 1 }
