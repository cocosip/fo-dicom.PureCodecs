param(
    [Parameter(Mandatory)][string]$LibJpegTurbo,
    [Parameter(Mandatory)][string]$CharLS,
    [Parameter(Mandatory)][string]$OpenJPEG,
    [Parameter(Mandatory)][string]$OpenJPH
)

$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot '../../artifacts/benchmarks-native'
$jpeg = (Resolve-Path -LiteralPath $LibJpegTurbo).Path
cmake -S $jpeg -B "$out/jpeg" -G Ninja -DCMAKE_BUILD_TYPE=Release -DENABLE_SHARED=OFF -DENABLE_STATIC=ON -DWITH_TOOLS=OFF -DWITH_TESTS=OFF -DREQUIRE_SIMD=ON -DWITH_CRT_DLL=ON
if ($LASTEXITCODE -ne 0) { throw 'libjpeg-turbo configuration failed' }
cmake --build "$out/jpeg" --target turbojpeg-static
if ($LASTEXITCODE -ne 0) { throw 'libjpeg-turbo build failed' }

$options = @(
    "-DJPEG_SOURCE=$jpeg"
    "-DCHARLS_SOURCE=$(Resolve-Path -LiteralPath $CharLS)"
    "-DOPENJPEG_SOURCE=$(Resolve-Path -LiteralPath $OpenJPEG)"
    "-DOPENJPH_SOURCE=$(Resolve-Path -LiteralPath $OpenJPH)"
)

cmake -S $PSScriptRoot -B $out -G Ninja -DCMAKE_BUILD_TYPE=Release @options
if ($LASTEXITCODE -ne 0) { throw 'Native benchmark configuration failed' }
cmake --build $out --target native-bench
if ($LASTEXITCODE -ne 0) { throw 'Native benchmark build failed' }
