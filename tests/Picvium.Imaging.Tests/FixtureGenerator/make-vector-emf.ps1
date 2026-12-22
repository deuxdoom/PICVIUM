# Independent Windows GDI+ EMF fixture. Drawing into a metafile, not Windows UI automation.
param([string] $Output = (Join-Path $PSScriptRoot '../Fixtures/vector-gdi.emf'),
    [ValidateSet('EmfOnly', 'EmfPlusOnly', 'EmfPlusDual')][string] $Kind = 'EmfOnly')
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../../../scripts/Enter-DevEnvironment.ps1') -Quiet
$Output = [IO.Path]::GetFullPath($Output)
if (-not ($Output.StartsWith($PicviumDev.ProjectRoot + '\', [StringComparison]::OrdinalIgnoreCase) -or
    $Output.StartsWith($PicviumDev.DevTempRoot + '\', [StringComparison]::OrdinalIgnoreCase))) { throw 'Fixture must stay in approved workspace/temp' }
Add-Type -AssemblyName System.Drawing.Common
$reference = [Drawing.Bitmap]::new(1, 1)
$graphics = [Drawing.Graphics]::FromImage($reference)
$hdc = $graphics.GetHdc()
try { $metafile = [Drawing.Imaging.Metafile]::new($Output, $hdc, [Drawing.RectangleF]::new(0, 0, 64 * 25.4 / 96, 48 * 25.4 / 96), [Drawing.Imaging.MetafileFrameUnit]::Millimeter, [Drawing.Imaging.EmfType]::$Kind) }
finally { $graphics.ReleaseHdc($hdc); $graphics.Dispose(); $reference.Dispose() }
try {
    $drawing = [Drawing.Graphics]::FromImage($metafile)
    try {
        $drawing.PageUnit = [Drawing.GraphicsUnit]::Millimeter
        $halfWidth = [single](32 * 25.4 / 96); $halfHeight = [single](24 * 25.4 / 96)
        $drawing.FillRectangle([Drawing.Brushes]::Red, [single]0, [single]0, $halfWidth, $halfHeight)
        $drawing.FillRectangle([Drawing.Brushes]::Lime, $halfWidth, [single]0, $halfWidth, $halfHeight)
        $drawing.FillRectangle([Drawing.Brushes]::Blue, [single]0, $halfHeight, $halfWidth, $halfHeight)
        $drawing.FillRectangle([Drawing.Brushes]::White, $halfWidth, $halfHeight, $halfWidth, $halfHeight)
    }
    finally { $drawing.Dispose() }
}
finally { $metafile.Dispose() }
