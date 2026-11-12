<#
install.ps1 で入れる前の状態に戻します。BVE は起動しません。

  powershell -NoProfile -ExecutionPolicy Bypass -File restore.ps1 <写しのフォルダー>

写しのフォルダーは install.ps1 が最後に出したもの (BveEx\2.0\_Release202611Backup\<日時>-next) です。
install.ps1 が途中で止まったときも、そのとき出したフォルダーで戻せます。
install.ps1 が入れたファイルと、そのあとにできた BveShadow.log / BveShadow.previous.log のうち前に無かったものを消し、
写しの BveShadow* を元の場所に戻します。今の BveShadow.log / BveShadow.previous.log は、消したり戻したりする前に
写しのフォルダーの logs-before-restore に写します (不具合を知らせるために保存したログを失わないためです)。
LoadedExtensions.xml が変わっていれば写しのものに戻します (今のものは写しのフォルダーに LoadedExtensions.before-restore.xml として残します)。
install.ps1 を 2 回以上使ったときは、新しい写しから順に戻します。古い写しを先に渡すと、何も変えずに止まります。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true, Position = 0)][string]$Backup,
    # このあとの写しがまだ戻されていなくても、この写しに戻します。ふだんは使いません。
    [switch]$Force,
    # 試験用です。写しの info.txt にある Extensions がふだんのフォルダーのときは使えません。
    [switch]$IgnoreRunningBve
)

$ErrorActionPreference = 'Stop'
$DefaultExt = 'C:\Users\Public\Documents\BveEx\2.0\Extensions'
function Say([string]$text) { Write-Host $text }

$Backup = [IO.Path]::GetFullPath($Backup).TrimEnd('\')
$info = Join-Path $Backup 'info.txt'
$beforeFile = Join-Path $Backup 'before.txt'
$saved = Join-Path $Backup 'files'
if (-not (Test-Path -LiteralPath $info) -or -not (Test-Path -LiteralPath $beforeFile) -or -not (Test-Path -LiteralPath $saved)) {
    throw "install.ps1 の写しのフォルダーではありません: $Backup"
}
function Read-Info([string]$path) {
    $result = @{ Extensions = $null; Date = $null; Restored = $false; Done = $false }
    foreach ($line in [IO.File]::ReadAllLines($path)) {
        if ($line -like 'extensions *') { $result.Extensions = $line.Substring(11) }
        elseif ($line -like 'date *') { $result.Date = $line.Substring(5) }
        elseif ($line -like 'restored *') { $result.Restored = $true }
        elseif ($line -eq 'state done') { $result.Done = $true }
    }
    return $result
}
$me = Read-Info $info
$Ext = $me.Extensions
if (-not $Ext -or -not (Test-Path -LiteralPath $Ext -PathType Container)) { throw "Extensions フォルダーがありません: $Ext" }
$BveExRoot = Split-Path -Parent $Ext

# この写しのあとに、同じ Extensions へ install.ps1 で入れて、まだ戻していない写しがあれば止めます (新しいものから戻します)。
if (-not $Force -and $me.Date) {
    $newer = @()
    foreach ($dir in @(Get-ChildItem -LiteralPath (Split-Path -Parent $Backup) -Directory -Force)) {
        if ([string]::Equals($dir.FullName.TrimEnd('\'), $Backup, [StringComparison]::OrdinalIgnoreCase)) { continue }
        $otherInfo = Join-Path $dir.FullName 'info.txt'
        if (-not (Test-Path -LiteralPath $otherInfo)) { continue }
        $other = Read-Info $otherInfo
        if ($other.Restored -or -not $other.Date) { continue }
        if (-not [string]::Equals(($other.Extensions + '').TrimEnd('\'), $Ext.TrimEnd('\'), [StringComparison]::OrdinalIgnoreCase)) { continue }
        if ([string]::CompareOrdinal($other.Date, $me.Date) -gt 0) { $newer += [pscustomobject]@{ Path = $dir.FullName; Date = $other.Date } }
    }
    if ($newer.Count -gt 0) {
        $list = ($newer | Sort-Object Date -Descending | ForEach-Object { '  ' + $_.Path }) -join [Environment]::NewLine
        throw ("この写しのあとにも install.ps1 で入れていて、まだ戻していない写しがあります。何も変えずに止めました。" +
            "新しいものから順に、次の写しを先に戻してください:" + [Environment]::NewLine + $list)
    }
}
if (-not $me.Done) { Say 'この写しは、install.ps1 が途中で止まったときのものです。入れる前の状態に戻します。' }

if ($IgnoreRunningBve -and [string]::Equals($Ext.TrimEnd('\'), $DefaultExt, [StringComparison]::OrdinalIgnoreCase)) {
    throw '-IgnoreRunningBve は試験用のフォルダーにだけ使えます。'
}
if (-not $IgnoreRunningBve) {
    $running = Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -like 'BveTs*' }
    if ($running) { throw 'BVE (BveTs.exe) が動いています。BVE を閉じてから、もう一度実行してください。' }
}

$beforeFiles = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
$beforeDirs = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
foreach ($line in [IO.File]::ReadAllLines($beforeFile)) {
    if ($line.StartsWith('F ')) { [void]$beforeFiles.Add($line.Substring(2)) }
    elseif ($line.StartsWith('D ')) { [void]$beforeDirs.Add($line.Substring(2)) }
}
$installedFile = Join-Path $Backup 'installed.txt'
$installed = @()
if (Test-Path -LiteralPath $installedFile) { $installed = @([IO.File]::ReadAllLines($installedFile) | Where-Object { $_ }) }

Say "戻します: $Ext"
# 今のログを先に写します。入れたあとに「ログを保存」などで書いたログを、消したり古いもので上書きしたりして失わないためです。
foreach ($log in @('BveShadow.log', 'BveShadow.previous.log')) {
    $path = Join-Path $Ext $log
    if (Test-Path -LiteralPath $path -PathType Leaf) {
        $keep = Join-Path $Backup 'logs-before-restore'
        if (-not (Test-Path -LiteralPath $keep)) { New-Item -ItemType Directory -Path $keep -Force | Out-Null }
        Copy-Item -LiteralPath $path -Destination (Join-Path $keep $log) -Force
        Say "  今のログを写しました: $(Join-Path $keep $log)"
    }
}
# install.ps1 が入れたもの、そのあと BveShadow が書いたログで、前に無かったものを消します。
foreach ($rel in ($installed + @('BveShadow.log', 'BveShadow.previous.log'))) {
    if ($beforeFiles.Contains($rel)) { continue }
    $path = Join-Path $Ext $rel
    if (Test-Path -LiteralPath $path -PathType Leaf) {
        Remove-Item -LiteralPath $path -Force
        Say "  消しました: $rel"
    }
}
# 写しを元の場所に戻します。
Get-ChildItem -LiteralPath $saved -Recurse -Force | Sort-Object FullName | ForEach-Object {
    $rel = $_.FullName.Substring($saved.Length + 1)
    $to = Join-Path $Ext $rel
    if ($_.PSIsContainer) {
        if (-not (Test-Path -LiteralPath $to)) { New-Item -ItemType Directory -Path $to -Force | Out-Null }
    }
    else {
        $dir = Split-Path -Parent $to
        if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
        $same = (Test-Path -LiteralPath $to -PathType Leaf) -and ((Get-FileHash -LiteralPath $to -Algorithm SHA256).Hash -eq (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash)
        if (-not $same) {
            Copy-Item -LiteralPath $_.FullName -Destination $to -Force
            Say "  戻しました: $rel"
        }
    }
}
# install.ps1 が作って、いま空のフォルダーを消します。
foreach ($rel in @('BveShadow.Vehicles\Presets', 'BveShadow.Vehicles', 'BveShadow.Routes')) {
    $path = Join-Path $Ext $rel
    if (-not $beforeDirs.Contains($rel) -and (Test-Path -LiteralPath $path -PathType Container) -and -not (Get-ChildItem -LiteralPath $path -Force)) {
        Remove-Item -LiteralPath $path -Force
        Say "  空のフォルダーを消しました: $rel"
    }
}
# LoadedExtensions.xml (install.ps1 は変えませんが、変わっていれば戻します)。
$savedXml = Join-Path $Backup 'LoadedExtensions.xml'
$xml = Join-Path $BveExRoot 'LoadedExtensions.xml'
if (Test-Path -LiteralPath $savedXml) {
    $differs = -not (Test-Path -LiteralPath $xml) -or ((Get-FileHash -LiteralPath $xml -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $savedXml -Algorithm SHA256).Hash)
    if ($differs) {
        if (Test-Path -LiteralPath $xml) { Copy-Item -LiteralPath $xml -Destination (Join-Path $Backup 'LoadedExtensions.before-restore.xml') -Force }
        Copy-Item -LiteralPath $savedXml -Destination $xml -Force
        Say '  戻しました: LoadedExtensions.xml'
    }
}
[IO.File]::AppendAllLines($info, [string[]]@("restored $(Get-Date -Format s)"), (New-Object Text.UTF8Encoding $true))
Say '終わりました。'
