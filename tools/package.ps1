[CmdletBinding()]
param([string]$OutputDirectory = '')

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
if (!$OutputDirectory) { $OutputDirectory = Join-Path $projectRoot 'dist' }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
$projectPath = Join-Path $projectRoot 'src\BveShadow\BveShadow.csproj'
[xml]$project = Get-Content -LiteralPath $projectPath -Raw -Encoding UTF8
$version = [string]$project.Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+(?:-[a-zA-Z0-9.-]+)?$') { throw 'Invalid package version.' }
$runtimeZip = Join-Path $OutputDirectory "BveShadow-$version.zip"
$sourceZip = Join-Path $OutputDirectory "BveShadow-$version-src.zip"
if ((Test-Path -LiteralPath $runtimeZip) -or (Test-Path -LiteralPath $sourceZip)) {
    throw 'The package already exists. Choose an empty output directory to preserve prior builds.'
}
$workingChanges = & git -C $projectRoot status --porcelain --untracked-files=normal
if ($LASTEXITCODE -ne 0 -or $workingChanges) { throw 'Commit all source changes before creating the source package.' }
$committedVersion = & git -C $projectRoot show HEAD:src/BveShadow/BveShadow.csproj
if ($LASTEXITCODE -ne 0 -or ($committedVersion -join "`n") -notmatch ([regex]::Escape("<Version>$version</Version>"))) {
    throw 'Committed version differs from the built version.'
}

& dotnet build $projectPath -c Release
if ($LASTEXITCODE -ne 0) { throw 'Plugin build failed.' }
# BveShadowBenchmark.exe (measures BveShadow's cost per quality level without BVE). It uses the SlimDX Runtime that BVE installs,
# so no third-party DLL is shipped with it.
$benchmarkProject = Join-Path $projectRoot 'tools\BveShadowBenchmark\BveShadowBenchmark.csproj'
& dotnet build $benchmarkProject -c Release
if ($LASTEXITCODE -ne 0) { throw 'Benchmark tool build failed.' }

$staging = Join-Path $OutputDirectory ('staging-' + [guid]::NewGuid().ToString('N'))
$runtime = Join-Path $staging 'runtime\BveShadow'
New-Item -ItemType Directory -Path $runtime -Force | Out-Null
$files = @('BveShadow.ini', 'BveShadow.rules.txt', 'LICENSE', 'README.md')
foreach ($file in $files) {
    Copy-Item -LiteralPath (Join-Path $projectRoot $file) -Destination $runtime
}
Copy-Item -LiteralPath (Join-Path $projectRoot 'src\BveShadow\bin\Release\BveShadow.dll') -Destination $runtime
Copy-Item -LiteralPath (Join-Path $projectRoot 'docs') -Destination $runtime -Recurse
# docs\dev-notes are the developer's working notes. They stay in the source zip and the repository, not in the runtime package.
Remove-Item -LiteralPath (Join-Path $runtime 'docs\dev-notes') -Recurse -Force -ErrorAction SilentlyContinue
$benchmarkOut = Join-Path $runtime 'tools\BveShadowBenchmark'
New-Item -ItemType Directory -Path $benchmarkOut -Force | Out-Null
foreach ($file in @('BveShadowBenchmark.exe', 'BveShadowBenchmark.exe.config')) {
    Copy-Item -LiteralPath (Join-Path $projectRoot "tools\BveShadowBenchmark\bin\Release\$file") -Destination $benchmarkOut
}
$unexpected = Get-ChildItem -LiteralPath $benchmarkOut -Filter '*.dll' -File
if ($unexpected) { throw 'The benchmark tool folder must not contain third-party DLLs.' }
# Route profile samples go under samples\ so that BveShadow does not load them until the user copies one into BveShadow.Routes\.
# samples\NightAlphaTest is a private test scenario (it points to a vehicle on the developer's PC) and is not packaged.
$sampleRoutes = Join-Path $runtime 'samples\BveShadow.Routes'
New-Item -ItemType Directory -Path $sampleRoutes -Force | Out-Null
Get-ChildItem -LiteralPath (Join-Path $projectRoot 'samples\BveShadow.Routes') -Filter '*.txt' -File | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination $sampleRoutes
}
# Vehicle light presets (docs/vehicle-syntax.md) are built into BveShadow.dll, so no active BveShadow.Vehicles\Presets\ is shipped.
# Copies go to samples\BveShadow.Vehicles\Presets\ for reading; a same-named copy placed in <ext>\BveShadow.Vehicles\Presets\
# overrides the built-in one, and an empty file with that name switches it off.
# The per-vehicle samples go under samples\ like the route samples; users copy one into BveShadow.Vehicles\ to use it.
$presets = Join-Path $runtime 'samples\BveShadow.Vehicles\Presets'
New-Item -ItemType Directory -Path $presets -Force | Out-Null
Get-ChildItem -LiteralPath (Join-Path $projectRoot 'samples\BveShadow.Vehicles\Presets') -Filter '*.txt' -File | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination $presets
}
$sampleVehicles = Join-Path $runtime 'samples\BveShadow.Vehicles'
New-Item -ItemType Directory -Path $sampleVehicles -Force | Out-Null
Get-ChildItem -LiteralPath (Join-Path $projectRoot 'samples\BveShadow.Vehicles') -Filter '*.txt' -File | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination $sampleVehicles
}
$manifest = Get-ChildItem -LiteralPath $runtime -File -Recurse | Sort-Object FullName | ForEach-Object {
    $relative = $_.FullName.Substring($runtime.Length + 1).Replace('\', '/')
    '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $relative
}
[IO.File]::WriteAllLines((Join-Path $runtime 'SHA256SUMS.txt'), $manifest, [Text.UTF8Encoding]::new($false))
Compress-Archive -LiteralPath $runtime -DestinationPath $runtimeZip -CompressionLevel Optimal

# install.ps1 / restore.ps1 and their Japanese how-to go next to the zip (not into it). They install into BveEx 2.0 with a backup.
foreach ($file in Get-ChildItem -LiteralPath (Join-Path $projectRoot 'tools\install') -File | Where-Object { $_.Name -ne 'test-install.ps1' }) {
    Copy-Item -LiteralPath $file.FullName -Destination $OutputDirectory
}

# git archive packages the committed source, so untracked files and credentials cannot enter the archive.
& git -C $projectRoot archive --format=zip --prefix=BveShadow/ "--output=$sourceZip" HEAD
if ($LASTEXITCODE -ne 0) { throw 'Source package creation failed.' }
Get-FileHash -LiteralPath $runtimeZip, $sourceZip -Algorithm SHA256 | Select-Object Path, Hash
