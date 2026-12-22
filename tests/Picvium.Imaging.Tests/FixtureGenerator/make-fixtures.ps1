# Regenerates tests/Picvium.Imaging.Tests/Fixtures (T1-FMT-B1). Dev-only, Windows.
# Usage: pwsh -NoProfile -File make-fixtures.ps1 [<output dir>]
# Fixtures come from encoders independent of ImageMagick: Pillow + hand-written bytes (make_fixtures.py)
# and the Windows HEIF Image Extension through WIC (HEIC). Same quadrant pattern as make_fixtures.py.
param([string]$OutDir = (Join-Path $PSScriptRoot '..\Fixtures'))
$ErrorActionPreference = 'Stop'
$OutDir = [IO.Path]::GetFullPath($OutDir)
New-Item -ItemType Directory -Force $OutDir | Out-Null

python (Join-Path $PSScriptRoot 'make_fixtures.py') $OutDir
if ($LASTEXITCODE -ne 0) { throw "make_fixtures.py failed ($LASTEXITCODE)" }
& (Join-Path $PSScriptRoot 'make-vector-emf.ps1') -Output (Join-Path $OutDir 'vector-gdi.emf')
& (Join-Path $PSScriptRoot 'make-vector-emf.ps1') -Output (Join-Path $OutDir 'vector-plus.emf') -Kind EmfPlusOnly
& (Join-Path $PSScriptRoot 'make-vector-emf.ps1') -Output (Join-Path $OutDir 'vector-dual.emf') -Kind EmfPlusDual
& (Join-Path $PSScriptRoot 'make-gpr-fixtures.ps1') -Output $OutDir

# HEIC through WIC (GUID_ContainerFormatHeif); needs the HEIF and HEVC extensions from the Microsoft Store.
Add-Type -AssemblyName PresentationCore, WindowsBase
$w = 64; $h = 48; $stride = $w * 4; $px = [byte[]]::new($stride * $h)
for ($y = 0; $y -lt $h; $y++) {
    for ($x = 0; $x -lt $w; $x++) {
        $c = if ($y -lt $h / 2) { if ($x -lt $w / 2) { 255, 0, 0 } else { 0, 255, 0 } } else { if ($x -lt $w / 2) { 0, 0, 255 } else { 255, 255, 255 } }
        $o = $y * $stride + $x * 4; $px[$o] = $c[2]; $px[$o + 1] = $c[1]; $px[$o + 2] = $c[0]; $px[$o + 3] = 255
    }
}
$source = [System.Windows.Media.Imaging.BitmapSource]::Create($w, $h, 96, 96, [System.Windows.Media.PixelFormats]::Bgra32, $null, $px, $stride)
$encoder = [System.Windows.Media.Imaging.BitmapEncoder]::Create([Guid]'E1E62521-6787-405B-A339-500715B5763F')
$encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($source))
$stream = [IO.File]::Create((Join-Path $OutDir 'wic.heic'))
try { $encoder.Save($stream) } finally { $stream.Dispose() }
# Same bytes under the HIF alias (the engine has no HIF name; detection is by signature).
Copy-Item (Join-Path $OutDir 'wic.heic') (Join-Path $OutDir 'wic.hif') -Force

# Provenance: tool versions and hashes, so a regenerated set can be compared.
$pillow = python -c "import PIL; print(PIL.__version__)"
$heif = (Get-AppxPackage -Name Microsoft.HEIFImageExtension).Version
$hevc = (Get-AppxPackage -Name Microsoft.HEVCVideoExtension).Version
$lines = @("# Generated $(Get-Date -Format 'yyyy-MM-dd HH:mm') by FixtureGenerator/make-fixtures.ps1",
    "# Pillow $pillow; Windows HEIF Image Extension $heif; HEVC Video Extension $hevc; $([Environment]::OSVersion.VersionString)")
$lines += Get-ChildItem $OutDir -File | Where-Object Name -ne 'manifest.txt' | Sort-Object Name | ForEach-Object {
    '{0}  {1,7}  {2}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Length, $_.Name
}
Set-Content (Join-Path $OutDir 'manifest.txt') $lines -Encoding utf8
Get-Content (Join-Path $OutDir 'manifest.txt')
