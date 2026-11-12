<#
BveShadow を BveEX 2.0 の Extensions に入れます。BVE は起動しません。

  powershell -NoProfile -ExecutionPolicy Bypass -File install.ps1 -Mode Full
  powershell -NoProfile -ExecutionPolicy Bypass -File install.ps1 -Mode Full -Ini <BveShadow.ini のパス>
  powershell -NoProfile -ExecutionPolicy Bypass -File install.ps1 -Mode DllOnly

Full    : BveShadow.dll、BveShadow.ini (-Ini があればそのファイル)、BveShadow.rules.txt、BveShadow.README.md と
          路線の見本 16 個 (BveShadow.Routes) を入れます。BveShadow.Routes にある自分のファイルと、
          自分で直した見本は残します (前に配った見本のままのものだけを新しくします)。
DllOnly : BveShadow.dll だけを置きます。ini、rules、ログ、前に配った路線の見本、Presets のコピーは外します
          (BveShadow.Routes の自分のファイルと直した見本は残します。-KeepPresets で Presets も残せます)。

どちらも、先に Extensions の BveShadow* と LoadedExtensions.xml を
BveEx\2.0\_Release202611Backup\<日時>-next\ に写します。戻すときは restore.ps1 にそのフォルダーを渡します。
途中で止まったときも、同じフォルダーを restore.ps1 に渡せば戻せます。
diagnostics フォルダーと LoadedExtensions.xml は変えません。
Extensions\BveShadow\ (README の「すべてを入れる」の入れ方) に BveShadow.dll があるときは、何も変えずに止まります。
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

# README の「すべてを入れる」で入れた BveShadow フォルダー (Extensions\BveShadow\BveShadow.dll) があるときは、何も変えずに止まります。
# 残したまま Extensions に直に BveShadow.dll を置くと、BveShadow.dll が 2 つになるためです。
foreach ($dir in @(Get-ChildItem -LiteralPath $Ext -Directory -Force | Where-Object { $_.Name -like 'BveShadow*' })) {
    if (Get-ChildItem -LiteralPath $dir.FullName -Filter 'BveShadow.dll' -Recurse -File -Force -ErrorAction SilentlyContinue) {
        throw ("Extensions\$($dir.Name) の中に BveShadow.dll があります (zip の BveShadow フォルダーをそのまま入れた形です)。" +
            "install.ps1 は Extensions に直に BveShadow.dll を置く形だけを扱うので、何も変えずに止めました。" +
            "先に $($dir.FullName) を Extensions の外 (デスクトップなど) へ移してから、もう一度実行してください。" +
            "そのフォルダーの BveShadow.Routes などにある自分のファイルは、あとで Extensions\BveShadow.Routes などへ入れ直します。")
    }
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

    # 同梱のプリセットの、これまでに配った版の中身 (改行を LF にそろえた SHA-256。BuiltInPresets.ShippedContentHashes と同じ)。
    $shippedPresets = @{
        'C-ATS.txt'  = @('6d213bf41bf9c4129483a01996e24707f1f87ffc22a2e210ee7478a44755aacf', '53a962e87197e04a3d344c23d7bb1f7926c8a943d855881616ad1020dcb6f930')
        'keisei.txt' = @('95cc5b955c6843dbd477a309769dd96d5dbb15e5295e589a0a5768686ceb6985', 'f19295d80a2bee8adb9af50e030cdb7ec2cac1009fe6dfbe3869cede462bdc8b')
    }
    # 路線の見本の、これまでに配った版の中身 (改行を LF にそろえた SHA-256。samples\BveShadow.Routes の git の履歴のすべての版)。
    # このどれかと同じファイルは配ったままの見本なので、新しい見本に替えます (DllOnly では外します)。どれとも違うものは、直したものとして残します。
    # 見本を直したときは、新しい版の値をここに足します (ShippedRouteSamplesAreListedInInstallScript が確かめます)。
    $shippedRoutes = @{
        'KTKH_浅草線.txt' = @('0cfbd4fd1d79ee3b9aee80a27f39c61121d35426cfc6cfb0b1748647ebb50865', '336a8fcef0cb755fe132a761f8573eaf94feecf146e0e076bf53e64b47c8e444', '3cd3061db14e8951a5668091fc24772d1207d3da6b61c56fe3975f71576fe560', '3d180672548c34312c1045273ae2bd791ef6a1594e2e6a2c3639baf38b5e058e', '59c0fd042147913b2260c69e1ff85ae908eafcc3a05e6907d1a993c066ade3f7', '94579c418c34ea4d5da46796b8464006b3d4d24d25fe661cf3ac7fafbac0045a', 'a401b88bd2b047814f422447ffd7ed616149103d485251751a302626a26e7388')
        'YellowLine_Jakarta.txt' = @('4b00af1ff7e0e33eac0243db86cd35a136055b9f7b4fd2ed95ba3eca7c4f2144', '5f666c252384fa60ce2a6197997f17df03fc729339fed1b0616574f3fb12fa71', '784ef89445105cd553a4f38ef527df1a4457f5d41034561e1f26d9eed9c92f18')
        'りんかい線_TWR.txt' = @('64fcc3d6b7adc7f3cb8ccf0e50d48d0dcddb3a0aba9d0e30d6ecfed8fdb24b65')
        '中央西線_kuusemi.txt' = @('372eb847fabb1fac1a9fe997db1cc951fea87c2622871d16c2278ebe558805a5')
        '京成本線_se.txt' = @('406ee78574026fba9b3bac13342e0de8bdccdd04d11027c0656bc9788867af3c', '4a76a04e79dffcdd58b6a3c7398af3547d6ecc2942f4f8be14257b76a2ecfabd', '5e048b912bd022c3993d0d3193287d4dabb5cbd56d0c024c1593c1773d3d0294', '7ebea96de86923821cad62748b2793cc44fc36c8a0046a22dca947ff19165dfb')
        '副都心線_shuttle.txt' = @('3c7fb1ce8c3a0c66df72b56a4e7a6f07408f7d9def877ded2d72fa9b5bfa429e')
        '南海高野線_Semboku.txt' = @('33e8e98f512867bf12cdba4eafd0a9fe5c7d4b93ccf4ab4dfcc1a027b7a5836e', 'a2c37e9a65be858ded7828956b207353cafc414155c2521f67fa9b2a713374c8', 'cd48b3c10457d56bbed7dc30b6d62d6c75e794250c1666ac207671fafc989793')
        '新京成線_Shin_Keisei.txt' = @('5fee334cd186babfb1238a55162f75b33f059b692085f2ec305b78237c70f76b', 'f33b942b8b62e8ed35c204fd623334f742f234c197ac60be872dcf828b253878', 'ffec03abac9f1efd64ae0f7b6b19869fd996bb0486cbb459b3853cc59499362d')
        '有楽町線_40winks.txt' = @('3d61df302b2c766d8f25362ad1736506e6ef0844a6d293bc8f12a4ec790d81b3')
        '東京モノレール_shuttle.txt' = @('027a696cb92120ae85cc8f3bc5322d3a2350bd69f1a8fa0acbca0068d34694b1', '2e6bcb0a7089ab788f96107608185148432ef71a7992ebd52f98e61d7ce8d010', 'e7a76a915a5eaea6344655f2e854887360def1858d062b1c7eeb53dc2bedbc69')
        '東武東上線_tobu_TJ.txt' = @('0d6d1360ad9c8205a828c411c7c631ca3aec1f3f8a495cd2730a284f87e17927', '2f49f6dc9327f6b941cb61b1d13eec6427e8e5c18c7fd751d6f12e4e7d41374b', '94cf350f476762130fb8d8bd01ac212265eedff2e915214300a32d07572d8a2a')
        '東海道線_70s.txt' = @('9f77ba823ef5b106b9003093ff9b4409d2ed3bdf7d700bf4509bf508069d25c4', 'b08d405c884547b43eae1225f35313b7f3e61a456779dad9365a64bf1735339e', 'bef4ba6212d4c84b3619542be1b41015ee32eac2d5024b79d565328d2dba8674')
        '武蔵野線・京葉線_maihime.txt' = @('274327aa7db485354fba70c97c9d393face6c0d83b6fe142357a67278edc665c', '7ce784b9099934697acd0875d7b8999ad60485d575752dc2f7f1d4ca9ee6eaac', 'e61854e0a5188f159471ba9dc6ab723dd95a439d46228742740d82f679c7fec6')
        '西武池袋線_nanakuro.txt' = @('6620ced3a207e045307be4ef6aa94ccd8aa7cbe87c0df93fdf2a97c501a3c893', '67c6f9f3315eb1d8acd373a1770bfd27a626e09442bacea230bae603835c06d9', '9e6246781f1b8d5b67c648cb83e5442fa093dd18028e9d3537106475b3df44cd')
        '阪和線_iz.txt' = @('5d6bd0ba953b9ddcbb51154e7220e756bc96a13aa1d378da3261df197906ed62', 'bdc537b21517209e5705d10795706603d1a90390c8124ea47817cab7d72bd372', 'd0531013abfbd865d82e7b69b32737fb0e61515942d6661561bc5172c6489c02')
        '阪急神戸線_BVE56.txt' = @('2fe8524b52db9694ece7084a4bd404ec608f306fa8089244bdcfcc12e4fe4ea2', '73d0a1f5f265673d7dc5445526f4f373ba23eced7a3e78fe772de83ae7aae145', 'd823b0a2e13d31849f5544720ba5c56e6f60d6843de67f23bc9a4685d2eaa7a0')
    }
    function Add-Shipped([hashtable]$table, [string]$name, [string]$hash) {
        if ($table.ContainsKey($name)) { if ($table[$name] -notcontains $hash) { $table[$name] = @($table[$name]) + $hash } }
        else { $table[$name] = @($hash) }
    }
    $presetSamples = Join-Path $src 'samples\BveShadow.Vehicles\Presets'
    if (Test-Path -LiteralPath $presetSamples) {
        Get-ChildItem -LiteralPath $presetSamples -Filter '*.txt' -File | ForEach-Object { Add-Shipped $shippedPresets $_.Name (Content-Hash $_.FullName) }
    }

    # ---- 変える前に、入れるものをすべて確かめます (ここで止まれば、何も変えていません) ----
    $toPut = New-Object 'System.Collections.Generic.List[object]'
    $toPut.Add(@((Check-Sum 'BveShadow.dll'), 'BveShadow.dll'))
    $routeSources = @{}
    $ourRoutes = @(Get-ChildItem -LiteralPath (Join-Path $src 'samples\BveShadow.Routes') -Filter '*.txt' -File | ForEach-Object { $_.Name })
    foreach ($name in $ourRoutes) {
        $from = Check-Sum "samples\BveShadow.Routes\$name"
        $routeSources[$name] = $from
        Add-Shipped $shippedRoutes $name (Content-Hash $from)
    }
    $iniTarget = Join-Path $Ext 'BveShadow.ini'
    $keepIni = $false
    if ($Mode -eq 'Full') {
        if ($Ini) {
            if ([string]::Equals($Ini, [IO.Path]::GetFullPath($iniTarget), [StringComparison]::OrdinalIgnoreCase)) { $keepIni = $true }
            else { $toPut.Add(@($Ini, 'BveShadow.ini')) }
        }
        else { $toPut.Add(@((Check-Sum 'BveShadow.ini'), 'BveShadow.ini')) }
        $toPut.Add(@((Check-Sum 'BveShadow.rules.txt'), 'BveShadow.rules.txt'))
        $toPut.Add(@((Check-Sum 'README.md'), 'BveShadow.README.md'))
    }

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
    $utf8 = New-Object Text.UTF8Encoding $true
    [IO.File]::WriteAllLines((Join-Path $backup 'before.txt'), $before.ToArray(), $utf8)
    # info.txt は変える前に書きます。途中で止まっても、restore.ps1 でこのフォルダーから戻せます。
    $infoFile = Join-Path $backup 'info.txt'
    $infoLines = @("mode $Mode", "extensions $Ext", "date $(Get-Date -Format s)")
    [IO.File]::WriteAllLines($infoFile, @($infoLines + 'state started'), $utf8)
    $installedFile = Join-Path $backup 'installed.txt'
    $removedFile = Join-Path $backup 'removed.txt'
    [IO.File]::WriteAllLines($installedFile, [string[]]@(), $utf8)
    [IO.File]::WriteAllLines($removedFile, [string[]]@(), $utf8)
    Say "写しを取りました: $backup"
    $restoreLine = "powershell -NoProfile -ExecutionPolicy Bypass -File `"$(Join-Path $PSScriptRoot 'restore.ps1')`" `"$backup`""

    function Put([string]$from, [string]$relative) {
        $to = Join-Path $Ext $relative
        $dir = Split-Path -Parent $to
        if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
        # 写す前に installed.txt に書きます。写す途中で止まっても、restore.ps1 が消せるようにです。
        [IO.File]::AppendAllLines($installedFile, [string[]]@($relative), $utf8)
        Copy-Item -LiteralPath $from -Destination $to -Force
        Say "  入れました: $relative"
    }
    function Drop([string]$relative) {
        $path = Join-Path $Ext $relative
        if (Test-Path -LiteralPath $path -PathType Leaf) {
            Remove-Item -LiteralPath $path -Force
            [IO.File]::AppendAllLines($removedFile, [string[]]@($relative), $utf8)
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
    # BveShadow.Routes の見本と同じ名前のファイルが、配ったままの見本 (どれかの版) かどうかです。
    function Is-ShippedRoute([System.IO.FileInfo]$file) {
        return $shippedRoutes.ContainsKey($file.Name) -and ($shippedRoutes[$file.Name] -contains (Content-Hash $file.FullName))
    }

    $routesDir = Join-Path $Ext 'BveShadow.Routes'
    $presetsDir = Join-Path $Ext 'BveShadow.Vehicles\Presets'
    try {
        Say "入れます ($Mode):"
        foreach ($pair in $toPut) {
            Put $pair[0] $pair[1]
            if ($pair[1] -eq 'BveShadow.ini' -and $Ini) { Say "    (BveShadow.ini は $Ini の中身です)" }
        }
        if ($keepIni) { Say "  そのまま: BveShadow.ini (-Ini が今の BveShadow.ini です)" }

        if ($Mode -eq 'Full') {
            foreach ($name in $ourRoutes) {
                $to = Join-Path $routesDir $name
                if (Test-Path -LiteralPath $to -PathType Leaf) {
                    $file = Get-Item -LiteralPath $to -Force
                    if (-not (Is-ShippedRoute $file)) {
                        Say "  残しました (直した見本): BveShadow.Routes\$name  (新しい見本は zip の samples\BveShadow.Routes にあります)"
                        continue
                    }
                }
                Put $routeSources[$name] "BveShadow.Routes\$name"
            }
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
                    if (Is-ShippedRoute $_) { Drop "BveShadow.Routes\$($_.Name)" }
                    elseif ($ourRoutes -contains $_.Name) { Say "  残しました (直した見本): BveShadow.Routes\$($_.Name)" }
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

        $version = (Get-Item -LiteralPath (Join-Path $Ext 'BveShadow.dll')).VersionInfo.ProductVersion
        [IO.File]::WriteAllLines($infoFile, @($infoLines + "version $version" + 'state done'), $utf8)
    }
    catch {
        Say ''
        Say "途中で止まりました: $($_.Exception.Message)"
        Say "入れる前に戻すときは、次を実行してください:"
        Say "  $restoreLine"
        throw
    }

    # 確かめ (書き換えはしません)。
    if (Test-Path -LiteralPath $loaded) {
        $xml = [IO.File]::ReadAllText($loaded)
        if ($xml -notmatch 'Path="BveShadow\.dll"') { Say '注意: LoadedExtensions.xml に BveShadow.dll がありません。BVE の拡張機能の画面で有効にしてください。' }
        elseif ($xml -match 'Path="BveShadow\.dll"[^>]*IsEnabled="false"') { Say '注意: LoadedExtensions.xml で BveShadow.dll が無効です。BVE の拡張機能の画面で有効にしてください。' }
    }
    Say ''
    Say "終わりました。BveShadow $version ($Mode)"
    Say "戻すとき: $restoreLine"
}
finally {
    if ($temp -and (Test-Path -LiteralPath $temp)) { Remove-Item -LiteralPath $temp -Recurse -Force }
}
