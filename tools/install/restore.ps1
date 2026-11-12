<#
install.ps1 で入れる前の状態に戻します。BVE は起動しません。

  powershell -NoProfile -ExecutionPolicy Bypass -File restore.ps1 <写しのフォルダー>

写しのフォルダーは install.ps1 が最後に出したもの (BveEx\2.0\_Release202611Backup\<日時>-next) です。
install.ps1 が入れたファイルと、そのあとにできた BveShadow.log / BveShadow.previous.log のうち前に無かったものを消し、
写しの BveShadow* を元の場所に戻します。LoadedExtensions.xml が変わっていれば写しのものに戻します
(今のものは写しのフォルダーに LoadedExtensions.before-restore.xml として残します)。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true, Position = 0)][string]$Backup,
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
$Ext = $null
foreach ($line in [IO.File]::ReadAllLines($info)) { if ($line -like 'extensions *') { $Ext = $line.Substring(11) } }
if (-not $Ext -or -not (Test-Path -LiteralPath $Ext -PathType Container)) { throw "Extensions フォルダーがありません: $Ext" }
$BveExRoot = Split-Path -Parent $Ext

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
Say '終わりました。'
