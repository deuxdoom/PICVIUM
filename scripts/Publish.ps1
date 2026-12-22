#Requires -Version 7.0
<#
.SYNOPSIS
    Local test build (user instructions 2026-10-13/14): the single-file executable with the managed assemblies,
    lib/ (native libraries; LGPL Magick.Native and Picvium.Raw stay separate, replaceable files), lang/, fonts/,
    licenses/ (license documents only), themes/. No pdb files. Lightweight user package (D-097): no sources/ folder
    or third-party source archives; the third-party license documents are maintained in the GitHub repository's
    licenses/ directory, which the About window links to.
.DESCRIPTION
    win-x64 (default) updates dist/PICVIUM/ without task/timestamp subfolders; settings.* beside the executable,
    custom files and legacy portable.flag/data/ are kept. -Zip also writes dist/PICVIUM_v<version>_Portable.zip
    from the package alone (without settings, data/ or portable.flag) and prints its SHA-256. Other RIDs are package audits only
    (T1-FMT-D3b): they go to <dev temp>/publish-<rid>, never dist/, and are not run on their operating system.
    Windows-only parts (Picvium.Raw, Picvium.Gpr, PDFium and their notices) must not appear in them.
    Windows uses selective ReadyToRun for startup; -Compact keeps all managed IL for the smallest package.
    fonts/*.otf.br are verified lossless copies, expanded in memory by the UI only for the selected language.
    Not a verified public release.
#>
[CmdletBinding()]
param([ValidateSet('win-x64', 'linux-x64', 'linux-arm64', 'osx-x64', 'osx-arm64')] [string] $Runtime = 'win-x64',
    [switch] $Zip, [switch] $Compact)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Enter-DevEnvironment.ps1') -Quiet
$windows = $Runtime -eq 'win-x64'
if ($Zip -and -not $windows) { throw 'The release ZIP is built for win-x64 only.' }
if ($windows) {
    & (Join-Path $PSScriptRoot 'Build-RawNative.ps1')
    & (Join-Path $PSScriptRoot 'Build-GprNative.ps1')
    & (Join-Path $PSScriptRoot 'Get-RealEsrgan.ps1')
}
$root = $PicviumDev.ProjectRoot
$staging = Join-Path $PicviumDev.DevTempRoot "publish-staging-$Runtime"
$distribution = Join-Path $root 'dist'
$target = if ($windows) { Join-Path $distribution 'PICVIUM' } else { Join-Path $PicviumDev.DevTempRoot "publish-$Runtime" }
Assert-PicviumOwnedPath -Path $staging -Root $PicviumDev.DevTempRoot
Assert-PicviumOwnedPath -Path $target -Root $(if ($windows) { $root } else { $PicviumDev.DevTempRoot })
if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
$readyToRun = $windows -and -not $Compact
& dotnet publish (Join-Path $root 'src/Picvium.App/Picvium.App.csproj') -c Release -r $Runtime --self-contained false `
    -p:PublishSingleFile=true "-p:PublishReadyToRun=$readyToRun" -p:DebugType=None -p:DebugSymbols=false -m:1 -o $staging
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

# Everything left beside the single-file executable is a native library: move it to lib/.
$executable = if ($windows) { 'Picvium.exe' } else { 'Picvium' }
$lib = New-Item -ItemType Directory -Path (Join-Path $staging 'lib') -Force
Get-ChildItem -LiteralPath $staging -File | Where-Object { $_.Name -ne $executable -and $_.Extension -in '.dll', '.so', '.dylib' } |
    Move-Item -Destination $lib.FullName
Get-ChildItem -LiteralPath $staging -Recurse -File -Filter '*.pdb' | Remove-Item -Force
$notices = New-Item -ItemType Directory -Path (Join-Path $staging 'licenses') -Force
Copy-Item -LiteralPath (Join-Path $root 'License.md'), (Join-Path $root 'THIRD_PARTY_NOTICES.md') -Destination $notices.FullName
# Lossless font packing: the loader expands only the chosen language in memory; no disk extraction or glyph subsetting.
$fontBytes = 0L; $packedFontBytes = 0L
$fontCache = Join-Path $PicviumDev.DevTempRoot 'packed-fonts-v1'
Assert-PicviumOwnedPath -Path $fontCache -Root $PicviumDev.DevTempRoot
New-Item -ItemType Directory -Path $fontCache -Force | Out-Null
foreach ($font in Get-ChildItem -LiteralPath (Join-Path $staging 'fonts') -Filter '*.otf' -File) {
    $fontBytes += $font.Length
    $packedPath = $font.FullName + '.br'
    $fontHash = (Get-FileHash -LiteralPath $font.FullName -Algorithm SHA256).Hash
    $cachedFont = Join-Path $fontCache "$fontHash.br"
    if (Test-Path -LiteralPath $cachedFont) { Copy-Item -LiteralPath $cachedFont -Destination $packedPath }
    else {
        $input = [IO.File]::OpenRead($font.FullName)
        $output = [IO.File]::Create($packedPath)
        $packer = [IO.Compression.BrotliStream]::new($output, [IO.Compression.CompressionLevel]::SmallestSize, $true)
        try { $input.CopyTo($packer) } finally { $packer.Dispose(); $output.Dispose(); $input.Dispose() }
    }
    # Check the exact original bytes before dropping the staging copy. Source fonts remain untouched.
    $packed = [IO.File]::OpenRead($packedPath)
    $unpacker = [IO.Compression.BrotliStream]::new($packed, [IO.Compression.CompressionMode]::Decompress)
    try { $roundTrip = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($unpacker)) }
    finally { $unpacker.Dispose(); $packed.Dispose() }
    if ($roundTrip -ne $fontHash) { throw "Font round-trip mismatch: $($font.Name)" }
    if (-not (Test-Path -LiteralPath $cachedFont)) { Copy-Item -LiteralPath $packedPath -Destination $cachedFont }
    $packedFontBytes += (Get-Item -LiteralPath $packedPath).Length
    Remove-Item -LiteralPath $font.FullName
}
Write-Host "[Picvium] Lossless UI fonts: $fontBytes -> $packedFontBytes bytes"
if ($windows) {
    # Private .NET 10 runtime (D-099): the newest installed 10.0 patch beside the SDK, Microsoft-signed, so users need no install.
    $dotnetRoot = Split-Path -Parent (Get-Command dotnet).Source
    $latest = { param($folder) Get-ChildItem -LiteralPath (Join-Path $dotnetRoot $folder) -Directory |
        Where-Object Name -match '^10\.0\.\d+$' | Sort-Object { [version]$_.Name } | Select-Object -Last 1 }
    $framework = & $latest 'shared/Microsoft.NETCore.App'
    $fxr = & $latest 'host/fxr'
    if (-not $framework -or -not $fxr) { throw ".NET 10 runtime not found in $dotnetRoot" }
    foreach ($binary in (Join-Path $framework.FullName 'coreclr.dll'), (Join-Path $fxr.FullName 'hostfxr.dll')) {
        $signature = Get-AuthenticodeSignature -LiteralPath $binary
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') { throw "Unsigned .NET runtime file: $binary" }
    }
    $privateRuntime = Join-Path $lib.FullName 'dotnet'
    Copy-Item -LiteralPath $framework.FullName -Recurse `
        -Destination (New-Item -ItemType Directory -Path (Join-Path $privateRuntime 'shared/Microsoft.NETCore.App') -Force).FullName
    Copy-Item -LiteralPath $fxr.FullName -Recurse -Destination (New-Item -ItemType Directory -Path (Join-Path $privateRuntime 'host/fxr') -Force).FullName
    $runtimeNotices = New-Item -ItemType Directory -Path (Join-Path $notices.FullName 'dotnet') -Force
    Copy-Item -LiteralPath (Join-Path $dotnetRoot 'LICENSE.txt'), (Join-Path $dotnetRoot 'ThirdPartyNotices.txt') -Destination $runtimeNotices.FullName
    Write-Host "[Picvium] Private .NET runtime $($framework.Name) (hostfxr $($fxr.Name)) in lib/dotnet"
}

# Package ownership and per-file integrity for the Windows updater (T-UPD-02).
# User settings/custom themes never enter staging and therefore never enter this manifest.
if ($windows) {
    $packageVersion = (Get-Item -LiteralPath (Join-Path $staging $executable)).VersionInfo.ProductVersion.Split('+')[0]
    $packageFiles = @(Get-ChildItem -LiteralPath $staging -Recurse -File | Sort-Object FullName | ForEach-Object {
        [ordered]@{ path = [IO.Path]::GetRelativePath($staging, $_.FullName).Replace('\', '/'); size = $_.Length;
            sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
    })
    $manifest = [ordered]@{ schemaVersion = 1; version = $packageVersion; files = $packageFiles }
    [IO.File]::WriteAllText((Join-Path $lib.FullName 'update-manifest.json'), ($manifest | ConvertTo-Json -Depth 8))
}

$unexpected = @(Get-ChildItem -LiteralPath $staging -File | Where-Object { $_.Name -ne $executable })
if ($unexpected.Count) { throw "Unexpected files beside ${executable}: $($unexpected.Name -join ', ')" }
# Lightweight user package (D-097): source folders and source archives are never shipped.
$sourceItems = @(Get-ChildItem -LiteralPath $staging -Recurse -Force | Where-Object {
    ($_.PSIsContainer -and $_.Name -eq 'sources') -or (-not $_.PSIsContainer -and $_.Name -match '(?i)-source\.(zip|tar|tgz|7z)$') })
if ($sourceItems.Count) { throw "Source material in the $Runtime package: $($sourceItems.Name -join ', ')" }
$architecture = if ($Runtime.EndsWith('arm64')) { 'arm64' } else { 'x64' }
$native = switch -Wildcard ($Runtime) { 'win-*' { '.dll' } 'linux-*' { '.so' } 'osx-*' { '.dylib' } }
$required = @($executable, 'lang/Korean.lang', 'fonts', 'themes/README.txt', 'themes/default.theme',
    'licenses/License.md', 'licenses/THIRD_PARTY_NOTICES.md')
if ($windows) {
    $required += 'lib/Magick.Native-Q16-x64.dll', 'lib/libSkiaSharp.dll', 'lib/libHarfBuzzSharp.dll', 'lib/av_libglesv2.dll', 'lib/pdfium.dll',
        'lib/Picvium.Raw.dll', 'lib/Picvium.Gpr.exe', 'licenses/pdfium/pdfium.txt', 'licenses/raw/LGPL-2.1.txt', 'licenses/gpr/README.txt',
        'licenses/zig-runtime/Zig-LICENSE.txt', 'lib/dotnet/host/fxr', 'lib/dotnet/shared/Microsoft.NETCore.App',
        'licenses/dotnet/LICENSE.txt', 'licenses/dotnet/ThirdPartyNotices.txt',
        'lib/realesrgan/realesrgan-ncnn-vulkan.exe', 'lib/realesrgan/vcomp140.dll', 'lib/realesrgan/models/realesrgan-x4plus.bin',
        'lib/realesrgan/models/realesrgan-x4plus-anime.bin', 'licenses/realesrgan/README.txt'
} else {
    $required += "lib/libSkiaSharp$native", "lib/libHarfBuzzSharp$native", "lib/Magick.Native-Q16-$architecture.dll$native"
    if ($Runtime -like 'osx-*') { $required += 'lib/libAvaloniaNative.dylib' }
    # Windows-only parts must not ride along with another platform's package.
    $foreign = @(Get-ChildItem -LiteralPath $staging -Recurse -File | Where-Object {
        $_.Extension -in '.exe', '.dll' -or $_.FullName -match '[\\/]licenses[\\/](raw|gpr|pdfium|zig-runtime|realesrgan)[\\/]' })
    if ($foreign.Count) { throw "Windows-only files in the $Runtime package: $($foreign.Name -join ', ')" }
}
foreach ($item in $required) {
    if (-not (Test-Path -LiteralPath (Join-Path $staging $item))) { throw "Missing from the $Runtime build: $item" }
}

# Native __FILE__ strings and embedded managed assets can escape source-level path checks. Fail before replacing dist.
$privatePath = '(?i)(F:[/\\](?:temp[/\\])?Picvium(?:[/\\]|$)|C:[/\\]Users[/\\][^/\\\x00-\x1f]+[/\\])'
foreach ($file in Get-ChildItem -LiteralPath $staging -Recurse -File | Where-Object Extension -in '.exe','.dll','.so','.dylib') {
    $bytes = [IO.File]::ReadAllBytes($file.FullName)
    if ([Text.Encoding]::ASCII.GetString($bytes) -match $privatePath -or [Text.Encoding]::Unicode.GetString($bytes) -match $privatePath) {
        throw "Developer path in runtime binary: $($file.Name)"
    }
}
foreach ($file in Get-ChildItem -LiteralPath $staging -Recurse -File | Where-Object Extension -in '.json','.ini','.lang','.txt','.md') {
    if ([IO.File]::ReadAllText($file.FullName) -match $privatePath) { throw "Developer path in distributed text: $($file.Name)" }
}

New-Item -ItemType Directory -Path $target -Force | Out-Null
if ($windows) {
    # Never delete whole package directories: they can contain custom themes, presets or images.
    # Only unchanged files from the preceding local package that are absent now may be removed.
    $previousManifest = Join-Path $target 'lib/update-manifest.json'
    if (Test-Path -LiteralPath $previousManifest) {
        $previous = Get-Content -LiteralPath $previousManifest -Raw | ConvertFrom-Json
        $currentNames = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($file in $packageFiles) { [void]$currentNames.Add($file.path) }
        foreach ($file in $previous.files) {
            if ($currentNames.Contains($file.path)) { continue }
            $oldPath = Join-Path $target $file.path
            Assert-PicviumOwnedPath -Path $oldPath -Root $target
            if ((Test-Path -LiteralPath $oldPath -PathType Leaf) -and
                (Get-Item -LiteralPath $oldPath).Length -eq $file.size -and
                (Get-FileHash -LiteralPath $oldPath -Algorithm SHA256).Hash -eq $file.sha256) {
                Remove-Item -LiteralPath $oldPath -Force
            }
        }
    }
    foreach ($file in Get-ChildItem -LiteralPath $staging -Recurse -File) {
        Assert-PicviumOwnedPath -Path (Join-Path $target ([IO.Path]::GetRelativePath($staging, $file.FullName))) -Root $target
    }
} else {
    $replace = @(Get-ChildItem -LiteralPath $target)
    foreach ($item in $replace) { Assert-PicviumOwnedPath -Path $item.FullName -Root $target }
    foreach ($item in $replace) { Remove-Item -LiteralPath $item.FullName -Recurse -Force }
}
Copy-Item -Path (Join-Path $staging '*') -Destination $target -Recurse -Force
if ($Zip) {
    # Only staging enters the ZIP; local settings.*, legacy portable.flag and data/ stay out.
    $version = (Get-Item -LiteralPath (Join-Path $staging $executable)).VersionInfo.ProductVersion.Split('+')[0]
    $archive = Join-Path $distribution "PICVIUM_v$($version.Replace('.', ''))_Portable.zip"
    Assert-PicviumOwnedPath -Path $archive -Root $distribution
    if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive -Force }
    [IO.Compression.ZipFile]::CreateFromDirectory($staging, $archive, [IO.Compression.CompressionLevel]::Optimal, $false)
    Write-Host "[Picvium] $([IO.Path]::GetFileName($archive)) SHA-256 $((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash)"
}
if (-not $windows) {
    Write-Host "[Picvium] $Runtime package audit only (not run on that OS): $target"
    Write-Host '[Picvium] Built on Windows: the executable bit is not set; run chmod +x Picvium on the target system.'
}
Get-ChildItem -LiteralPath $target | Format-Table Name, Length -AutoSize
