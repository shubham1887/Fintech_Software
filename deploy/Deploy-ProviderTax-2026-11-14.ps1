<#
    Deploy of 14 Nov 2026: provider commission bands for Pay1, provider TDS, and the monthly GST
    invoice to the provider (Accountant -> Provider Tax & Invoice).

    Run from an elevated PowerShell on this server:
      powershell -ExecutionPolicy Bypass -File .\deploy\Deploy-ProviderTax-2026-11-14.ps1

    Already applied to finocore_db by hand on 14 Nov (re-running is harmless, every statement checks
    first): 84_patch_provider_tax.sql, the Pay1 bands and backfill, the Pay1 provider tax profile.

    Steps:
      0. Backup : UI + API folders and a COPY_ONLY backup of finocore_db -> C:\Backups\finocore-<stamp>
      1. SQL    : 84_patch_provider_tax.sql (idempotent - needed here because Database:AutoSetup is off)
      2. UI     : Fino_Web\dist -> C:\inetpub\wwwroot\ui.finocore.net (keeps config.json etc.)
      3. API    : stop pool -> copy deploy\publish-api-finocore -> start pool -> /health -> DLL hash
    Also: Profit & Loss / Income / Daybook net profit fixed (surcharge GST no longer taken off
    twice, Pay1 commission counted, one formula for all three) and losses shown with a minus sign.
    Rides along from the working tree: two Key Setting toggles (Sender OTP, Cash collection -
    selected users only) whose API side went live on 12 Nov.
#>
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force 'C:\Backups' | Out-Null
Start-Transcript -Path 'C:\Backups\deploy-1114-providertax.log' -Append | Out-Null
try {
$root    = Split-Path -Parent $PSScriptRoot
$dist    = Join-Path $root 'Fino_Web\dist'
$publish = Join-Path $root 'deploy\publish-api-finocore'
$patch   = Join-Path $root 'Fino_API\Scripts\install\84_patch_provider_tax.sql'
$uiLive  = 'C:\inetpub\wwwroot\ui.finocore.net'
$apiLive = 'C:\inetpub\wwwroot\api.finocore.net'
$appcmd  = "$env:windir\system32\inetsrv\appcmd.exe"
$sqlSrv  = 'localhost\SQLEXPRESS'
$db      = 'finocore_db'
$stamp   = Get-Date -Format 'yyyyMMdd-HHmm'

if (-not (Test-Path (Join-Path $dist 'index.html')))       { throw "No web build at $dist" }
if (-not (Test-Path (Join-Path $publish 'FintechApp.dll'))) { throw "No API publish at $publish" }
if (-not (Test-Path $patch))                                { throw "No SQL patch at $patch" }

Write-Host "== 0. Backup" -ForegroundColor Cyan
$bk = "C:\Backups\finocore-$stamp"
New-Item -ItemType Directory -Force "$bk\ui", "$bk\api" | Out-Null
robocopy $uiLive  "$bk\ui"  /E /NFL /NDL /NJH /NP /R:1 /W:1 | Out-Null
robocopy $apiLive "$bk\api" /E /NFL /NDL /NJH /NP /R:1 /W:1 /XD logs Logs | Out-Null
$dbBak = "C:\Backups\finocore-db\finocore_db-before-1114-$stamp.bak"
New-Item -ItemType Directory -Force 'C:\Backups\finocore-db' | Out-Null
sqlcmd -S $sqlSrv -E -C -b -Q "BACKUP DATABASE [$db] TO DISK='$dbBak' WITH COPY_ONLY, INIT" | Select-Object -Last 1
if ($LASTEXITCODE -ne 0) { throw "Database backup failed - nothing was changed." }
Write-Host "   -> $bk  +  $dbBak"

Write-Host "== 1. SQL patch 84" -ForegroundColor Cyan
sqlcmd -S $sqlSrv -E -C -I -b -d $db -i $patch
if ($LASTEXITCODE -ne 0) { throw "SQL patch failed - UI and API were NOT deployed. The database backup is $dbBak." }

Write-Host "== 2. UI -> $uiLive" -ForegroundColor Cyan
robocopy $dist $uiLive /E /NFL /NDL /NJH /NP /R:2 /W:2 /XF config.json app-config.json web.config favicon.ico | Select-Object -Last 4
if ($LASTEXITCODE -ge 8) { throw "robocopy (UI) failed ($LASTEXITCODE)" }

Write-Host "== 3. API -> $apiLive" -ForegroundColor Cyan
& $appcmd stop apppool /apppool.name:"api.finocore.net"
Start-Sleep -Seconds 3
robocopy $publish $apiLive /E /NFL /NDL /NJH /NP /R:5 /W:3 /XF appsettings.Production.json appsettings.Development.json fcm-service-account.json version.json /XD wwwroot Logs logs | Select-Object -Last 4
$rc = $LASTEXITCODE
& $appcmd start apppool /apppool.name:"api.finocore.net"
if ($rc -ge 8) { throw "robocopy (API) failed ($rc) - pool restarted on the old files" }

Write-Host "== 4. Checks" -ForegroundColor Cyan
$ok = $false
foreach ($i in 1..20) {
    try {
        $h = Invoke-WebRequest -UseBasicParsing -Uri 'https://api.finocore.net/health' -TimeoutSec 10
        if ($h.StatusCode -eq 200) { Write-Host "   /health: $($h.Content)"; $ok = $true; break }
    } catch { Start-Sleep -Seconds 3 }
}
if (-not $ok) { Write-Warning "/health did not answer 200 - check the site now. Rollback: robocopy $bk\api $apiLive /E" }

$a = (Get-FileHash (Join-Path $publish 'FintechApp.dll')).Hash
$b = (Get-FileHash (Join-Path $apiLive 'FintechApp.dll')).Hash
if ($a -eq $b) { Write-Host "   FintechApp.dll matches the publish ($a)" -ForegroundColor Green }
else { Write-Warning "FintechApp.dll on the site does NOT match the publish - the API copy did not land." }

$index = Get-Content (Join-Path $uiLive 'index.html') -Raw
$missing = [regex]::Matches($index, '/assets/[^"'' ]+') | ForEach-Object { $_.Value } | Where-Object { -not (Test-Path (Join-Path $uiLive $_.TrimStart('/'))) }
if ($missing) { Write-Warning "index.html points at missing assets: $($missing -join ', ')" } else { Write-Host "   UI assets all present" -ForegroundColor Green }

Write-Host ""
Write-Host "Done. Backup: $bk  /  $dbBak" -ForegroundColor Green
Write-Host "Next: Accountant -> Provider Tax & Invoice -> Edit Pay1 -> fill GSTIN, legal name, address -> Preview the month -> Issue." -ForegroundColor Yellow
}
finally { Stop-Transcript | Out-Null }
