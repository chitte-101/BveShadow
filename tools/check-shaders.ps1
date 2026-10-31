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
try {
    foreach ($shaderName in @('ShadowCaster', 'GlassCaster', 'ShadowReceiver', 'AoDepth', 'ShadowOverlay', 'ShadowComposite', 'AmbientOcclusion', 'AoBlur', 'SunProbe')) {
        $shaderPath = Join-Path $repoPath "src\BveShadow\Shaders\$shaderName.hlsl"
        $variantCount = if ($shaderName -in @('ShadowCaster', 'GlassCaster', 'ShadowReceiver', 'AoDepth')) { 4 } else { 1 }
        for ($variant = 0; $variant -lt $variantCount; $variant++) {
            $defines = @('/DBVESHADOW=1')
            if ($variant -band 1) { $defines += '/DHAS_NORMAL=1' }
            if ($variant -band 2) { $defines += '/DHAS_UV=1' }
            $entries = if ($variantCount -eq 4) { @('VSMain', 'PSMain') } else { @('PSMain') }
            foreach ($entry in $entries) {
                $profile = if ($entry -eq 'VSMain') { 'vs_3_0' } elseif ($variantCount -eq 4 -or $shaderName -in @('AmbientOcclusion', 'AoBlur', 'SunProbe')) { 'ps_3_0' } else { 'ps_2_0' }
                $compilerArguments = @('/nologo', '/O3', '/T', $profile, '/E', $entry) + $defines +
                    @('/Fo', (Join-Path $scratchPath 'shader.bin'), $shaderPath)
                $compilerOutput = & $Compiler @compilerArguments 2>&1
                if ($LASTEXITCODE -ne 0) {
                    $compilerOutput | Write-Output
                    throw "$shaderName $entry $profile variant=$variant failed (exit $LASTEXITCODE)."
                }
                $compiledCount++
            }
        }
    }
    Write-Host "$compiledCount shader programs compiled with $Compiler"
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
