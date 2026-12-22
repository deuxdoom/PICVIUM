#Requires -Version 7.0
# AI upscale engine (T5A-02, D-075/D-076): the official Real-ESRGAN-ncnn-vulkan v0.2.0 engine, the two Real-ESRGAN NCNN
# models and Microsoft's OpenMP runtime from the official Visual C++ Redistributable, all pinned by SHA-256 and copied
# unmodified. Nothing is executed: the redistributable's Burn bundle and MSI cabinets are unpacked with expand.exe.
# Downloads stay in the guarded dev temp; the verified files go to artifacts/native/realesrgan/win-x64.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Enter-DevEnvironment.ps1') -Quiet
if (-not $IsWindows -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') { return }
$output = Join-Path $PicviumDev.ProjectRoot 'artifacts/native/realesrgan/win-x64'
$licenseDirectory = Join-Path $PicviumDev.ProjectRoot 'licenses/realesrgan'
foreach ($notice in 'README.txt', 'Real-ESRGAN-ncnn-vulkan-LICENSE.txt', 'Real-ESRGAN-LICENSE.txt', 'ncnn-LICENSE.txt',
    'glslang-LICENSE.txt', 'libwebp-COPYING.txt', 'libwebp-PATENTS.txt', 'dirent-LICENSE.txt') {
    if (-not (Test-Path -LiteralPath (Join-Path $licenseDirectory $notice))) { throw "AI upscale notice is missing: $notice" }
}
$archives = @(
    @{
        Cache = 'realesrgan-download/engine/engine.zip'
        Uri = 'https://github.com/xinntao/Real-ESRGAN-ncnn-vulkan/releases/download/v0.2.0/realesrgan-ncnn-vulkan-v0.2.0-windows.zip'
        Sha256 = '1BBBDB12D470AF80B035C773682E144C6C2F6ECE9210832A289AF0A48CE3FA9A'
        Files = [ordered]@{
            'realesrgan-ncnn-vulkan-v0.2.0-windows/realesrgan-ncnn-vulkan.exe' = 'realesrgan-ncnn-vulkan.exe'
        }
    },
    @{
        Cache = 'realesrgan-download/models/models.zip'
        Uri = 'https://github.com/xinntao/Real-ESRGAN/releases/download/v0.2.5.0/realesrgan-ncnn-vulkan-20220424-windows.zip'
        Sha256 = 'ABC02804E17982A3BE33675E4D471E91EA374E65B70167ABC09E31ACB412802D'
        Files = [ordered]@{
            'models/realesrgan-x4plus.param' = 'models/realesrgan-x4plus.param'
            'models/realesrgan-x4plus.bin' = 'models/realesrgan-x4plus.bin'
            'models/realesrgan-x4plus-anime.param' = 'models/realesrgan-x4plus-anime.param'
            'models/realesrgan-x4plus-anime.bin' = 'models/realesrgan-x4plus-anime.bin'
        }
    }
)
# The same hashes as ImageUpscaler's build/dependencies.json (independently recorded upstream files).
$expected = [ordered]@{
    'realesrgan-ncnn-vulkan.exe' = '07E49F7CBB4EDE01AE4DD4C399D3A7E5846E3D2085C3128EFF881E55CB7B1A0C'
    'models/realesrgan-x4plus.param' = '35330ECECCEA33B6C397A72548E788D5D53BECEE4734C50B7FADA36E89F10A86'
    'models/realesrgan-x4plus.bin' = '713EE713B0353AFAA27976F0563A64A5043BD70B9BD8936C2E26E25EBCDBCDDF'
    'models/realesrgan-x4plus-anime.param' = '2B8FB6E0AE4D2D85704CA08C119A2F5EA40ADD4F2ECD512EB7F4CD44B6127ED4'
    'models/realesrgan-x4plus-anime.bin' = 'FE01C269CFD10CDEF8E018AB66EBE750CF79C7AF4D1F9C16C737E1295229BACC'
    'vcomp140.dll' = '95D4CE4A6802D1E18B5E0E1722CC30EA72CA7E033F83828F05C0B7B993FE7CBF'
}
# aka.ms always serves the latest redistributable: a new release fails this pin until it is reviewed and updated.
$redist = @{
    Cache = 'vcredist-download/package/vc_redist.x64.exe'
    Uri = 'https://aka.ms/vc14/vc_redist.x64.exe'
    Sha256 = '843068991DAAA1F73AD9F6239BCE4D0F6A07A51F18C37EA2A867E9BECA71295C'
    Version = '14.51.36247.0'
}

function Test-Output {
    foreach ($file in $expected.Keys) {
        $path = Join-Path $output $file
        if (-not (Test-Path -LiteralPath $path) -or (Get-FileHash -LiteralPath $path).Hash -ne $expected[$file]) { return $false }
    }
    return $true
}
if (Test-Output) { return }

function Get-VerifiedDownload([hashtable] $Item) {
    $path = Join-Path $PicviumDev.DevTempRoot $Item.Cache
    New-Item -ItemType Directory -Path (Split-Path $path) -Force | Out-Null
    if (-not (Test-Path -LiteralPath $path)) { Invoke-WebRequest -Uri $Item.Uri -OutFile $path -TimeoutSec 300 }
    if ((Get-FileHash -LiteralPath $path).Hash -ne $Item.Sha256) { throw "Checksum mismatch (update the pin only after review): $path" }
    return $path
}
function Save-Verified([byte[]] $Bytes, [string] $Name) {
    $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($Bytes))
    if ($hash -ne $expected[$Name]) { throw "Unexpected $Name ($hash)" }
    $path = Join-Path $output $Name
    New-Item -ItemType Directory -Path (Split-Path $path) -Force | Out-Null
    [IO.File]::WriteAllBytes($path, $Bytes)
}

New-Item -ItemType Directory -Path $output -Force | Out-Null
foreach ($archive in $archives) {
    $zip = [IO.Compression.ZipFile]::OpenRead((Get-VerifiedDownload $archive))
    try {
        foreach ($entry in $archive.Files.Keys) {
            $stream = $zip.GetEntry($entry).Open()
            $buffer = [IO.MemoryStream]::new()
            try { $stream.CopyTo($buffer) } finally { $stream.Dispose() }
            Save-Verified $buffer.ToArray() $archive.Files[$entry]
        }
    } finally { $zip.Dispose() }
}

# vcomp140.dll: Burn bundle -> attached cabinet (after the bootstrapper's original signature) -> MSI cabinets -> file.
$bundle = Get-VerifiedDownload $redist
$signature = Get-AuthenticodeSignature -LiteralPath $bundle
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '^CN=Microsoft Corporation,') { throw "Unexpected signature: $bundle" }
if ((Get-Item -LiteralPath $bundle).VersionInfo.ProductVersion -ne $redist.Version) { throw "Unexpected redistributable version: $bundle" }
$bytes = [IO.File]::ReadAllBytes($bundle)
$pe = [BitConverter]::ToInt32($bytes, 0x3c)
$sectionCount = [BitConverter]::ToUInt16($bytes, $pe + 6)
$sectionTable = $pe + 24 + [BitConverter]::ToUInt16($bytes, $pe + 20)
$burn = $null
for ($i = 0; $i -lt $sectionCount; $i++) {
    $entry = $sectionTable + $i * 40
    if ([Text.Encoding]::ASCII.GetString($bytes, $entry, 8).TrimEnd([char]0) -eq '.wixburn') { $burn = [BitConverter]::ToInt32($bytes, $entry + 20) }
}
if ($null -eq $burn -or [BitConverter]::ToUInt32($bytes, $burn) -ne 0x00F14300) { throw "Not a Burn bundle: $bundle" }
$signatureEnd = [BitConverter]::ToInt32($bytes, $burn + 32) + [BitConverter]::ToInt32($bytes, $burn + 36)
if ([BitConverter]::ToInt32($bytes, $burn + 44) -lt 2) { throw "No attached container: $bundle" }
$attachedSize = [BitConverter]::ToInt32($bytes, $burn + 52)
if ([Text.Encoding]::ASCII.GetString($bytes, $signatureEnd, 4) -ne 'MSCF' -or [BitConverter]::ToInt32($bytes, $signatureEnd + 8) -ne $attachedSize) {
    throw "Unexpected attached container layout: $bundle"
}
$work = Join-Path $PicviumDev.DevTempRoot 'vcredist-extract'
Assert-PicviumOwnedPath -Path $work -Root $PicviumDev.DevTempRoot
if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
$payloads = New-Item -ItemType Directory -Path (Join-Path $work 'payloads') -Force
$attached = Join-Path $work 'attached.cab'
[IO.File]::WriteAllBytes($attached, $bytes[$signatureEnd..($signatureEnd + $attachedSize - 1)])
& expand.exe -F:* $attached $payloads.FullName | Out-Null
if ($LASTEXITCODE -ne 0) { throw "expand.exe failed ($LASTEXITCODE)" }
$runtime = $null
foreach ($cabinet in Get-ChildItem -LiteralPath $payloads.FullName -File) {
    $head = [byte[]]::new(4)
    $stream = [IO.File]::OpenRead($cabinet.FullName)
    try { [void]$stream.Read($head, 0, 4) } finally { $stream.Dispose() }
    if ([Text.Encoding]::ASCII.GetString($head) -ne 'MSCF') { continue }
    $files = New-Item -ItemType Directory -Path (Join-Path $work $cabinet.Name) -Force
    & expand.exe -F:* $cabinet.FullName $files.FullName | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "expand.exe failed ($LASTEXITCODE)" }
    $runtime = Get-ChildItem -LiteralPath $files.FullName -File | Where-Object {
        $_.Name -like '*_amd64' -and $_.VersionInfo.OriginalFilename -eq 'VCOMP140.DLL' } | Select-Object -First 1
    if ($runtime) { break }
}
if (-not $runtime) { throw "vcomp140.dll (x64) was not found in $bundle" }
$runtimeSignature = Get-AuthenticodeSignature -LiteralPath $runtime.FullName
if ($runtimeSignature.Status -ne 'Valid' -or $runtimeSignature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') { throw "Unexpected signature: $($runtime.FullName)" }
if ($runtime.VersionInfo.FileVersion -ne $redist.Version) { throw "Unexpected vcomp140.dll version $($runtime.VersionInfo.FileVersion)" }
Save-Verified ([IO.File]::ReadAllBytes($runtime.FullName)) 'vcomp140.dll'
Remove-Item -LiteralPath $work -Recurse -Force
if (-not (Test-Output)) { throw "The AI upscale engine files did not verify: $output" }
