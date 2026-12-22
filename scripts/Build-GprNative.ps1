#Requires -Version 7.0
# Reproducible GoPro GPR worker (T1-FMT-C3c); sources/tools/caches stay in the guarded dev environment.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Enter-DevEnvironment.ps1') -Quiet
if (-not $IsWindows -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') { return }
$commit = '446c736a38fb14f51343605c0780d347dc602f89'
$sourceHash = '61ed13ab955c37cad0afd9b218281b241b00c541a945722f2e6979bded905658'
$compilerHash = '3a0ed1e8799a2f8ce2a6e6290a9ff22e6906f8227865911fb7ddedc3cc14cb0c'
$gprDirectory = Join-Path $PicviumDev.DevTempRoot 'gpr-native-source'
$compilerDirectory = Join-Path $PicviumDev.DevTempRoot 'tools'
$objectDirectory = Join-Path $PicviumDev.DevTempRoot 'gpr-native-build'
$output = Join-Path $PicviumDev.ProjectRoot 'artifacts/native/gpr/win-x64'
$worker = Join-Path $PicviumDev.ProjectRoot 'src/Picvium.Imaging.Native/GprWorker.cpp'
New-Item -ItemType Directory -Path $gprDirectory,$compilerDirectory,$output -Force | Out-Null
$manifest = Join-Path $output 'build.json'
$program = Join-Path $output 'Picvium.Gpr.exe'
$licenseDirectory = Join-Path $PicviumDev.ProjectRoot 'licenses/gpr'
foreach ($notice in 'README.txt','GoPro-LICENSE-MIT.txt','GoPro-LICENSE-APACHE.txt','Adobe-DNG-SDK-BSD-License.txt','Adobe-XMP-BSD-License.txt') {
    if (-not (Test-Path -LiteralPath (Join-Path $licenseDirectory $notice))) { throw "GPR worker notice is missing: $notice" }
}
$defines = @('-DGPR_READING=1','-DGPR_WRITING=0','-DGPR_JPEG_AVAILABLE=0','-DGPR_TIMING=0','-DXML_STATIC=1','-DNDEBUG')
$workerHash = (Get-FileHash -LiteralPath $worker).Hash
$buildKey = "$sourceHash|$compilerHash|$workerHash|$($defines -join ' ');O2;NoExpat;PVGR1;FilePrefixMapV1"
if ((Test-Path -LiteralPath $manifest) -and (Test-Path -LiteralPath $program)) {
    $previous = Get-Content -Raw -LiteralPath $manifest | ConvertFrom-Json
    if ($previous.Key -eq $buildKey -and (Get-FileHash -LiteralPath $program).Hash -eq $previous.ProgramSha256) { return }
}
function Get-VerifiedArchive([string] $Uri, [string] $Path, [string] $Sha256) {
    if (-not (Test-Path -LiteralPath $Path)) { Invoke-WebRequest -Uri $Uri -OutFile $Path -TimeoutSec 60 }
    if ((Get-FileHash -LiteralPath $Path).Hash -ne $Sha256) { throw "Checksum mismatch: $Path" }
}
$sourceArchive = Join-Path $gprDirectory "gpr-$commit.zip"
Get-VerifiedArchive "https://codeload.github.com/gopro/gpr/zip/$commit" $sourceArchive $sourceHash
$root = Join-Path $gprDirectory "gpr-$commit"
if (-not (Test-Path -LiteralPath $root)) { Expand-Archive -LiteralPath $sourceArchive -DestinationPath $gprDirectory }
# Never silently compile a changed extracted upstream tree. Preserve it and fail with the changed path.
$upstream = [IO.Compression.ZipFile]::OpenRead($sourceArchive)
try {
    foreach ($entry in $upstream.Entries) {
        if ($entry.Name -eq '' -or -not $entry.FullName.StartsWith("gpr-$commit/source/lib/")) { continue }
        $path = Join-Path $gprDirectory $entry.FullName
        $bytes = $entry.Open()
        try { $expected = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) } finally { $bytes.Dispose() }
        if (-not (Test-Path -LiteralPath $path) -or (Get-FileHash -LiteralPath $path).Hash -ne $expected) { throw "Changed upstream source: $path" }
    }
} finally { $upstream.Dispose() }
$compilerArchive = Join-Path $compilerDirectory 'zig-x86_64-windows-0.15.2.zip'
Get-VerifiedArchive 'https://ziglang.org/download/0.15.2/zig-x86_64-windows-0.15.2.zip' $compilerArchive $compilerHash
$zig = Join-Path $compilerDirectory 'zig-x86_64-windows-0.15.2/zig.exe'
if (-not (Test-Path -LiteralPath $zig)) { Expand-Archive -LiteralPath $compilerArchive -DestinationPath $compilerDirectory }
$env:ZIG_GLOBAL_CACHE_DIR = Join-Path $PicviumDev.DevTempRoot 'zig-global-cache'
$env:ZIG_LOCAL_CACHE_DIR = Join-Path $PicviumDev.DevTempRoot 'zig-local-cache'
$source = Join-Path $root 'source/lib'
$includes = @(foreach ($directory in 'common/public','common/private','vc5_common','vc5_decoder','gpr_sdk/public','gpr_sdk/private',
    'dng_sdk','xmp_core/public/include','xmp_core','expat_lib','md5_lib') { '-I'; Join-Path $source $directory })
# Expat headers only: the worker replaces the parser with fail-closed stubs. No encoder/JPEG/sample-app sources.
$units = @(foreach ($directory in 'common/private','vc5_common','vc5_decoder','md5_lib','dng_sdk','xmp_core','gpr_sdk/private') {
    Get-ChildItem -LiteralPath (Join-Path $source $directory) -File | Where-Object Extension -in '.c','.cpp' |
        Sort-Object Name | ForEach-Object { [pscustomobject]@{ Path = $_.FullName; Directory = $directory } }
}) + [pscustomobject]@{ Path = $worker; Directory = 'picvium' }
Assert-PicviumOwnedPath -Path $objectDirectory -Root $PicviumDev.DevTempRoot
if (Test-Path -LiteralPath $objectDirectory) { Remove-Item -LiteralPath $objectDirectory -Recurse -Force }
New-Item -ItemType Directory -Path $objectDirectory -Force | Out-Null
# vc5_common and vc5_decoder both have wavelet.c/syntax.c: object names keep the directory to avoid overwrites.
$pathMaps = @("-ffile-prefix-map=$root=gpr-$commit", "-ffile-prefix-map=$($PicviumDev.ProjectRoot)=Picvium")
$failed = @($units | ForEach-Object -ThrottleLimit ([Environment]::ProcessorCount) -Parallel {
    $unit = $_; $flags = $using:defines; $paths = $using:includes; $maps = $using:pathMaps
    $name = ($unit.Directory -replace '[\\/]', '_') + '_' + [IO.Path]::GetFileNameWithoutExtension($unit.Path)
    $log = Join-Path $using:objectDirectory "$name.log"
    $language = if ($unit.Path.EndsWith('.c')) { @('cc', '-std=c99') } else { @('c++', '-std=c++11') }
    & $using:zig $language[0] -target x86_64-windows-gnu -O2 $language[1] @flags @paths @maps -c $unit.Path `
        -o (Join-Path $using:objectDirectory "$name.obj") 2>&1 | Out-File -LiteralPath $log -Encoding utf8
    if ($LASTEXITCODE -ne 0) { $log }
})
if ($failed.Count) { $failed | ForEach-Object { Get-Content -LiteralPath $_ -Tail 15 }; throw 'GPR native compile failed' }
$objects = @(Get-ChildItem -LiteralPath $objectDirectory -Filter '*.obj' | Sort-Object Name | ForEach-Object FullName)
$log = Join-Path $output 'build.log'
& $zig c++ -target x86_64-windows-gnu -O2 @objects -o $program 2>&1 | Out-File -LiteralPath $log -Encoding utf8
if ($LASTEXITCODE -ne 0) { Get-Content -LiteralPath $log -Tail 25; throw 'GPR native link failed' }
Get-ChildItem -LiteralPath $output -Filter '*.pdb' | Remove-Item -Force
@{ Key=$buildKey; ProgramSha256=(Get-FileHash -LiteralPath $program).Hash; SourceSha256=$sourceHash; CompilerSha256=$compilerHash; Commit=$commit } |
    ConvertTo-Json | Set-Content -LiteralPath $manifest -Encoding utf8
Write-Host "[Picvium] GPR worker PVGR1 / GoPro GPR SDK $($commit.Substring(0, 12)) built (win-x64)"
