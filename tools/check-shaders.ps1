[CmdletBinding()]
param(
    [string]$Compiler,
    # 命令の枠 (fxc の「approximately N instruction slots used」) の表を Markdown で書くファイルです。
    [string]$Report
)

# シェーダーを BVE を起動せずにコンパイルして、文法の誤りと命令の枠の数を確かめます。
# どのファイルをどのプロファイルでコンパイルするかは、本体の呼び出し (ShaderSet.Compile と ShaderSet.CompilePixelShader) から読み取ります。
# ShaderSet.Compile の物は、実行時と同じく頂点・ピクセルシェーダーの組を変種の数だけ (bit0 = HAS_NORMAL、bit1 = HAS_UV、BVESHADOW = 1)、
# CompilePixelShader の物は、ピクセルシェーダーだけを定義なしでコンパイルします。Shaders フォルダーのどのファイルも、どちらかで呼ばれていなければ失敗にします。
# ShaderSet.Compile の物でソースに INSTANCED があるものは、インスタンスで描く頂点シェーダー (ShaderSet.Instanced の bit、INSTANCED = 1) も変種の数だけコンパイルします。
# 呼び出しに定義の名前 (ShaderSet.Compile の 3 番目、CompilePixelShader の 4 番目の引数の文字列) があれば、その名前 = 1 も足してコンパイルします。
# 同じファイルを定義ありと定義なしの両方で呼んでいれば、両方を確かめます。
# ピクセルシェーダーは変種 0〜3 の物をそのまま使うので、ここではコンパイルしません。
# ShaderSet の変種の作り方 (Defines) を変えたときは、下の Get-VariantDefines も合わせてください。

$ErrorActionPreference = 'Stop'
$repoPath = Split-Path -Parent $PSScriptRoot
$sourcePath = Join-Path $repoPath 'src\BveShadow'
$shaderPath = Join-Path $sourcePath 'Shaders'
if (-not $Compiler) {
    $sdkPath = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    $Compiler = Get-ChildItem -Path "$sdkPath\*\x64\fxc.exe" -ErrorAction SilentlyContinue |
        Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $Compiler -or -not (Test-Path -LiteralPath $Compiler)) {
    throw 'fxc.exe was not found. Install the Windows SDK or pass -Compiler with its full path.'
}

# ---- 実行時のプロファイルを本体のソースから読みます ----
$shaderSetSource = Get-Content -LiteralPath (Join-Path $sourcePath 'Rendering\ShaderSet.cs') -Raw -Encoding UTF8
function Find-One([string]$text, [string]$pattern, [string]$what) {
    $m = [regex]::Match($text, $pattern)
    if (-not $m.Success) { throw "ShaderSet.cs から $what を読み取れません (パターン: $pattern)。" }
    return $m.Groups[1].Value
}
$vertexProfile = Find-One $shaderSetSource '"VSMain",\s*"(vs_\d_\d)"' '頂点シェーダーのプロファイル'
$pixelProfile = Find-One $shaderSetSource '"PSMain",\s*"(ps_\d_\d)"' 'ピクセルシェーダーのプロファイル'
$defaultPixelProfile = Find-One $shaderSetSource 'CompilePixelShader\([^)]*string\s+profile\s*=\s*"(ps_\d_\d)"' 'CompilePixelShader の既定のプロファイル'
$variantCount = [int](Find-One $shaderSetSource 'new\s+VertexShader\[(\d+)\]' '変種の数')
$instancedBit = [int](Find-One $shaderSetSource 'const\s+int\s+Instanced\s*=\s*(\d+)' 'インスタンスの変種の bit')

function Get-VariantDefines([int]$variant, [string]$extra) {
    $defines = @()
    if ($extra) { $defines += "$extra=1" }
    if ($variant -band 1) { $defines += 'HAS_NORMAL=1' }
    if ($variant -band 2) { $defines += 'HAS_UV=1' }
    if ($variant -band $instancedBit) { $defines += 'INSTANCED=1' }
    $defines += 'BVESHADOW=1'
    return , $defines
}

$programs = New-Object System.Collections.Generic.List[object]
$seen = @{}
foreach ($file in Get-ChildItem -LiteralPath $sourcePath -Recurse -Filter '*.cs') {
    $text = Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8
    foreach ($m in [regex]::Matches($text, 'ShaderSet\.Compile\(\s*[^,()]+,\s*"([A-Za-z0-9_]+\.hlsl)"\s*(?:,\s*"([A-Za-z0-9_]+)"\s*)?\)')) {
        $name = $m.Groups[1].Value
        $extra = if ($m.Groups[2].Success) { $m.Groups[2].Value } else { '' }
        if ($seen.ContainsKey("set|$name|$extra")) { continue }
        $seen["set|$name|$extra"] = $true
        for ($variant = 0; $variant -lt $variantCount; $variant++) {
            foreach ($entry in @(@('VSMain', $vertexProfile), @('PSMain', $pixelProfile))) {
                $programs.Add([pscustomobject]@{ File = $name; Entry = $entry[0]; Profile = $entry[1]; Variant = "$variant"; Defines = (Get-VariantDefines $variant $extra) })
            }
        }
        $shaderText = Get-Content -LiteralPath (Join-Path $shaderPath $name) -Raw -Encoding UTF8
        if ($shaderText -match '\bINSTANCED\b') {
            for ($variant = 0; $variant -lt $variantCount; $variant++) {
                $instanced = $variant -bor $instancedBit
                $programs.Add([pscustomobject]@{ File = $name; Entry = 'VSMain'; Profile = $vertexProfile; Variant = "$instanced"; Defines = (Get-VariantDefines $instanced $extra) })
            }
        }
    }
    foreach ($m in [regex]::Matches($text, 'ShaderSet\.CompilePixelShader\(\s*[^,()]+,\s*"([A-Za-z0-9_]+\.hlsl)"\s*(?:,\s*"(ps_\d_\d)"\s*)?(?:,\s*"([A-Za-z0-9_]+)"\s*)?\)')) {
        $name = $m.Groups[1].Value
        $profile = if ($m.Groups[2].Success) { $m.Groups[2].Value } else { $defaultPixelProfile }
        $extra = if ($m.Groups[3].Success) { $m.Groups[3].Value } else { '' }
        if ($seen.ContainsKey("ps|$name|$profile|$extra")) { continue }
        $seen["ps|$name|$profile|$extra"] = $true
        $psDefines = if ($extra) { @("$extra=1") } else { @() }
        $programs.Add([pscustomobject]@{ File = $name; Entry = 'PSMain'; Profile = $profile; Variant = '-'; Defines = $psDefines })
    }
}

# Shaders フォルダーのファイルと、呼び出しの名前が 1 対 1 で合うかを確かめます。
$used = @($programs | ForEach-Object { $_.File } | Sort-Object -Unique)
$present = @(Get-ChildItem -LiteralPath $shaderPath -Filter '*.hlsl' | ForEach-Object { $_.Name } | Sort-Object)
$unused = @($present | Where-Object { $used -notcontains $_ })
$missing = @($used | Where-Object { $present -notcontains $_ })
if ($unused.Count -gt 0) { throw "本体のどこからもコンパイルされないシェーダーがあります: $($unused -join ', ')" }
if ($missing.Count -gt 0) { throw "呼び出しにあるのに Shaders フォルダーに無いシェーダーがあります: $($missing -join ', ')" }

function Invoke-Fxc([string[]]$arguments) {
    # fxc は注意を標準エラーに書きます。Windows PowerShell 5.1 で Stop のまま 2>&1 にすると、注意だけで止まるので、ここだけ Continue にします。
    $ErrorActionPreference = 'Continue'
    $output = & $Compiler @arguments 2>&1 | ForEach-Object { "$_" }
    return [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = $output }
}

# プログラムごとの命令枠の上限です。どの変種でも、超えたら失敗にします。
# 局所光のシェーダー (LocalLight) の PS は、車両の灯火 (docs/vehicle-syntax.md) を足す前は 648 / 665 / 648 / 665 でした
# (variant 0〜3、fxc 10.0.26100、/O3。variant 1 と 3 が法線ありです)。灯火の描画 (前照灯の分岐と重み、にじみの向きの項) を足したあとは
# 703 / 720 / 703 / 720 です。760 枠を超えたら失敗にします (車両の仕様 10.5)。
$slotLimits = @{ 'LocalLight.hlsl|PSMain' = 760 }
$localLightSlots = @()
$scratchPath = Join-Path ([IO.Path]::GetTempPath()) ('BveShadow-shaders-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $scratchPath | Out-Null
$compiledCount = 0
$rows = New-Object System.Collections.Generic.List[object]
try {
    foreach ($program in $programs) {
        $binary = Join-Path $scratchPath 'shader.bin'
        $listing = Join-Path $scratchPath 'shader.asm'
        if (Test-Path -LiteralPath $listing) { Remove-Item -LiteralPath $listing }
        $compilerArguments = @('/nologo', '/O3', '/T', $program.Profile, '/E', $program.Entry)
        foreach ($define in $program.Defines) { $compilerArguments += "/D$define" }
        $compilerArguments += @('/Fo', $binary, '/Fc', $listing, (Join-Path $shaderPath $program.File))
        $result = Invoke-Fxc $compilerArguments
        $label = "$($program.File) $($program.Entry) $($program.Profile) variant=$($program.Variant)"
        if ($result.ExitCode -ne 0) {
            $result.Output | Write-Output
            throw "$label failed (exit $($result.ExitCode))."
        }
        $slots = ''; $texture = ''; $arithmetic = ''
        $m = [regex]::Match((Get-Content -LiteralPath $listing -Raw), 'approximately (\d+) instruction slots? used(?: \((\d+) texture, (\d+) arithmetic\))?')
        if ($m.Success) {
            $slots = $m.Groups[1].Value
            if ($m.Groups[2].Success) { $texture = $m.Groups[2].Value; $arithmetic = $m.Groups[3].Value }
        }
        $limitKey = "$($program.File)|$($program.Entry)"
        if ($program.File -eq 'LocalLight.hlsl' -and $program.Entry -eq 'PSMain') { $localLightSlots += if ($slots) { $slots } else { '?' } }
        if ($slotLimits.ContainsKey($limitKey)) {
            if (-not $slots) { throw "${label}: the instruction slot count was not found in the listing." }
            if ([int]$slots -gt $slotLimits[$limitKey]) { throw "$label uses $slots instruction slots (limit $($slotLimits[$limitKey]))." }
        }
        $definesText = if ($program.Defines.Count -gt 0) { $program.Defines -join ' ' } else { '-' }
        $rows.Add([pscustomobject]@{ File = $program.File; Entry = $program.Entry; Profile = $program.Profile; Variant = $program.Variant; Defines = $definesText; Slots = $slots; Texture = $texture; Arithmetic = $arithmetic })
        $detail = if ($texture) { " ($texture texture, $arithmetic arithmetic)" } else { '' }
        Write-Host ('{0,-22} {1,-6} {2,-6} variant {3,-2} {4,5} slots{5}' -f $program.File, $program.Entry, $program.Profile, $program.Variant, $slots, $detail)
        $compiledCount++
    }
    Write-Host "$compiledCount shader programs compiled with $Compiler ($($used.Count) files)"
    Write-Host ("LocalLight PSMain instruction slots (variant 0-3): " + ($localLightSlots -join ' / '))
    if ($Report) {
        $lines = @(
            "# シェーダーの命令の枠 (fxc /O3)",
            "",
            "fxc: $Compiler",
            "",
            "| ファイル | 入口 | プロファイル | 変種 | 定義 | 枠 | テクスチャ | 演算 |",
            "| --- | --- | --- | --- | --- | ---: | ---: | ---: |"
        )
        foreach ($row in $rows) {
            $lines += "| $($row.File) | $($row.Entry) | $($row.Profile) | $($row.Variant) | $($row.Defines) | $($row.Slots) | $($row.Texture) | $($row.Arithmetic) |"
        }
        $reportPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Report)
        $reportDirectory = Split-Path -Parent $reportPath
        if ($reportDirectory) { New-Item -ItemType Directory -Path $reportDirectory -Force | Out-Null }
        [IO.File]::WriteAllLines($reportPath, [string[]]$lines, (New-Object System.Text.UTF8Encoding($true)))
        Write-Host "Slot report: $reportPath"
    }
}
finally {
    # Only remove the exact fresh scratch directory created by this run.
    $resolvedScratch = [IO.Path]::GetFullPath($scratchPath)
    $resolvedTemp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
    if ($resolvedScratch.StartsWith($resolvedTemp, [StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetFileName($resolvedScratch).StartsWith('BveShadow-shaders-')) {
        Remove-Item -LiteralPath $resolvedScratch -Recurse -Force
    }
}
