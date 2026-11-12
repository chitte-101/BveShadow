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
# The interim install's route samples (02d7c62), as the user has them.
$oldZip = Join-Path $Work 'old-routes.zip'
& git -C $Repo archive --format=zip -o $oldZip 02d7c62 samples/BveShadow.Routes
if ($LASTEXITCODE -ne 0) { throw 'git archive failed' }
$oldRoutes = Join-Path $Work 'old-routes'
Expand-Archive -LiteralPath $oldZip -DestinationPath $oldRoutes
$oldRoutes = Join-Path $oldRoutes 'samples\BveShadow.Routes'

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
    foreach ($r in $routeNames) { Copy-Item -LiteralPath (Join-Path $oldRoutes $r) -Destination (Join-Path $ext "BveShadow.Routes\$r") }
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
$edited = Join-Path $ext "BveShadow.Routes\$($routeNames[0])"
Add-Content -LiteralPath $edited -Value '; my route edit'
$editedHash = Hash $edited
$myIni = Join-Path $Work 'my.ini'
[IO.File]::WriteAllText($myIni, "; my ini`r`nQuality = high`r`n")
$original = Listing $root
$backup = Run-Install $root @('-Mode', 'Full', '-Ini', $myIni)
Check ((Hash "$ext\BveShadow.ini") -eq (Hash $myIni)) 'ini is the -Ini file'
Check (Test-Path "$ext\BveShadow.Vehicles\Presets\C-ATS.txt") 'edited preset kept'
Check (Test-Path "$ext\BveShadow.Vehicles\Presets\keisei.txt") 'empty preset kept'
Check ((Hash $edited) -eq $editedHash) 'edited route sample kept'
$routesOk = $true
foreach ($r in $routeNames[1..($routeNames.Count - 1)]) { if ((Hash "$ext\BveShadow.Routes\$r") -ne (Hash "$pkg\samples\BveShadow.Routes\$r")) { $routesOk = $false } }
Check $routesOk 'the other route samples replaced'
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
Check ((Get-Content -LiteralPath "$backup\logs-before-restore\BveShadow.log" -Raw) -eq 'saved log') 'restore keeps a copy of the log written after the install'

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

# --- Case 7: install stops partway (a locked file); restore undoes it ---
Write-Host 'Case 7: install stops partway'
$root = New-Fake 'partial'
$ext = Join-Path $root 'Extensions'
$original = Listing $root
# Others may read the file (the backup copies it) but not write it, so the copy over it fails after the dll and the ini are in.
$lock = [IO.File]::Open("$ext\BveShadow.rules.txt", 'Open', 'Read', 'Read')
try {
    $out = & powershell -NoProfile -ExecutionPolicy Bypass -File $install -Mode Full -Package $Package -BveExRoot $root -IgnoreRunningBve 2>&1
    $code = $LASTEXITCODE
}
finally { $lock.Dispose() }
$out | ForEach-Object { Write-Host "    | $_" }
Check ($code -ne 0) 'install fails on the locked file'
Check ((Hash "$ext\BveShadow.dll") -eq (Hash "$pkg\BveShadow.dll")) 'the dll was already replaced'
$backups = @(Get-ChildItem -LiteralPath (Join-Path $root '_Release202611Backup') -Directory)
Check ($backups.Count -eq 1) 'one backup folder'
Check (@(Get-Content -LiteralPath "$($backups[0].FullName)\info.txt") -contains 'state started') 'info.txt is written before any change'
Check ((($out | Out-String) -match 'restore\.ps1')) 'the failure message gives the restore command'
$ErrorActionPreference = 'Stop'
Run-Restore $backups[0].FullName
Check ((Compare-Object @($original) @(Listing $root)) -eq $null) 'restore after a partial install gives the original listing and contents'

# --- Case 8: -Ini is the BveShadow.ini already in Extensions ---
Write-Host 'Case 8: Full -Ini <the current ini>'
$root = New-Fake 'same-ini'
$ext = Join-Path $root 'Extensions'
$original = Listing $root
$iniHash = Hash "$ext\BveShadow.ini"
$backup = Run-Install $root @('-Mode', 'Full', '-Ini', "$ext\BveShadow.ini")
Check ((Hash "$ext\BveShadow.ini") -eq $iniHash) 'the current ini is kept'
Check ((Hash "$ext\BveShadow.rules.txt") -eq (Hash "$pkg\BveShadow.rules.txt")) 'the rest is installed'
Run-Restore $backup
Check ((Compare-Object @($original) @(Listing $root)) -eq $null) 'restore gives the original listing and contents'

# --- Case 9: a README-style install in Extensions\BveShadow\ ---
Write-Host 'Case 9: Extensions\BveShadow\BveShadow.dll'
$root = New-Fake 'folder-install'
$ext = Join-Path $root 'Extensions'
New-Item -ItemType Directory -Path "$ext\BveShadow" | Out-Null
[IO.File]::WriteAllText("$ext\BveShadow\BveShadow.dll", 'folder dll')
[IO.File]::WriteAllText("$ext\BveShadow\BveShadow.ini", 'folder ini')
$original = Listing $root
$ErrorActionPreference = 'Continue'
$out = & powershell -NoProfile -ExecutionPolicy Bypass -File $install -Mode DllOnly -Package $Package -BveExRoot $root -IgnoreRunningBve 2>&1
$code = $LASTEXITCODE
$ErrorActionPreference = 'Stop'
$out | ForEach-Object { Write-Host "    | $_" }
Check ($code -ne 0) 'install refuses when Extensions\BveShadow holds a BveShadow.dll'
Check (-not (Test-Path (Join-Path $root '_Release202611Backup'))) 'nothing written'
Check ((Compare-Object @($original) @(Listing $root)) -eq $null) 'nothing changed'

# --- Case 10: two installs; the older backup is refused until the newer one is restored ---
Write-Host 'Case 10: DllOnly then Full, restore order'
$root = New-Fake 'two-installs'
$ext = Join-Path $root 'Extensions'
$edited = Join-Path $ext "BveShadow.Routes\$($routeNames[0])"
Add-Content -LiteralPath $edited -Value '; my route edit'
$editedHash = Hash $edited
$original = Listing $root
$b1 = Run-Install $root @('-Mode', 'DllOnly')
Check ((Hash $edited) -eq $editedHash) 'DllOnly keeps the edited route sample'
$left = Ours $ext
Check (($left -join ',') -eq "BveShadow.dll,BveShadow.Routes\$($routeNames[0]),BveShadow.Routes\MyRoute.txt") "DllOnly leaves the dll, the edited sample and the own route file ($($left -join ', '))"
$b2 = Run-Install $root @('-Mode', 'Full')
Check ($b1 -ne $b2) 'two backup folders'
Check ((Hash $edited) -eq $editedHash) 'Full keeps the edited route sample'
$afterB2 = Listing $root
$ErrorActionPreference = 'Continue'
$out = & powershell -NoProfile -ExecutionPolicy Bypass -File $restore $b1 -IgnoreRunningBve 2>&1
$code = $LASTEXITCODE
$ErrorActionPreference = 'Stop'
$out | ForEach-Object { Write-Host "    | $_" }
Check ($code -ne 0) 'restore refuses the older backup first'
Check ((Compare-Object @($afterB2) @(Listing $root)) -eq $null) 'the refused restore changed nothing'
Run-Restore $b2
Run-Restore $b1
Check ((Compare-Object @($original) @(Listing $root)) -eq $null) 'newest-first restore gives the original listing and contents'

Write-Host ''
Write-Host "$($script:checks) checks, $($script:failures) failed"
if ($script:failures) { exit 1 }
