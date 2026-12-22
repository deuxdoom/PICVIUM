#Requires -Version 7.0
# Reproducible optional X3F decoder; sources/tools/caches stay in the guarded dev environment.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Enter-DevEnvironment.ps1') -Quiet
if (-not $IsWindows -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') { return }
$sourceHash = '02275a04cf0d1477ab9fd7ee231ddea59e7b14497458da6e3ba957517d6655c7'
$compilerHash = '3a0ed1e8799a2f8ce2a6e6290a9ff22e6906f8227865911fb7ddedc3cc14cb0c'
$rawDirectory = Join-Path $PicviumDev.DevTempRoot 'raw-native-source'
$compilerDirectory = Join-Path $PicviumDev.DevTempRoot 'tools'
$output = Join-Path $PicviumDev.ProjectRoot 'artifacts/native/raw/win-x64'
$bridge = Join-Path $PicviumDev.ProjectRoot 'src/Picvium.Imaging.Native/RawBridge.cpp'
New-Item -ItemType Directory -Path $rawDirectory,$compilerDirectory,$output -Force | Out-Null
$manifest = Join-Path $output 'build.json'
$library = Join-Path $output 'Picvium.Raw.dll'
$sourceArchive = Join-Path $rawDirectory 'LibRaw-0.22.2.zip'
$bridgeHash = (Get-FileHash -LiteralPath $bridge).Hash
$buildKey = "$sourceHash|$compilerHash|$bridgeHash|X3F;CALLOC;512MiB;O2;ABI1"
if ((Test-Path -LiteralPath $manifest) -and (Test-Path -LiteralPath $library)) {
    $previous = Get-Content -Raw -LiteralPath $manifest | ConvertFrom-Json
    if ($previous.Key -eq $buildKey -and (Get-FileHash -LiteralPath $library).Hash -eq $previous.LibrarySha256) { return }
}
function Get-VerifiedArchive([string] $Uri, [string] $Path, [string] $Sha256) {
    if (-not (Test-Path -LiteralPath $Path)) { Invoke-WebRequest -Uri $Uri -OutFile $Path -TimeoutSec 60 }
    if ((Get-FileHash -LiteralPath $Path).Hash -ne $Sha256) { throw "Checksum mismatch: $Path" }
}
Get-VerifiedArchive 'https://codeload.github.com/LibRaw/LibRaw/zip/refs/tags/0.22.2' $sourceArchive $sourceHash
$source = Join-Path $rawDirectory 'LibRaw-0.22.2'
if (-not (Test-Path -LiteralPath $source)) { Expand-Archive -LiteralPath $sourceArchive -DestinationPath $rawDirectory }
# Never silently compile a changed extracted upstream tree. Preserve it and fail with the changed path.
$upstream = [IO.Compression.ZipFile]::OpenRead($sourceArchive)
try {
    foreach ($entry in $upstream.Entries) {
        if ($entry.Name -eq '') { continue }
        $path = Join-Path $rawDirectory $entry.FullName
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
# *_ph.cpp are placeholder processing implementations; do not link them alongside the real implementations.
$sources = @(Get-ChildItem -LiteralPath (Join-Path $source 'src') -Filter '*.cpp' -Recurse |
    Where-Object { $_.Name -notlike '*_ph.cpp' } | Sort-Object FullName | ForEach-Object FullName)
$log = Join-Path $output 'build.log'
& $zig c++ -target x86_64-windows-gnu -std=c++11 -O2 -shared -D_USE_MATH_DEFINES -DLIBRAW_WIN32_DLLDEFS -DLIBRAW_BUILDLIB -DUSE_X3FTOOLS -DLIBRAW_CALLOC_RAWSTORE -DLIBRAW_X3F_ALLOC_LIMIT_MB=512 -I $source @sources $bridge -lws2_32 -o $library 2>&1 | Out-File -LiteralPath $log -Encoding utf8
if ($LASTEXITCODE -ne 0) { Get-Content -LiteralPath $log -Tail 25; throw 'RAW native build failed' }
@{ Key=$buildKey; LibrarySha256=(Get-FileHash -LiteralPath $library).Hash; SourceSha256=$sourceHash; CompilerSha256=$compilerHash } |
    ConvertTo-Json | Set-Content -LiteralPath $manifest -Encoding utf8
Write-Host '[Picvium] RAW native ABI1 / LibRaw0.22.2 / X3F built (win-x64)'
