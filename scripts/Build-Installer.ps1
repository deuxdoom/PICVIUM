#Requires -Version 7.0
<#
.SYNOPSIS
Build an unsigned Inno Setup 7 installer from the current, verified win-x64 publish.
.DESCRIPTION
Publish once with Publish.ps1 -Zip first. Reads dist/PICVIUM/ and writes Setup to dist/.
Only files in lib/update-manifest.json (plus that manifest) enter Setup.
Settings, custom themes, data, portable.flag, archives and developer files never enter the installer.
VerificationRoot builds a private test variant under the dev temp and redirects its shortcuts there.
#>
[CmdletBinding()]
param([string] $Compiler, [string] $VerificationRoot, [string] $VerificationPackage, [string] $VerificationAppId,
    [ValidateSet(100,110)] [int] $WizardScale = 100)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Enter-DevEnvironment.ps1') -Quiet
$root = $PicviumDev.ProjectRoot
$distribution = Join-Path $root 'dist'
$publish = Join-Path $distribution 'PICVIUM'
if ($VerificationPackage) {
    if (-not $VerificationRoot) { throw 'VerificationPackage requires VerificationRoot.' }
    $publish = [IO.Path]::GetFullPath($VerificationPackage)
    Assert-PicviumOwnedPath -Path $publish -Root $PicviumDev.DevTempRoot
}
$work = Join-Path $PicviumDev.DevTempRoot 'installer-build'
Assert-PicviumOwnedPath -Path $work -Root $PicviumDev.DevTempRoot
New-Item -ItemType Directory -Path $work -Force | Out-Null
if (-not $Compiler) { $Compiler = Join-Path ${env:ProgramFiles} 'Inno Setup 7/ISCC.exe' }
if (-not (Test-Path -LiteralPath $Compiler)) { throw 'Inno Setup 7 ISCC.exe was not found. Specify -Compiler.' }
$compilerVersion = (& $Compiler --version | Out-String).Trim()
if ($compilerVersion -notmatch '^7\.\d+\.\d+') { throw "Inno Setup 7 is required: $compilerVersion" }
[xml]$props = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw
$version = [string]$props.Project.PropertyGroup.Version
if ($VerificationPackage) { $version = (Get-Item -LiteralPath (Join-Path $publish 'Picvium.exe')).VersionInfo.ProductVersion.Split('+')[0] }
$appId = [string]$props.Project.PropertyGroup.PicviumInstallerAppId
if ($VerificationAppId) {
    if (-not $VerificationRoot -or -not $VerificationPackage -or $VerificationAppId -notmatch '^Picvium\.Installed\.verify-[a-z0-9-]+$') {
        throw 'An isolated verification AppId requires VerificationRoot, VerificationPackage and a verify-* ID.'
    }
    $appId = $VerificationAppId
}
if ($WizardScale -ne 100 -and -not $VerificationRoot) { throw 'Alternative wizard sizes are verification-only.' }
if ($version -notmatch '^\d+\.\d+\.\d+$' -or $appId -notmatch '^Picvium\.Installed\.[a-z0-9-]+$') { throw 'Invalid central installer metadata.' }
$exe = Join-Path $publish 'Picvium.exe'
if ((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion.Split('+')[0] -ne $version) { throw 'Publish version differs from the source version. Run Publish.ps1 -Zip.' }
$manifestPath = Join-Path $publish 'lib/update-manifest.json'
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
if ($manifest.schemaVersion -ne 1 -or $manifest.version -ne $version -or $manifest.files.Count -lt 20) { throw 'Invalid publish manifest.' }
$names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$entries = foreach ($file in $manifest.files) {
    $name = [string]$file.path
    if ($name -notmatch '^(Picvium\.exe|(?:lib|fonts|lang|themes|licenses)/[^:]+)$' -or $name.Contains('..') -or $name.Contains('"') -or
        $name -match '[{};\r\n]' -or $name -match '(?i)(^|/)(sources|data|settings[^/]*)(/|$)|-source\.(zip|tar|tgz|7z)$' -or -not $names.Add($name)) { throw "Invalid package path: $name" }
    $source = Join-Path $publish $name
    Assert-PicviumOwnedPath -Path $source -Root $publish
    if ((Get-Item -LiteralPath $source).Length -ne $file.size -or (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $file.sha256) { throw "Publish integrity mismatch: $name" }
    $name
}
$entries += 'lib/update-manifest.json'
$lines = foreach ($name in ($entries | Sort-Object)) {
    $source = Join-Path $publish $name
    $parent = [IO.Path]::GetDirectoryName($name).Replace('/', '\')
    $destination = if ($parent) { '{app}\' + $parent } else { '{app}' }
    'Source: "' + $source + '"; DestDir: "' + $destination + '"; Flags: ignoreversion' +
        "; BeforeInstall: CheckPackageDestination('$($name.Replace("'", "''"))')"
}
$include = Join-Path $work 'package-files.iss'
[IO.File]::WriteAllLines($include, $lines, [Text.UTF8Encoding]::new($false))
# Compose existing CI exports without changing their geometry, aspect ratio or source assets.
Add-Type -AssemblyName System.Drawing
$bitmap = [Drawing.Bitmap]::new(192, 384)
$graphics = [Drawing.Graphics]::FromImage($bitmap)
try {
    $graphics.Clear([Drawing.ColorTranslator]::FromHtml('#F7F8FA'))
    $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $icon = [Drawing.Image]::FromFile((Join-Path $root 'design/branding/exports/png/light/picvium-icon-512.png'))
    $wordmark = [Drawing.Image]::FromFile((Join-Path $root 'design/wordmark/exports/png/light/picvium-wordmark-480.png'))
    try {
        $graphics.DrawImage($icon, 28, 64, 136, 136)
        $height = [int](176 * $wordmark.Height / $wordmark.Width)
        $graphics.DrawImage($wordmark, 8, 224, 176, $height)
    } finally { $wordmark.Dispose(); $icon.Dispose() }
    $wizardImage = Join-Path $work 'wizard.png'
    $bitmap.Save($wizardImage, [Drawing.Imaging.ImageFormat]::Png)
} finally { $graphics.Dispose(); $bitmap.Dispose() }
$output = $distribution
if ($VerificationRoot) {
    $VerificationRoot = [IO.Path]::GetFullPath($VerificationRoot)
    Assert-PicviumOwnedPath -Path $VerificationRoot -Root $PicviumDev.DevTempRoot
    $output = Join-Path $work 'verification'
    New-Item -ItemType Directory -Path $output -Force | Out-Null
}
$v = [version]$version
$compileOutput = Join-Path $work 'unsigned'
New-Item -ItemType Directory -Path $compileOutput -Force | Out-Null
$arguments = @('--no-signing', '--no-ide-signtools', "/DAppVersion=$version", "/DInstallerAppId=$appId",
    "/DWizardScale=$WizardScale",
    "/DVersionDigits=$($version.Replace('.', ''))", "/DVersionMajor=$($v.Major)", "/DVersionMinor=$($v.Minor)", "/DVersionBuild=$($v.Build)",
    "/DPackageFiles=$include", "/DWizardImage=$wizardImage", "/DOutputDirectory=$compileOutput")
if ($VerificationRoot) { $arguments += "/DVerificationRoot=$VerificationRoot" }
& $Compiler @arguments (Join-Path $root 'installer/inno/PICVIUM.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup compile failed ($LASTEXITCODE)." }
$setup = Join-Path $output "PICVIUM_v$($version.Replace('.', ''))_Setup.exe"
# Keep the preceding local Setup intact if compilation fails or it is still open.
Copy-Item -LiteralPath (Join-Path $compileOutput ([IO.Path]::GetFileName($setup))) -Destination $setup -Force
Write-Host "[Picvium] Inno $compilerVersion; verified $($entries.Count) package files; unsigned local installer"
Write-Host "[Picvium] $([IO.Path]::GetFileName($setup)) $((Get-Item -LiteralPath $setup).Length) bytes SHA-256 $((Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash)"
if (-not $VerificationRoot) { & (Join-Path $PSScriptRoot 'Write-Checksums.ps1') }
