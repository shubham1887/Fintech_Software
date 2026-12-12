<#
.SYNOPSIS
    Publishes a new Android APK on a running portal and makes every installed app update to it.

.DESCRIPTION
    The release zip publishes the APK by itself (Install / Configure-Split / Set-Branding). Use
    this when only the app changed: it replaces "copy the APK over <ui>\app\<brand>.apk", which
    on its own never told a single phone that an update existed.

    What it does:
      1. reads the package and versionCode out of the APK (no Android SDK needed)
      2. refuses an APK for a different app than the one already published here, or one that is
         not newer than it (pass -Force to republish the same version)
      3. copies it into <ui>\app\
      4. writes <ui>\app\version.json  - the in-app updater (new builds) reads this
      5. raises minVersionCode in <ui>\app-config.json - builds older than the updater read this
    From the next launch / resume / half-hour check, every phone on an older version is stopped
    with "Update required" and installs the new APK from inside the app.

.EXAMPLE
    .\Publish-AndroidApp.ps1 -Apk C:\builds\finocore.apk -UiFolder C:\inetpub\finocore-ui

.EXAMPLE
    .\Publish-AndroidApp.ps1 -Apk .\finocore.apk -UiFolder D:\sites\ui -Notes "Faster login, new reports" -Optional
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string] $Apk,
    # The panel's web folder - the one holding app-config.json and index.html.
    [Parameter(Mandatory = $true)] [string] $UiFolder,
    # Shown on the phone's update screen.
    [string] $Notes = '',
    # Let people choose "Later" (once per launch). Default: everyone must update.
    [switch] $Optional,
    # Publish even if the versionCode is not higher than the one already published.
    [switch] $Force
)

$ErrorActionPreference = 'Stop'
$scriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
. (Join-Path $scriptRoot 'lib\FinoCommon.ps1')
. (Join-Path $scriptRoot 'lib\Branding.ps1')

Write-Step 'Publishing the Android app'

if (-not (Test-Path $Apk)) { throw "APK not found: $Apk" }
if (-not (Test-Path (Join-Path $UiFolder 'app-config.json'))) {
    throw "$UiFolder has no app-config.json - point -UiFolder at the panel's web folder (where index.html is)."
}

$info = Get-ApkInfo -Path $Apk
if (-not $info) { throw "$Apk is not a readable Android app." }
Write-Note ("{0}  version {1} (code {2})" -f $info.Package, $info.VersionName, $info.VersionCode)

$appFolder = Join-Path $UiFolder 'app'
New-Item -ItemType Directory -Path $appFolder -Force | Out-Null

# Which file name the portal already serves (the download page and app-config.json link to it).
$existingManifest = $null
$manifestPath = Join-Path $appFolder 'version.json'
if (Test-Path $manifestPath) { try { $existingManifest = Get-Content $manifestPath -Raw | ConvertFrom-Json } catch { } }

$fileName = $null
if ($existingManifest -and $existingManifest.apk) { $fileName = Split-Path -Leaf ([string]$existingManifest.apk) }
if (-not $fileName) {
    $present = Get-ChildItem $appFolder -Filter '*.apk' -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($present) { $fileName = $present.Name }
}
if (-not $fileName) { $fileName = Split-Path -Leaf $Apk }

$published = Join-Path $appFolder $fileName
if (Test-Path $published) {
    $current = Get-ApkInfo -Path $published
    if ($current) {
        # An APK has one client's portal compiled into it; another client's would open their panel.
        if ($current.Package -and $info.Package -and $current.Package -ne $info.Package) {
            throw ("This portal serves {0}; the new APK is {1}. Wrong client's build - nothing was changed." -f $current.Package, $info.Package)
        }
        if ($info.VersionCode -le $current.VersionCode -and -not $Force) {
            $why = 'The new APK is version code {0}, the published one is {1}. Phones only update to a HIGHER code - ' +
                   'rebuild (Build-Release.ps1 bumps it automatically) or pass -Force to republish anyway.'
            throw ($why -f $info.VersionCode, $current.VersionCode)
        }
    }
    # Keep the previous build beside it, so a bad release can be put back in one copy.
    Copy-Item $published "$published.previous" -Force
}

# Copy to a temp name then swap, so a phone downloading mid-copy never gets half a file.
$staging = "$published.uploading"
Copy-Item $Apk $staging -Force
Move-Item $staging $published -Force
Write-Ok "Copied to $published"

$result = Publish-AppVersionManifest -UiFolder $UiFolder -ApkFileName $fileName -Notes $Notes -Optional:$Optional
if (-not $result) { throw 'version.json was not written - see the message above.' }

Write-Host ''
Write-Host '  Done. Every phone on an older version is asked to update on its next launch,' -ForegroundColor Green
Write-Host '  on returning to the app, or within 30 minutes if it is already open.' -ForegroundColor Green
Write-Host ("  Previous APK kept as {0}.previous - to roll back, copy it back and run this again with -Force." -f $fileName) -ForegroundColor DarkGray
