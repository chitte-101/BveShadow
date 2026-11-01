[CmdletBinding()]
param([string]$Compiler)

$ErrorActionPreference = 'Stop'
$repoPath = Split-Path -Parent $PSScriptRoot
if (-not $Compiler) {
    $sdkPath = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    $Compiler = Get-ChildItem -Path "$sdkPath\*\x64\fxc.exe" -ErrorAction SilentlyContinue |
        Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $Compiler -or -not (Test-Path -LiteralPath $Compiler)) {
    throw 'fxc.exe was not found. Install the Windows SDK or pass -Compiler with its full path.'
}

$scratchPath = Join-Path ([IO.Path]::GetTempPath()) ('BveShadow-shaders-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $scratchPath | Out-Null
$compiledCount = 0
# 局所光のシェーダー (LocalLight) の PS の命令枠です。車両の灯火 (docs/vehicle-syntax.md) を足す前は 648 / 665 / 648 / 665 でした
# (variant 0〜3、fxc 10.0.26100、/O3。variant 1 と 3 が法線ありです)。灯火の描画 (前照灯の分岐と重み、にじみの向きの項) を足したあとは
# 703 / 720 / 703 / 720 です。760 枠を超えたら失敗にします (車両の仕様 10.5)。
$localLightSlotLimit = 760
$localLightSlots = @()
try {
    foreach ($shaderName in @('ShadowCaster', 'GlassCaster', 'ShadowReceiver', 'AoDepth', 'LocalLight', 'SpotCaster', 'ShadowOverlay', 'ShadowComposite', 'LightComposite', 'AmbientOcclusion', 'AoBlur', 'SunProbe')) {
        $shaderPath = Join-Path $repoPath "src\BveShadow\Shaders\$shaderName.hlsl"
        $variantCount = if ($shaderName -in @('ShadowCaster', 'GlassCaster', 'ShadowReceiver', 'AoDepth', 'LocalLight', 'SpotCaster')) { 4 } else { 1 }
        for ($variant = 0; $variant -lt $variantCount; $variant++) {
            $defines = @('/DBVESHADOW=1')
            if ($variant -band 1) { $defines += '/DHAS_NORMAL=1' }
            if ($variant -band 2) { $defines += '/DHAS_UV=1' }
            $entries = if ($variantCount -eq 4) { @('VSMain', 'PSMain') } else { @('PSMain') }
            foreach ($entry in $entries) {
                $profile = if ($entry -eq 'VSMain') { 'vs_3_0' } elseif ($variantCount -eq 4 -or $shaderName -in @('AmbientOcclusion', 'AoBlur', 'SunProbe')) { 'ps_3_0' } else { 'ps_2_0' }
                $countSlots = $shaderName -eq 'LocalLight' -and $entry -eq 'PSMain'
                $listingPath = Join-Path $scratchPath 'shader.asm'
                $compilerArguments = @('/nologo', '/O3', '/T', $profile, '/E', $entry) + $defines +
                    @('/Fo', (Join-Path $scratchPath 'shader.bin'))
                if ($countSlots) { $compilerArguments += @('/Fc', $listingPath) }
                $compilerArguments += $shaderPath
                $compilerOutput = & $Compiler @compilerArguments 2>&1
                if ($LASTEXITCODE -ne 0) {
                    $compilerOutput | Write-Output
                    throw "$shaderName $entry $profile variant=$variant failed (exit $LASTEXITCODE)."
                }
                if ($countSlots) {
                    $slots = Select-String -LiteralPath $listingPath -Pattern 'approximately (\d+) instruction slots' | Select-Object -First 1
                    $localLightSlots += if ($slots) { $slots.Matches[0].Groups[1].Value } else { '?' }
                    if ($slots -and [int]$slots.Matches[0].Groups[1].Value -gt $localLightSlotLimit) {
                        throw "$shaderName $entry variant=$variant uses $($slots.Matches[0].Groups[1].Value) instruction slots (limit $localLightSlotLimit)."
                    }
                }
                $compiledCount++
            }
        }
    }
    Write-Host "$compiledCount shader programs compiled with $Compiler"
    Write-Host ("LocalLight PSMain instruction slots (variant 0-3): " + ($localLightSlots -join ' / '))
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
