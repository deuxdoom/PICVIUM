#Requires -Version 7.0
<#
.SYNOPSIS
    Validates the Picvium dev workspace and isolates dev caches/temp under the dev temp root.

.DESCRIPTION
    Dot-source this script from the repository root:

        . .\scripts\Enter-DevEnvironment.ps1

    It applies environment variables to the CURRENT PowerShell process and its child processes only.
    It never edits machine/user environment variables, global NuGet.Config, the system TEMP setting
    or the installed .NET SDK.

    Development-only. Release binaries must never depend on these paths (see devdocs/ENVIRONMENT.md).

.PARAMETER ExpectedProjectRoot
    The only allowed workspace root. The script's parent folder must resolve to exactly this path.

.PARAMETER DevTempRoot
    Root for regenerable dev data (NuGet packages/cache, dotnet CLI home, TMP/TEMP, logs, test results).

.PARAMETER Quiet
    Suppress the environment report.
#>
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', '',
    Justification = '$PicviumDev is consumed by callers that dot-source this script (Build.ps1, Test.ps1).')]
[CmdletBinding()]
param(
    [string] $ExpectedProjectRoot = 'F:\Picvium',
    [string] $DevTempRoot = 'F:\temp\Picvium',
    [switch] $Quiet
)

function Assert-PicviumNoReparsePoint {
    param([Parameter(Mandatory)][string] $Path)

    # Walk from the path up to the drive root; refuse junctions/symlinks that could redirect writes elsewhere (e.g. to C:).
    $current = $Path
    while (-not [string]::IsNullOrEmpty($current)) {
        if (Test-Path -LiteralPath $current) {
            $item = Get-Item -LiteralPath $current -Force
            if ($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) {
                throw "Path '$current' is a junction/symlink ($($item.LinkType) -> $($item.Target)). Refusing to continue."
            }
        }
        $current = [System.IO.Path]::GetDirectoryName($current)
    }
}

function Initialize-PicviumDevEnvironment {
    param(
        [Parameter(Mandatory)][string] $ExpectedProjectRoot,
        [Parameter(Mandatory)][string] $DevTempRoot,
        [switch] $Quiet
    )

    Set-StrictMode -Version Latest
    $ErrorActionPreference = 'Stop'

    if (-not $IsWindows) {
        throw 'Enter-DevEnvironment.ps1 targets the Windows F: dev workstation. CI and other OSes use their own temp policy (devdocs/ENVIRONMENT.md).'
    }

    $comparison = [System.StringComparison]::OrdinalIgnoreCase
    $projectRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..')).TrimEnd('\')
    $expectedRoot = [System.IO.Path]::GetFullPath($ExpectedProjectRoot).TrimEnd('\')
    $tempRoot = [System.IO.Path]::GetFullPath($DevTempRoot).TrimEnd('\')

    if (-not [string]::Equals($expectedRoot, 'F:\Picvium', $comparison) -or
        -not [string]::Equals($tempRoot, 'F:\temp\Picvium', $comparison)) {
        throw 'The Windows dev workspace and temp roots are fixed to F:\Picvium and F:\temp\Picvium. No changes were made.'
    }

    # Exact match only: 'F:\PicviumBackup' must not pass as 'F:\Picvium'.
    if (-not [string]::Equals($projectRoot, $expectedRoot, $comparison)) {
        throw "Project root '$projectRoot' is not the allowed workspace '$expectedRoot'. No changes were made."
    }
    if ($tempRoot.StartsWith($projectRoot + '\', $comparison) -or $projectRoot.StartsWith($tempRoot + '\', $comparison) -or
        [string]::Equals($tempRoot, $projectRoot, $comparison)) {
        throw "Dev temp root '$tempRoot' must be separate from the project root '$projectRoot'."
    }

    Assert-PicviumNoReparsePoint -Path $projectRoot

    # Create only the folders we own. Never clear or recreate the parent (e.g. F:\temp).
    $tempParent = [System.IO.Path]::GetDirectoryName($tempRoot)
    Assert-PicviumNoReparsePoint -Path $tempParent
    foreach ($dir in @($tempParent, $tempRoot)) {
        if (-not (Test-Path -LiteralPath $dir)) {
            New-Item -ItemType Directory -Path $dir | Out-Null
        }
    }
    Assert-PicviumNoReparsePoint -Path $tempRoot

    $paths = [ordered]@{
        DotnetCliHome  = Join-Path $tempRoot 'dotnet-home'
        NuGetPackages  = Join-Path $tempRoot 'nuget-packages'
        NuGetHttpCache = Join-Path $tempRoot 'nuget-http-cache'
        Tmp            = Join-Path $tempRoot 'tmp'
        Logs           = Join-Path $tempRoot 'logs'
        TestResults    = Join-Path $tempRoot 'test-results'
    }
    foreach ($dir in $paths.Values) {
        if (-not (Test-Path -LiteralPath $dir)) {
            New-Item -ItemType Directory -Path $dir | Out-Null
        }
    }

    # Process-scoped only (inherited by child processes such as dotnet/MSBuild/VSTest).
    $env:DOTNET_CLI_HOME = $paths.DotnetCliHome
    $env:NUGET_PACKAGES = $paths.NuGetPackages
    $env:NUGET_HTTP_CACHE_PATH = $paths.NuGetHttpCache
    $env:TMP = $paths.Tmp
    $env:TEMP = $paths.Tmp
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    # Avalonia.BuildServices build telemetry stores a machine id under %LOCALAPPDATA%\AvaloniaUI (documented opt-out).
    $env:AVALONIA_TELEMETRY_OPTOUT = '1'
    # Microsoft.Testing.Platform (dotnet test runner, see global.json) telemetry opt-out.
    $env:TESTINGPLATFORM_TELEMETRY_OPTOUT = '1'

    $result = [pscustomobject]@{
        ProjectRoot    = $projectRoot
        DevTempRoot    = $tempRoot
        DotnetCliHome  = $paths.DotnetCliHome
        NuGetPackages  = $paths.NuGetPackages
        NuGetHttpCache = $paths.NuGetHttpCache
        Tmp            = $paths.Tmp
        Logs           = $paths.Logs
        TestResults    = $paths.TestResults
        Solution       = Join-Path $projectRoot 'Picvium.slnx'
    }

    if (-not $Quiet) {
        $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
        if ($null -eq $dotnet) {
            Write-Warning 'dotnet was not found on PATH.'
        }
        else {
            Write-Host "[Picvium] dotnet: $($dotnet.Source)"
            Write-Host "[Picvium] SDK selected for this repo (global.json): $(& dotnet --version)"
            Write-Host '[Picvium] Installed SDKs:'
            & dotnet --list-sdks | ForEach-Object { Write-Host "    $_" }
        }
        Write-Host '[Picvium] Process environment:'
        foreach ($name in 'DOTNET_CLI_HOME', 'NUGET_PACKAGES', 'NUGET_HTTP_CACHE_PATH', 'TMP', 'TEMP', 'DOTNET_CLI_TELEMETRY_OPTOUT', 'DOTNET_NOLOGO', 'AVALONIA_TELEMETRY_OPTOUT', 'TESTINGPLATFORM_TELEMETRY_OPTOUT') {
            Write-Host ('    {0,-28} {1}' -f $name, [System.Environment]::GetEnvironmentVariable($name))
        }
        Write-Host "[Picvium] Developer path guard: PASS ($projectRoot | $tempRoot)"
    }

    return $result
}

# Before recursive cleanup/moves, callers must check the complete absolute target, including its ancestors.
function Assert-PicviumOwnedPath {
    param([Parameter(Mandatory)][string] $Path, [Parameter(Mandatory)][string] $Root)
    $ownedPath = [IO.Path]::GetFullPath($Path).TrimEnd('\','/')
    $ownedRoot = [IO.Path]::GetFullPath($Root).TrimEnd('\','/')
    if (-not $ownedPath.StartsWith($ownedRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Path '$ownedPath' is outside the owned root '$ownedRoot'."
    }
    Assert-PicviumNoReparsePoint -Path $ownedPath
}

$PicviumDev = Initialize-PicviumDevEnvironment -ExpectedProjectRoot $ExpectedProjectRoot -DevTempRoot $DevTempRoot -Quiet:$Quiet
