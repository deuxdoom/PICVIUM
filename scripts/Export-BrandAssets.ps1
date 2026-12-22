#Requires -Version 7.0
<#
.SYNOPSIS
    Builds the PICVIUM CI icon assets with the dev-only tool tools/Picvium.BrandAssets, inside the isolated dev environment:
    design/branding/src/*.template.svg + design/branding/picvium-logo-theme-tokens.json
      -> design/branding/svg (themed SVGs), exports/png, exports/platform (ICO/ICNS), previews (review sheets).
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Enter-DevEnvironment.ps1') -Quiet

$toolProject = Join-Path $PicviumDev.ProjectRoot 'tools\Picvium.BrandAssets\Picvium.BrandAssets.csproj'

& dotnet run --project $toolProject -c Release -- $PicviumDev.ProjectRoot
$exitCode = $LASTEXITCODE
Write-Host "[Picvium] brand asset export exit code: $exitCode"
exit $exitCode
