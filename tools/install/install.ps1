<#
BveShadow を BveEX 2.0 の Extensions に入れます。BVE は起動しません。

  powershell -NoProfile -ExecutionPolicy Bypass -File install.ps1 -Mode Full
  powershell -NoProfile -ExecutionPolicy Bypass -File install.ps1 -Mode Full -Ini <BveShadow.ini のパス>
  powershell -NoProfile -ExecutionPolicy Bypass -File install.ps1 -Mode DllOnly

Full    : BveShadow.dll、BveShadow.ini (-Ini があればそのファイル)、BveShadow.rules.txt、BveShadow.README.md と
          路線の見本 16 個 (BveShadow.Routes) を入れます。BveShadow.Routes にある自分のファイルは残します。
DllOnly : BveShadow.dll だけを置きます。ini、rules、ログ、路線の見本、Presets のコピーは外します
          (BveShadow.Routes の自分のファイルは残します。-KeepPresets で Presets も残せます)。

どちらも、先に Extensions の BveShadow* と LoadedExtensions.xml を
BveEx\2.0\_Release202611Backup\<日時>-next\ に写します。戻すときは restore.ps1 にそのフォルダーを渡します。
diagnostics フォルダーと LoadedExtensions.xml は変えません。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][ValidateSet('Full', 'DllOnly')][string]$Mode,
    # Full のときに入れる BveShadow.ini です。無ければ同梱の BveShadow.ini を入れます。
    [string]$Ini,
    # DllOnly でも BveShadow.Vehicles\Presets のコピーを残します。
    [switch]$KeepPresets,
    # 入れる版の場所です。BveShadow-<版>.zip か、それを展開した BveShadow フォルダーがあるフォルダーです。既定はこのスクリプトのフォルダーです。
    [string]$Package,
    # BveEX 2.0 のフォルダーです。試験用で、ふだんは指定しません。
    [string]$BveExRoot = 'C:\Users\Public\Documents\BveEx\2.0',
    # 試験用です。BveExRoot がふだんのフォルダーのときは使えません。
    [switch]$IgnoreRunningBve
)

$ErrorActionPreference = 'Stop'
$DefaultRoot = 'C:\Users\Public\Documents\BveEx\2.0'
$BveExRoot = [IO.Path]::GetFullPath($BveExRoot).TrimEnd('\')
$Ext = Join-Path $BveExRoot 'Extensions'

function Say([string]$text) { Write-Host $text }

if ($IgnoreRunningBve -and [string]::Equals($BveExRoot, $DefaultRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw '-IgnoreRunningBve は試験用のフォルダーにだけ使えます。'
}
if (-not $IgnoreRunningBve) {
    $running = Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -like 'BveTs*' }
    if ($running) { throw 'BVE (BveTs.exe) が動いています。BVE を閉じてから、もう一度実行してください。' }
}
if (-not (Test-Path -LiteralPath $Ext -PathType Container)) { throw "Extensions フォルダーがありません: $Ext" }
if ($Ini -and $Mode -ne 'Full') { throw '-Ini は -Mode Full のときだけ使えます。' }
if ($Ini) {
    $Ini = [IO.Path]::GetFullPath($Ini)
    if (-not (Test-Path -LiteralPath $Ini -PathType Leaf)) { throw "-Ini のファイルがありません: $Ini" }
}

# 入れる版を探します (展開したフォルダー、無ければ zip を一時フォルダーへ展開)。
if (-not $Package) { $Package = $PSScriptRoot }
$Package = [IO.Path]::GetFullPath($Package)
$temp = $null
$src = Join-Path $Package 'BveShadow'
if (-not (Test-Path -LiteralPath (Join-Path $src 'BveShadow.dll'))) {
    $zip = Get-ChildItem -LiteralPath $Package -Filter 'BveShadow-*.zip' -File | Where-Object { $_.Name -notlike '*-src.zip' } | Sort-Object Name | Select-Object -Last 1
    if (-not $zip) { throw "BveShadow-<版>.zip がありません: $Package" }
    $temp = Join-Path ([IO.Path]::GetTempPath()) ('BveShadow-install-' + [guid]::NewGuid().ToString('N'))
    Expand-Archive -LiteralPath $zip.FullName -DestinationPath $temp
    $src = Join-Path $temp 'BveShadow'
    Say "入れる版: $($zip.Name)"
}
else { Say "入れる版: $src" }

try {
    # SHA256SUMS.txt と中身が合うかを見ます。
    $sums = @{}
    $sumsFile = Join-Path $src 'SHA256SUMS.txt'
    if (-not (Test-Path -LiteralPath $sumsFile)) { throw "SHA256SUMS.txt がありません: $src" }
    foreach ($line in [IO.File]::ReadAllLines($sumsFile)) {
        if ($line -match '^([0-9a-f]{64})  (.+)$') { $sums[$Matches[2]] = $Matches[1] }
    }
    function Check-Sum([string]$relative) {
        $key = $relative.Replace('\', '/')
        $path = Join-Path $src $relative
        if (-not $sums.ContainsKey($key)) { throw "SHA256SUMS.txt に $key がありません。" }
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -ne $sums[$key]) { throw "$key が SHA256SUMS.txt と合いません。zip を取り直してください。" }
        return $path
    }

    # 同梱のプリセットの、これまでに配った版の中身 (改行を LF にそろえた SHA-256。BuiltInPresets.ShippedContentHashes と同じ)。
    $shippedPresets = @{
        'C-ATS.txt'  = @('6d213bf41bf9c4129483a01996e24707f1f87ffc22a2e210ee7478a44755aacf', '53a962e87197e04a3d344c23d7bb1f7926c8a943d855881616ad1020dcb6f930')
        'keisei.txt' = @('95cc5b955c6843dbd477a309769dd96d5dbb15e5295e589a0a5768686ceb6985', 'f19295d80a2bee8adb9af50e030cdb7ec2cac1009fe6dfbe3869cede462bdc8b')
    }
    function Content-Hash([string]$path) {
        $bytes = [IO.File]::ReadAllBytes($path)
        $list = New-Object 'System.Collections.Generic.List[byte]' $bytes.Length
        for ($i = 0; $i -lt $bytes.Length; $i++) {
            if ($bytes[$i] -eq 13 -and ($i + 1) -lt $bytes.Length -and $bytes[$i + 1] -eq 10) { continue }
            $list.Add($bytes[$i])
        }
        $sha = [Security.Cryptography.SHA256]::Create()
        try { return (($sha.ComputeHash($list.ToArray()) | ForEach-Object { $_.ToString('x2') }) -join '') } finally { $sha.Dispose() }
    }
    $presetSamples = Join-Path $src 'samples\BveShadow.Vehicles\Presets'
    if (Test-Path -LiteralPath $presetSamples) {
        Get-ChildItem -LiteralPath $presetSamples -Filter '*.txt' -File | ForEach-Object {
            $h = Content-Hash $_.FullName
            if ($shippedPresets.ContainsKey($_.Name)) { if ($shippedPresets[$_.Name] -notcontains $h) { $shippedPresets[$_.Name] += $h } }
            else { $shippedPresets[$_.Name] = @($h) }
        }
    }
    $ourRoutes = @(Get-ChildItem -LiteralPath (Join-Path $src 'samples\BveShadow.Routes') -Filter '*.txt' -File | ForEach-Object { $_.Name })

    # 写し (バックアップ)。
    $backupRoot = Join-Path $BveExRoot '_Release202611Backup'
    $stamp = Get-Date -Format 'yyyyMMdd-HHmm'
    $backup = Join-Path $backupRoot "$stamp-next"
    $n = 2
    while (Test-Path -LiteralPath $backup) { $backup = Join-Path $backupRoot "$stamp-next-$n"; $n++ }
    $saved = Join-Path $backup 'files'
    New-Item -ItemType Directory -Path $saved -Force | Out-Null
    $loaded = Join-Path $BveExRoot 'LoadedExtensions.xml'
    if (Test-Path -LiteralPath $loaded) { Copy-Item -LiteralPath $loaded -Destination $backup }

    $before = New-Object 'System.Collections.Generic.List[string]'
    $ours = @(Get-ChildItem -LiteralPath $Ext -Force | Where-Object { $_.Name -like 'BveShadow*' })
    foreach ($item in $ours) {
        Copy-Item -LiteralPath $item.FullName -Destination $saved -Recurse -Force
    }
    foreach ($item in $ours) {
        if ($item.PSIsContainer) {
            $before.Add('D ' + $item.Name)
            Get-ChildItem -LiteralPath $item.FullName -Recurse -Force | ForEach-Object {
                $rel = $_.FullName.Substring($Ext.Length + 1)
                if ($_.PSIsContainer) { $before.Add('D ' + $rel) } else { $before.Add('F ' + $rel) }
            }
        }
        else { $before.Add('F ' + $item.Name) }
    }
    [IO.File]::WriteAllLines((Join-Path $backup 'before.txt'), $before.ToArray(), (New-Object Text.UTF8Encoding $true))
    Say "写しを取りました: $backup"

    $installed = New-Object 'System.Collections.Generic.List[string]'
    $removed = New-Object 'System.Collections.Generic.List[string]'
    function Put([string]$from, [string]$relative) {
        $to = Join-Path $Ext $relative
        $dir = Split-Path -Parent $to
        if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
        Copy-Item -LiteralPath $from -Destination $to -Force
        $installed.Add($relative)
        Say "  入れました: $relative"
    }
    function Drop([string]$relative) {
        $path = Join-Path $Ext $relative
        if (Test-Path -LiteralPath $path -PathType Leaf) {
            Remove-Item -LiteralPath $path -Force
            $removed.Add($relative)
            Say "  外しました: $relative"
        }
    }
    function Drop-EmptyFolder([string]$relative) {
        $path = Join-Path $Ext $relative
        if ((Test-Path -LiteralPath $path -PathType Container) -and -not (Get-ChildItem -LiteralPath $path -Force)) {
            Remove-Item -LiteralPath $path -Force
            Say "  空のフォルダーを外しました: $relative"
        }
    }

    Say "入れます ($Mode):"
    Put (Check-Sum 'BveShadow.dll') 'BveShadow.dll'

    $routesDir = Join-Path $Ext 'BveShadow.Routes'
    $presetsDir = Join-Path $Ext 'BveShadow.Vehicles\Presets'
    if ($Mode -eq 'Full') {
        if ($Ini) { Put $Ini 'BveShadow.ini'; Say "    (BveShadow.ini は $Ini の中身です)" }
        else { Put (Check-Sum 'BveShadow.ini') 'BveShadow.ini' }
        Put (Check-Sum 'BveShadow.rules.txt') 'BveShadow.rules.txt'
        Put (Check-Sum 'README.md') 'BveShadow.README.md'
        foreach ($name in $ourRoutes) { Put (Check-Sum "samples\BveShadow.Routes\$name") "BveShadow.Routes\$name" }
        if (Test-Path -LiteralPath $routesDir) {
            Get-ChildItem -LiteralPath $routesDir -File -Force | Where-Object { $ourRoutes -notcontains $_.Name } | ForEach-Object { Say "  残しました (自分のファイル): BveShadow.Routes\$($_.Name)" }
        }
        # 前に配ったままのプリセットのコピーは BveShadow.dll の中のものと同じ役なので外します。直したものと空のファイルは残します。
        if (Test-Path -LiteralPath $presetsDir) {
            Get-ChildItem -LiteralPath $presetsDir -File -Force | ForEach-Object {
                $rel = "BveShadow.Vehicles\Presets\$($_.Name)"
                if ($shippedPresets.ContainsKey($_.Name) -and ($shippedPresets[$_.Name] -contains (Content-Hash $_.FullName))) { Drop $rel }
                else { Say "  残しました (直したプリセットか、空にして止めたもの): $rel" }
            }
        }
    }
    else {
        foreach ($name in @('BveShadow.ini', 'BveShadow.rules.txt', 'BveShadow.README.md', 'BveShadow.log', 'BveShadow.previous.log')) { Drop $name }
        if (Test-Path -LiteralPath $routesDir) {
            Get-ChildItem -LiteralPath $routesDir -File -Force | ForEach-Object {
                if ($ourRoutes -contains $_.Name) { Drop "BveShadow.Routes\$($_.Name)" }
                else { Say "  残しました (自分のファイル): BveShadow.Routes\$($_.Name)" }
            }
        }
        if (Test-Path -LiteralPath $presetsDir) {
            Get-ChildItem -LiteralPath $presetsDir -File -Force | ForEach-Object {
                if ($KeepPresets) { Say "  残しました (-KeepPresets): BveShadow.Vehicles\Presets\$($_.Name)" }
                else { Drop "BveShadow.Vehicles\Presets\$($_.Name)" }
            }
        }
    }
    Drop-EmptyFolder 'BveShadow.Routes'
    Drop-EmptyFolder 'BveShadow.Vehicles\Presets'
    Drop-EmptyFolder 'BveShadow.Vehicles'

    [IO.File]::WriteAllLines((Join-Path $backup 'installed.txt'), $installed.ToArray(), (New-Object Text.UTF8Encoding $true))
    [IO.File]::WriteAllLines((Join-Path $backup 'removed.txt'), $removed.ToArray(), (New-Object Text.UTF8Encoding $true))
    $version = (Get-Item -LiteralPath (Join-Path $Ext 'BveShadow.dll')).VersionInfo.ProductVersion
    [IO.File]::WriteAllLines((Join-Path $backup 'info.txt'), @("mode $Mode", "version $version", "extensions $Ext", "date $(Get-Date -Format s)"), (New-Object Text.UTF8Encoding $true))

    # 確かめ (書き換えはしません)。
    if (Test-Path -LiteralPath $loaded) {
        $xml = [IO.File]::ReadAllText($loaded)
        if ($xml -notmatch 'Path="BveShadow\.dll"') { Say '注意: LoadedExtensions.xml に BveShadow.dll がありません。BVE の拡張機能の画面で有効にしてください。' }
        elseif ($xml -match 'Path="BveShadow\.dll"[^>]*IsEnabled="false"') { Say '注意: LoadedExtensions.xml で BveShadow.dll が無効です。BVE の拡張機能の画面で有効にしてください。' }
    }
    Get-ChildItem -LiteralPath $Ext -Directory -Force | Where-Object { $_.Name -like 'BveShadow*' } | ForEach-Object {
        if (Get-ChildItem -LiteralPath $_.FullName -Filter 'BveShadow.dll' -Recurse -File -ErrorAction SilentlyContinue) {
            Say "注意: $($_.Name) の中にも BveShadow.dll があります。BveShadow.dll は 1 つだけにしてください。"
        }
    }
    Say ''
    Say "終わりました。BveShadow $version ($Mode)"
    Say "戻すとき: powershell -NoProfile -ExecutionPolicy Bypass -File `"$(Join-Path $PSScriptRoot 'restore.ps1')`" `"$backup`""
}
finally {
    if ($temp -and (Test-Path -LiteralPath $temp)) { Remove-Item -LiteralPath $temp -Recurse -Force }
}
