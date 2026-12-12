<#
    Deploy of 26 Nov 2026: Android forced update, admin dashboard in the app, mandatory location.

      - SQL   : script 88 (dbo.UserLocationLogs) on finocore_db
      - API   : UserLocation/Report (every signed-in client), UserLocation/Latest + /History (admin),
                each sign-in also writes its position to the trail
      - UI    : admin/support/accountant see the full website dashboard in the app; signed-in sessions
                report their position every 10 min and are blocked while location is off;
                new screen Reports > User Locations
      - APP   : finocore 1.0.3 (versionCode 4) published at /app/finocore.apk with /app/version.json;
                app-config.json minVersionCode -> 4 + forceUpdate, so every phone on 1.0.2 is told to update

    Run from an ELEVATED PowerShell on this server:
      powershell -ExecutionPolicy Bypass -File .\deploy\Deploy-AppUpdateLocation-2026-11-26.ps1

    Rollback:
      robocopy <backup>\ui  C:\inetpub\wwwroot\ui.finocore.net  /E
      robocopy <backup>\api C:\inetpub\wwwroot\api.finocore.net /E   (stop/start the app pool around it)
      The new table is additive - leaving it in place is harmless.
#>
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force 'C:\Backups' | Out-Null
Start-Transcript -Path 'C:\Backups\deploy-1126-appupdate-location.log' -Append | Out-Null
try {
$root    = Split-Path -Parent $PSScriptRoot
$dist    = Join-Path $root 'Fino_Web\dist'
$apiSrc  = Join-Path $root 'Fino_API'
$apk     = Join-Path $PSScriptRoot 'prebuilt-apk\finocore.apk'
$uiLive  = 'C:\inetpub\wwwroot\ui.finocore.net'
$apiLive = 'C:\inetpub\wwwroot\api.finocore.net'
$appcmd  = "$env:windir\System32\inetsrv\appcmd.exe"
$stamp   = Get-Date -Format 'yyyyMMdd-HHmm'
$publish = Join-Path $env:TEMP "fino-api-publish-$stamp"

# ---------------------------------------------------------------- preflight
if (-not (Test-Path (Join-Path $dist 'index.html'))) { throw "No web build at $dist - run: npm --prefix Fino_Web run build" }
if (Select-String -Path (Join-Path $dist 'assets\*.js') -Pattern '127\.0\.0\.1:5099' -Quiet) {
    throw "The web build in $dist points at the local test API. Rebuild with: npm --prefix Fino_Web run build"
}
if (-not (Test-Path $apk)) { throw "APK missing: $apk" }
foreach ($p in @($uiLive, $apiLive)) { if (-not (Test-Path $p)) { throw "Live folder not found: $p" } }

Write-Host "== 0. Backup" -ForegroundColor Cyan
$bk = "C:\Backups\finocore-$stamp"
New-Item -ItemType Directory -Force "$bk\ui", "$bk\api" | Out-Null
robocopy $uiLive  "$bk\ui"  /E /NFL /NDL /NJH /NP /R:1 /W:1 | Out-Null
robocopy $apiLive "$bk\api" /E /NFL /NDL /NJH /NP /R:1 /W:1 /XD logs Logs | Out-Null
Write-Host "   -> $bk"

Write-Host "== 1. SQL: script 88 (UserLocationLogs) on finocore_db" -ForegroundColor Cyan
$sql = Join-Path $apiSrc 'Scripts\install\88_patch_user_location_log.sql'
& sqlcmd -S '.\SQLEXPRESS' -E -C -I -b -d finocore_db -i $sql
if ($LASTEXITCODE -ne 0) { throw "Script 88 failed ($LASTEXITCODE) - nothing else was changed." }

Write-Host "== 2. API: self-contained publish" -ForegroundColor Cyan
& dotnet publish $apiSrc -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:DebugType=none -o $publish --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

& $appcmd stop apppool /apppool.name:'api.finocore.net' | Out-Null
Start-Sleep -Seconds 3
robocopy $publish $apiLive /E /NFL /NDL /NJH /NP /R:3 /W:2 `
    /XF appsettings.Production.json fcm-service-account.json version.json /XD logs Logs | Select-Object -Last 4
$rc = $LASTEXITCODE
& $appcmd start apppool /apppool.name:'api.finocore.net' | Out-Null
if ($rc -ge 8) { throw "robocopy (API) failed ($rc) - restore from $bk\api" }

$a = (Get-FileHash (Join-Path $publish 'FintechApp.dll')).Hash
$b = (Get-FileHash (Join-Path $apiLive 'FintechApp.dll')).Hash
if ($a -ne $b) { throw "FintechApp.dll on the site does NOT match the publish - the API did not deploy." }
Write-Host "   FintechApp.dll matches the publish" -ForegroundColor Green

$ok = $false
for ($i = 0; $i -lt 30 -and -not $ok; $i++) {
    Start-Sleep -Seconds 2
    try { $h = Invoke-WebRequest 'https://api.finocore.net/health' -UseBasicParsing -TimeoutSec 10; $ok = $h.Content -match '"ok"' } catch { }
}
if ($ok) { Write-Host "   API healthy" -ForegroundColor Green } else { Write-Warning "API health check did not answer ok within 60s - check https://api.finocore.net/health" }

Write-Host "== 3. UI -> $uiLive" -ForegroundColor Cyan
robocopy $dist $uiLive /E /NFL /NDL /NJH /NP /R:2 /W:2 /XF config.json app-config.json web.config favicon.ico /XD app | Select-Object -Last 4
if ($LASTEXITCODE -ge 8) { throw "robocopy (UI) failed ($LASTEXITCODE)" }
$index = Get-Content (Join-Path $uiLive 'index.html') -Raw
$missing = [regex]::Matches($index, '/assets/[^"'' ]+') | ForEach-Object { $_.Value } | Where-Object { -not (Test-Path (Join-Path $uiLive $_.TrimStart('/'))) }
if ($missing) { Write-Warning "index.html points at missing assets: $($missing -join ', ')" } else { Write-Host "   UI assets all present" -ForegroundColor Green }

Write-Host "== 4. Android 1.0.3 -> /app/ and tell every phone to update" -ForegroundColor Cyan
& (Join-Path $PSScriptRoot 'Publish-AndroidApp.ps1') -Apk $apk -UiFolder $uiLive `
    -Notes 'Location is now required while using the app. Admins get the full dashboard. Updates install from inside the app.'

Remove-Item -Recurse -Force $publish -ErrorAction SilentlyContinue
Write-Host ""
Write-Host "Done. Backup: $bk" -ForegroundColor Green
Write-Host "Check: https://finocore.net/app/version.json shows versionCode 4; Reports > User Locations in the panel." -ForegroundColor Green
}
finally { Stop-Transcript | Out-Null }
