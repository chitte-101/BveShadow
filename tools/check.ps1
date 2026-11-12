[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [switch]$Render,
    [string]$Output,
    [string]$ShaderDirectory,
    [string]$ShaderCompiler
)

$ErrorActionPreference = 'Stop'
$repoPath = Split-Path -Parent $PSScriptRoot
if (-not $Output) { $Output = Join-Path $repoPath ('artifacts\checks-' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
$Output = [IO.Path]::GetFullPath($Output)
New-Item -ItemType Directory -Path $Output -Force | Out-Null

function Invoke-Dotnet([string[]]$Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments -join ' ') failed (exit $LASTEXITCODE)." }
}

Push-Location $repoPath
try {
    Invoke-Dotnet @('build', 'src\BveShadow\BveShadow.csproj', '-c', $Configuration)
    Invoke-Dotnet @('test', 'tests\BveShadow.Tests\BveShadow.Tests.csproj', '-c', $Configuration,
        '--logger', 'trx;LogFileName=core.trx', '--results-directory', $Output)
    & (Join-Path $PSScriptRoot 'check-shaders.ps1') -Compiler $ShaderCompiler
    # Architecture/source-root comparison builds may share obj/. Always compile the executable for this run.
    Invoke-Dotnet @('build', 'tools\RenderCheck\RenderCheck.csproj', '-c', $Configuration, '--no-incremental')
    # 路線の指定を BVE なしで確かめる道具です。本体と同じ Core のソースを net48・C# 7.3 でビルドします。
    Invoke-Dotnet @('build', 'tools\RouteProfileCheck\RouteProfileCheck.csproj', '-c', $Configuration)
    # 速さと見た目を測る道具です (docs/VALIDATION.md の「オフラインの計測」)。本体の内部に触るので、本体を変えたらビルドできるかを確かめます。
    Invoke-Dotnet @('build', 'tools\ShadowBench\ShadowBench.csproj', '-c', $Configuration)
    # Benchmark tool for users (BveShadowBenchmark.exe). It compiles ShadowBench, Core and Rendering, so it is built here too.
    Invoke-Dotnet @('build', 'tools\BveShadowBenchmark\BveShadowBenchmark.csproj', '-c', $Configuration)
    if ($Render) {
        $renderExe = Join-Path $PSScriptRoot "RenderCheck\bin\$Configuration\net48\BveShadow.RenderCheck.exe"
        $renderArguments = @('--output', (Join-Path $Output 'render'))
        if ($ShaderDirectory) { $renderArguments += @('--shader-dir', [IO.Path]::GetFullPath($ShaderDirectory)) }
        & $renderExe @renderArguments
        if ($LASTEXITCODE -ne 0) { throw "Hardware rendering checks failed (exit $LASTEXITCODE). See $Output\render\report.json" }
    }
    Write-Host "Checks passed. Results: $Output"
}
finally { Pop-Location }
