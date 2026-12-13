[CmdletBinding()]
param(
    # 比べる元 (A) のコミットです。B は作業ツリーのソース (未コミットの変更を含む) です。
    [string]$Base = '4a8441b',
    # リポジトリのルートです。既定はこのスクリプトの 2 つ上のフォルダー (tools\ShadowBench の上) です。
    [string]$Repo,
    # 結果を置くフォルダーです。既定は %TEMP%\BveShadow-bench\ab-<日時> (リポジトリの外) です。
    [string]$Out,
    [int]$Rounds = 3,
    [string]$Qualities = 'low,medium,high,ultra',
    # 時間 (timing) は交互に Rounds 組、見た目 (look) と走行中の変化 (motion) は決まった結果になるので 1 組だけ測ります。
    [switch]$Look,
    [switch]$Motion,
    # 目安の比が幅の外の組 (測っている間に PC の状態が変わった組) があった段階は、どの区間も揃った組が Rounds 組になるまで、最大この数だけ組を足します。
    [int]$MaxExtraRounds = 6,
    # BveShadow.Bench.exe へそのまま渡す引数です (例: -Extra '--draw','800'、または -Extra "--draw 800")。
    [string[]]$Extra = @()
)

# 変更前 (A) と変更後 (B) の BveShadow.Bench を作り、交互に測って比べます。
# BVE は起動しません。作業ツリーには書き込みません (A のソースは git archive で結果のフォルダーへ取り出します)。
# 測定道具のソースは A と B で同じ (今のもの) です。そのため測定道具は、比べる元のどの版のソースでもビルドできなければなりません (BenchAccess.cs)。
# pairs が遅くなった項目 (SLOWER) を見つけたら、終了コード 2 で終わります。

$ErrorActionPreference = 'Stop'
# powershell -File から呼ぶと、-Extra '--draw','800' は 1 つの文字列になります。その場合は -Extra "--draw 800" と書けば、空白で分けます。
if ($Extra.Count -eq 1 -and $Extra[0] -match '\s') { $Extra = @($Extra[0] -split '\s+' | Where-Object { $_ }) }
$bench = $PSScriptRoot
if (-not $Repo) { $Repo = Split-Path -Parent (Split-Path -Parent $bench) }
$Repo = [IO.Path]::GetFullPath($Repo)
if (-not $Out) { $Out = Join-Path $env:TEMP ('BveShadow-bench\ab-' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
$Out = [IO.Path]::GetFullPath($Out)
New-Item -ItemType Directory -Path $Out -Force | Out-Null

function Build([string]$sourceRoot, [string]$target) {
    & dotnet build (Join-Path $bench 'ShadowBench.csproj') -c Release --no-incremental -nologo -v:q "-p:BveShadowSourceRoot=$sourceRoot" -o $target
    if ($LASTEXITCODE -ne 0) { throw "ビルドに失敗しました: $sourceRoot" }
}

function Read-Report([string]$dir) {
    Get-Content -LiteralPath (Join-Path $dir 'report.json') -Raw -Encoding UTF8 | ConvertFrom-Json
}

function Test-Steady([double]$ratio, [double]$tolerance = 0.05) { return ($ratio -ge 1 - $tolerance -and $ratio -le 1 + $tolerance) }

# 組ごとの目安の比 (B ÷ A) を出し、段階と区間 (run、stop、jump) ごとに、目安の揃った区間の名前 ("medium|stop" など) を返します。
# CPU は決まった量の計算の時間、GPU は BVE の代わりに描く景色の GPU 時間 (走行・停車・ジャンプのそれぞれ) です。
# どちらも A と B で同じ仕事なので、1 から離れた組は、測っている間に PC の状態が変わった組です。pairs はその組を区間ごとに除いて判定します。
# CPU は 0.95〜1.05、走行の GPU は 0.90〜1.10、停車とジャンプの GPU (300 フレームで、それ自体が ±5% ほど揺れる) は 0.85〜1.15 で見ます。
# GPU の幅を CPU より広く取るのは、BveShadow の描画の命令が減ると、次のフレームの景色の描画 (CPU が命令を積む時間と、それに沿って進む GPU の時間) も
# 3〜7% 短くなり、景色の GPU 時間が A と B で同じ仕事にならないためです (段階 3)。途中で GPU の目安が 1.5〜2 倍になったような組は、この幅でも除けます。
# 区間は、CPU と走行の GPU と、その区間の GPU が揃ったときに揃ったとみなします (Compare.cs の RunPairs と同じ決まりです)。
function Show-Reference([string]$a, [string]$b, [int]$round) {
    $ra = Read-Report $a
    $rb = Read-Report $b
    $steadySegments = @()
    foreach ($qa in $ra.timing) {
        $qb = $rb.timing | Where-Object { $_.quality -eq $qa.quality } | Select-Object -First 1
        if (-not $qb) { continue }
        $calA = ($qa.calibrationCpuMs | Measure-Object -Average).Average
        $calB = ($qb.calibrationCpuMs | Measure-Object -Average).Average
        $cpu = if ($calA -gt 0) { $calB / $calA } else { [double]::NaN }
        $gpuText = @()
        $ratios = @{}
        foreach ($segment in @('run', 'stop', 'jump')) {
            $gpuA = [double]$qa.segments.$segment.gpuMs.bveScene.mean
            $gpuB = [double]$qb.segments.$segment.gpuMs.bveScene.mean
            $ratios[$segment] = if ($gpuA -gt 0) { $gpuB / $gpuA } else { [double]::NaN }
            $gpuText += ('{0} {1:0.000}' -f $segment, $ratios[$segment])
        }
        $base = (Test-Steady $cpu) -and (Test-Steady $ratios['run'] 0.10)
        $off = @()
        foreach ($segment in @('run', 'stop', 'jump')) {
            $tolerance = if ($segment -eq 'run') { 0.10 } else { 0.15 }
            if ($base -and (Test-Steady $ratios[$segment] $tolerance)) { $steadySegments += "$($qa.quality)|$segment" }
            else { $off += $segment }
        }
        $steady = $off.Count -eq 0
        $note = if ($steady) { '' } else { "  (幅の外です。pairs はこの組の $($off -join '・') を除きます)" }
        $line = '組 {0} {1,-7} 目安の比 (B÷A): CPU {2:0.000}、GPU {3}{4}' -f $round, $qa.quality, $cpu, ($gpuText -join ' / '), $note
        Write-Host $line
        Add-Content -LiteralPath (Join-Path $Out 'reference.txt') -Value $line -Encoding UTF8
    }
    return , $steadySegments
}

$srcA = Join-Path $Out 'src-a'
New-Item -ItemType Directory -Path $srcA -Force | Out-Null
$tarFile = Join-Path $Out 'src-a.tar'
& git -C $Repo archive --format=tar -o $tarFile $Base src/BveShadow
if ($LASTEXITCODE -ne 0) { throw "git archive に失敗しました: $Base" }
& tar -xf $tarFile -C $srcA
if ($LASTEXITCODE -ne 0) { throw 'tar の展開に失敗しました。' }
Remove-Item -LiteralPath $tarFile

$head = (& git -C $Repo rev-parse --short HEAD).Trim()
$dirty = [bool](& git -C $Repo status --porcelain -- src/BveShadow)
Build (Join-Path $srcA 'src\BveShadow') (Join-Path $Out 'exe-a')
Build (Join-Path $Repo 'src\BveShadow') (Join-Path $Out 'exe-b')
$exeA = Join-Path $Out 'exe-a\BveShadow.Bench.exe'
$exeB = Join-Path $Out 'exe-b\BveShadow.Bench.exe'
$labelA = "A $Base"
$labelB = "B $head" + $(if ($dirty) { ' (未コミットの変更あり)' } else { '' })

$pairs = @()
$qualityList = @($Qualities -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$steadyCount = @{}
foreach ($q in $qualityList) { foreach ($segment in @('run', 'stop', 'jump')) { $steadyCount["$q|$segment"] = 0 } }
$r = 0
while ($true) {
    $r++
    # 目安の揃った組が Rounds 組に届かない区間がある段階だけを測り直します。初めの Rounds 組は全部の段階を測ります。
    $need = if ($r -le $Rounds) { $qualityList } else {
        @($qualityList | Where-Object { $q = $_; @('run', 'stop', 'jump') | Where-Object { $steadyCount["$q|$_"] -lt $Rounds } })
    }
    if ($need.Count -eq 0) { break }
    if ($r -gt $Rounds + $MaxExtraRounds) {
        Write-Host ('目安の揃った組が {0} 組に届かない段階があります: {1}。pairs.txt の注意を見てください。' -f $Rounds, ($need -join ', '))
        break
    }
    if ($r -gt $Rounds) { Write-Host ('組 {0}: 目安の揃った組が足りない段階 ({1}) を測り直します。' -f $r, ($need -join ', ')) }
    $a = Join-Path $Out "timing-a$r"
    $b = Join-Path $Out "timing-b$r"
    $roundQualities = $need -join ','
    # A B B A の順にして、測っている間の PC の状態の変化 (温度など) が片方に偏らないようにします。
    $order = if ($r % 2 -eq 1) { @('a', 'b') } else { @('b', 'a') }
    foreach ($side in $order) {
        if ($side -eq 'a') { & $exeA --output $a --label $labelA --modes timing --qualities $roundQualities @Extra }
        else { & $exeB --output $b --label $labelB --modes timing --qualities $roundQualities @Extra }
        if ($LASTEXITCODE -ne 0) { throw "測定に失敗しました ($side, 組 $r)。" }
    }
    foreach ($key in (Show-Reference $a $b $r)) { $steadyCount[$key]++ }
    $pairs += @($a, $b)
}
& $exeB pairs @pairs --out (Join-Path $Out 'pairs.txt')
$pairsExit = $LASTEXITCODE

$modes = @()
if ($Look) { $modes += 'look' }
if ($Motion) { $modes += 'motion' }
if ($modes.Count -gt 0) {
    $m = $modes -join ','
    & $exeA --output (Join-Path $Out 'image-a') --label $labelA --modes $m --qualities $Qualities @Extra
    if ($LASTEXITCODE -ne 0) { throw '見た目の測定に失敗しました (a)。' }
    & $exeB --output (Join-Path $Out 'image-b') --label $labelB --modes $m --qualities $Qualities @Extra
    if ($LASTEXITCODE -ne 0) { throw '見た目の測定に失敗しました (b)。' }
    & $exeB compare (Join-Path $Out 'image-a') (Join-Path $Out 'image-b') --out (Join-Path $Out 'image-compare')
}
Write-Host "結果: $Out"
if ($pairsExit -ne 0) {
    Write-Host '判定: pairs.txt に、B が A より遅い項目 (SLOWER) があります。'
    exit 2
}
exit 0
