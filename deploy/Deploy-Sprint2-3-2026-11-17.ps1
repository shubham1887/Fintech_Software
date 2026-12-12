<#
    Deploy of 17 Nov 2026: Sprint 2 + 3 (routing, accountant, reports, fund, settings, invoice
    settings, dashboards, operator / commission / users / provider pages) and the Bank
    Reconciliation rewrite.

    Run from an elevated PowerShell on this server:
      powershell -ExecutionPolicy Bypass -File .\deploy\Deploy-Sprint2-3-2026-11-17.ps1

    Steps:
      0. Backup : UI + API folders and a COPY_ONLY backup of finocore_db -> C:\Backups\finocore-<stamp>
      1. SQL    : 86_patch_bank_recon_notes.sql, 87_patch_dmtbank_neft.sql (both idempotent, both only
                  ADD columns; they must land BEFORE the API, which reads the new columns)
      2. UI     : Fino_Web\dist -> ui.finocore.net (keeps config.json, app-config.json, web.config)
      3. API    : stop pool -> copy deploy\publish-api-finocore -> start -> /health -> DLL hash

    Restarting the pool also empties the 45-minute settings cache, so menus and settings change at once.

    Rides along from the working tree (other sessions' uncommitted work, already the norm on live):
    everything in `git status` under Fino_API and Fino_Web at build time.

    Rollback: robocopy the two folders back from the backup printed at the end (/E). Patches 86 and 87
    only ADD columns, so the old API runs fine on them.
#>
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force 'C:\Backups' | Out-Null
Start-Transcript -Path 'C:\Backups\deploy-1117-sprint23.log' -Append | Out-Null
try {
$root    = Split-Path -Parent $PSScriptRoot
$dist    = Join-Path $root 'Fino_Web\dist'
$publish = Join-Path $root 'deploy\publish-api-finocore'
$patches = @(
    (Join-Path $root 'Fino_API\Scripts\install\86_patch_bank_recon_notes.sql'),
    (Join-Path $root 'Fino_API\Scripts\install\87_patch_dmtbank_neft.sql')
)
$uiLive  = 'C:\inetpub\wwwroot\ui.finocore.net'
$apiLive = 'C:\inetpub\wwwroot\api.finocore.net'
$appcmd  = "$env:windir\system32\inetsrv\appcmd.exe"
$sqlSrv  = 'localhost\SQLEXPRESS'
$db      = 'finocore_db'
$stamp   = Get-Date -Format 'yyyyMMdd-HHmm'

if (-not (Test-Path (Join-Path $dist 'index.html')))       { throw "No web build at $dist" }
if (-not (Test-Path (Join-Path $publish 'FintechApp.dll'))) { throw "No API publish at $publish" }
foreach ($p in $patches) { if (-not (Test-Path $p)) { throw "No SQL patch at $p" } }
# A dist built against a local test API must never reach live.
if (Select-String -Path (Join-Path $dist 'assets\*.js') -Pattern '127\.0\.0\.1:5099' -Quiet) {
    throw "The web build in $dist points at the local test API. Rebuild with: npm --prefix Fino_Web run build"
}

Write-Host "== 0. Backup" -ForegroundColor Cyan
$bk = "C:\Backups\finocore-$stamp"
New-Item -ItemType Directory -Force "$bk\ui", "$bk\api" | Out-Null
robocopy $uiLive  "$bk\ui"  /E /NFL /NDL /NJH /NP /R:1 /W:1 | Out-Null
robocopy $apiLive "$bk\api" /E /NFL /NDL /NJH /NP /R:1 /W:1 /XD logs Logs | Out-Null
$dbBak = "C:\Backups\finocore-db\finocore_db-before-1117-$stamp.bak"
New-Item -ItemType Directory -Force 'C:\Backups\finocore-db' | Out-Null
sqlcmd -S $sqlSrv -E -C -b -Q "BACKUP DATABASE [$db] TO DISK='$dbBak' WITH COPY_ONLY, INIT" | Select-Object -Last 1
if ($LASTEXITCODE -ne 0) { throw "Database backup failed - nothing was changed." }
Write-Host "   -> $bk  +  $dbBak"

Write-Host "== 1. SQL patches 86, 87" -ForegroundColor Cyan
foreach ($p in $patches) {
    Write-Host "   $(Split-Path -Leaf $p)"
    sqlcmd -S $sqlSrv -E -C -I -b -d $db -i $p
    if ($LASTEXITCODE -ne 0) { throw "SQL patch $(Split-Path -Leaf $p) failed - UI and API were NOT deployed. The database backup is $dbBak." }
}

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

$cols = sqlcmd -S $sqlSrv -E -C -h -1 -W -d $db -Q "SET NOCOUNT ON; SELECT CASE WHEN COL_LENGTH('DMTBanks','IsNEFT') IS NOT NULL AND COL_LENGTH('BankReconMatches','Note') IS NOT NULL THEN 'ok' ELSE 'missing' END"
if ("$cols".Trim() -eq 'ok') { Write-Host "   new columns present" -ForegroundColor Green } else { Write-Warning "new columns missing on $db" }

$a = (Get-FileHash (Join-Path $publish 'FintechApp.dll')).Hash
$b = (Get-FileHash (Join-Path $apiLive 'FintechApp.dll')).Hash
if ($a -eq $b) { Write-Host "   FintechApp.dll matches the publish ($a)" -ForegroundColor Green }
else { Write-Warning "FintechApp.dll on the site does NOT match the publish - the API copy did not land." }

$index = Get-Content (Join-Path $uiLive 'index.html') -Raw
$missing = [regex]::Matches($index, '/assets/[^"'' ]+') | ForEach-Object { $_.Value } | Where-Object { -not (Test-Path (Join-Path $uiLive $_.TrimStart('/'))) }
if ($missing) { Write-Warning "index.html points at missing assets: $($missing -join ', ')" } else { Write-Host "   UI assets all present" -ForegroundColor Green }

Write-Host ""
Write-Host "Done. Backup: $bk  /  $dbBak" -ForegroundColor Green
Write-Host "Next: sign in at https://finocore.net and open Provider Routing, Settings > SMS Gateway, Invoice Settings, Bank Reconciliation and a retailer dashboard." -ForegroundColor Yellow
}
finally { Stop-Transcript | Out-Null }
