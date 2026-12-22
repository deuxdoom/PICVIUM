#Requires -Version 7.0
# T1-FMT-C3c fixtures: an independent 12-bit RGGB CFA DNG (devdocs/codec-audit/t1-fmt-c-probe/make_synthetic_dng.py; the
# GPR writer accepts only 12/14-bit white levels) encoded once as VC-5 GPR by the GoPro SDK writer, then the same GPR with
# IFD0 Orientation 1/2/6/8. Uses the verified source tree and compiler of scripts/Build-GprNative.ps1.
[CmdletBinding()]
param([string] $Output = (Join-Path $PSScriptRoot '../Fixtures'))
$ErrorActionPreference = 'Stop'
$repository = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
. (Join-Path $repository 'scripts/Enter-DevEnvironment.ps1') -Quiet
& (Join-Path $repository 'scripts/Build-GprNative.ps1')
$source = Join-Path $PicviumDev.DevTempRoot 'gpr-native-source/gpr-446c736a38fb14f51343605c0780d347dc602f89/source/lib'
$zig = Join-Path $PicviumDev.DevTempRoot 'tools/zig-x86_64-windows-0.15.2/zig.exe'
$build = Join-Path $PicviumDev.DevTempRoot 'gpr-fixture-build'
$env:ZIG_GLOBAL_CACHE_DIR = Join-Path $PicviumDev.DevTempRoot 'zig-global-cache'
$env:ZIG_LOCAL_CACHE_DIR = Join-Path $PicviumDev.DevTempRoot 'zig-local-cache'
if (Test-Path -LiteralPath $build) { Remove-Item -LiteralPath $build -Recurse -Force }
New-Item -ItemType Directory -Path $build -Force | Out-Null
$defines = @('-DGPR_READING=1','-DGPR_WRITING=1','-DGPR_JPEG_AVAILABLE=0','-DGPR_TIMING=0','-DXML_STATIC=1','-DNDEBUG')
$includes = @(foreach ($directory in 'common/public','common/private','vc5_common','vc5_decoder','vc5_encoder','gpr_sdk/public',
    'gpr_sdk/private','dng_sdk','xmp_core/public/include','xmp_core','expat_lib','md5_lib') { '-I'; Join-Path $source $directory })
$units = @(foreach ($directory in 'common/private','vc5_common','vc5_decoder','vc5_encoder','expat_lib','md5_lib','dng_sdk','xmp_core','gpr_sdk/private') {
    Get-ChildItem -LiteralPath (Join-Path $source $directory) -File | Where-Object Extension -in '.c','.cpp' |
        ForEach-Object { [pscustomobject]@{ Path = $_.FullName; Directory = $directory } }
}) + [pscustomobject]@{ Path = (Join-Path $PSScriptRoot 'make-gpr-fixture.cpp'); Directory = 'tool' }
$failed = @($units | ForEach-Object -ThrottleLimit ([Environment]::ProcessorCount) -Parallel {
    $unit = $_; $flags = $using:defines; $paths = $using:includes
    $name = ($unit.Directory -replace '[\\/]', '_') + '_' + [IO.Path]::GetFileNameWithoutExtension($unit.Path)
    $language = if ($unit.Path.EndsWith('.c')) { @('cc', '-std=c99') } else { @('c++', '-std=c++11') }
    & $using:zig $language[0] -target x86_64-windows-gnu -O2 $language[1] @flags @paths -c $unit.Path `
        -o (Join-Path $using:build "$name.obj") 2>&1 | Out-File -LiteralPath (Join-Path $using:build "$name.log") -Encoding utf8
    if ($LASTEXITCODE -ne 0) { $name }
})
if ($failed.Count) { throw "GPR fixture tool compile failed: $($failed -join ', ')" }
$tool = Join-Path $build 'make-gpr-fixture.exe'
& $zig c++ -target x86_64-windows-gnu -O2 @(Get-ChildItem -LiteralPath $build -Filter '*.obj' | ForEach-Object FullName) -o $tool
if ($LASTEXITCODE -ne 0) { throw 'GPR fixture tool link failed' }
$encoded = Join-Path $build 'hand-gpr.gpr'
$dng = Join-Path $build 'cfa12.dng'
$generator = Join-Path $repository 'devdocs/codec-audit/t1-fmt-c-probe/make_synthetic_dng.py'
& python -I -c "import importlib.util,sys; s=importlib.util.spec_from_file_location('g',sys.argv[1]); g=importlib.util.module_from_spec(s); s.loader.exec_module(g); from pathlib import Path; g.make(Path(sys.argv[2]),1,bits=12)" $generator $dng
if ($LASTEXITCODE -ne 0) { throw 'The 12-bit CFA DNG could not be generated' }
& $tool $dng $encoded
if ($LASTEXITCODE -ne 0) { throw "GPR fixture encoding failed ($LASTEXITCODE)" }
$bytes = [IO.File]::ReadAllBytes($encoded)
if ($bytes[0] -ne 0x49 -or $bytes[1] -ne 0x49) { throw 'The SDK did not write a little-endian GPR' }
$directory = [BitConverter]::ToUInt32($bytes, 4)
$entry = -1
for ($index = 0; $index -lt [BitConverter]::ToUInt16($bytes, $directory); $index++) {
    $position = $directory + 2 + 12 * $index
    if ([BitConverter]::ToUInt16($bytes, $position) -eq 274) { $entry = $position }
}
if ($entry -lt 0 -or [BitConverter]::ToUInt16($bytes, $entry + 2) -ne 3) { throw 'The GPR has no SHORT Orientation tag' }
foreach ($orientation in 1, 2, 6, 8) {
    $bytes[$entry + 8] = [byte]$orientation; $bytes[$entry + 9] = 0
    [IO.File]::WriteAllBytes((Join-Path $Output "hand-gpr-$orientation.gpr"), $bytes)
}
Write-Host "[Picvium] GPR fixtures written: $($bytes.Length) bytes each"
