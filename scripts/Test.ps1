#Requires -Version 7.0
<#
.SYNOPSIS
    Runs xUnit executables directly. Missing results and zero executed tests fail the run.
    Results, profiles, caches and temporary files stay in the isolated developer environment.
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Debug',
    [switch] $NoBuild
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Enter-DevEnvironment.ps1') -Quiet
if (-not $NoBuild) {
    & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'Build.ps1') -Configuration $Configuration
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & (Join-Path $PSScriptRoot 'Get-RealEsrgan.ps1')
}
$resultsDirectory = Join-Path $PicviumDev.TestResults ((Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 6))
New-Item -ItemType Directory -Path $resultsDirectory -Force | Out-Null
$previousProfiles = @{ APPDATA = $env:APPDATA; LOCALAPPDATA = $env:LOCALAPPDATA }
$env:APPDATA = Join-Path $resultsDirectory 'profile/Roaming'
$env:LOCALAPPDATA = Join-Path $resultsDirectory 'profile/Local'
$overallExit = 0
$summaries = @()
try {
    foreach ($project in Get-ChildItem (Join-Path $PicviumDev.ProjectRoot 'tests') -Directory -Filter 'Picvium.*Tests' | Sort-Object Name) {
        $name = $project.Name
        $extension = if ($IsWindows) { '.exe' } else { '' }
        $executable = Join-Path $PicviumDev.ProjectRoot "artifacts/bin/$name/$($Configuration.ToLowerInvariant())/$name$extension"
        $result = Join-Path $resultsDirectory "$name.xml"
        $log = Join-Path $resultsDirectory "$name.log"
        $summary = [ordered]@{ project = $name; passed = 0; failed = 0; skipped = 0; notRun = 0; errors = 0; exitCode = 1; result = $result }
        try {
            if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) { throw "Missing test executable: $executable" }
            & $executable -result-xml $result *> $log
            $summary.exitCode = $LASTEXITCODE
            Get-Content -LiteralPath $log -Tail 8 | Write-Host
            if (-not (Test-Path -LiteralPath $result -PathType Leaf)) { throw "No result XML for $name" }
            $xml = [xml](Get-Content -LiteralPath $result -Raw)
            foreach ($assembly in @($xml.assemblies.assembly)) {
                $summary.passed += [int]$assembly.passed
                $summary.failed += [int]$assembly.failed
                $summary.skipped += [int]$assembly.skipped
                $summary.notRun += [int]$assembly.'not-run'
                $summary.errors += [int]$assembly.errors
            }
            if ($summary.passed + $summary.failed -eq 0) { throw "Zero tests executed in $name" }
            if ($summary.failed -gt 0 -or $summary.errors -gt 0 -or $summary.exitCode -ne 0) { $overallExit = 1 }
        }
        catch {
            $overallExit = 1
            $summary.exitCode = 1
            $summary['failure'] = $_.Exception.Message
            Write-Host "[Picvium] Test failure: $($_.Exception.Message)" -ForegroundColor Red
        }
        $summaries += [pscustomobject]$summary
    }
    if ($summaries.Count -eq 0) { Write-Host '[Picvium] No test projects found.'; $overallExit = 1 }
    $summaries | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $resultsDirectory 'summary.json') -Encoding utf8
}
finally {
    foreach ($name in $previousProfiles.Keys) { [Environment]::SetEnvironmentVariable($name, $previousProfiles[$name]) }
}
Write-Host "[Picvium] Test ($Configuration) exit code: $overallExit (results: $resultsDirectory)"
exit $overallExit
