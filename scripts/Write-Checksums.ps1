#Requires -Version 7.0
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Enter-DevEnvironment.ps1') -Quiet
[xml]$checksumProps = Get-Content -LiteralPath (Join-Path $PicviumDev.ProjectRoot 'Directory.Build.props') -Raw
$checksumVersion = ([string]$checksumProps.Project.PropertyGroup.Version).Replace('.', '')
$checksumDist = Join-Path $PicviumDev.ProjectRoot 'dist'
$checksumNames = @('PICVIUM/Picvium.exe', "PICVIUM_v${checksumVersion}_Portable.zip", "PICVIUM_v${checksumVersion}_Setup.exe")
foreach ($checksumName in $checksumNames) {
    if (-not (Test-Path -LiteralPath (Join-Path $checksumDist $checksumName) -PathType Leaf)) { throw "Missing artifact: $checksumName. Run Publish.ps1 -Zip then Build-Installer.ps1." }
}
$checksumArchive = [IO.Compression.ZipFile]::OpenRead((Join-Path $checksumDist $checksumNames[1]))
try {
    $checksumEntry = $checksumArchive.GetEntry('lib/update-manifest.json')
    if ($null -eq $checksumEntry) { throw 'Portable ZIP has no manifest.' }
    $checksumInput = $checksumEntry.Open()
    try { $checksumZipHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($checksumInput)) }
    finally { $checksumInput.Dispose() }
    if ($checksumZipHash -ne (Get-FileHash -LiteralPath (Join-Path $checksumDist 'PICVIUM/lib/update-manifest.json') -Algorithm SHA256).Hash) {
        throw 'Portable ZIP differs from the current publish. Run Publish.ps1 -Zip.'
    }
} finally { $checksumArchive.Dispose() }
$checksumLines = foreach ($checksumName in $checksumNames) {
    (Get-FileHash -LiteralPath (Join-Path $checksumDist $checksumName) -Algorithm SHA256).Hash + '  ' + $checksumName
}
$checksumPath = Join-Path $checksumDist 'SHA256SUMS.txt'
[IO.File]::WriteAllText($checksumPath, ($checksumLines -join "`n") + "`n", [Text.UTF8Encoding]::new($false))
Write-Host "[Picvium] SHA256SUMS.txt: $($checksumNames.Count) verified artifacts"
