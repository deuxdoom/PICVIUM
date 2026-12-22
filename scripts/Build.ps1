#Requires -Version 7.0
<#
.SYNOPSIS
    Restores and builds Picvium.slnx inside the isolated dev environment (Enter-DevEnvironment.ps1).
    Output goes to <repo>/artifacts (UseArtifactsOutput); caches and TEMP go to the dev temp root.
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Enter-DevEnvironment.ps1') -Quiet

& (Join-Path $PSScriptRoot 'Build-RawNative.ps1')
& (Join-Path $PSScriptRoot 'Build-GprNative.ps1')

& dotnet build $PicviumDev.Solution -c $Configuration
$exitCode = $LASTEXITCODE
Write-Host "[Picvium] dotnet build ($Configuration) exit code: $exitCode"
exit $exitCode
