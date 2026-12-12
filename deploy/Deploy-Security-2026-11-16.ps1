<#
    Deploy of 16 Nov 2026: Sprint 1 security - system security and login security.

    Run from an elevated PowerShell on this server:
      powershell -ExecutionPolicy Bypass -File .\deploy\Deploy-Security-2026-11-16.ps1

    Steps:
      0. Backup : UI + API folders and a COPY_ONLY backup of finocore_db -> C:\Backups\finocore-<stamp>
      1. SQL    : 85_patch_security_audit_and_login_guard.sql (idempotent; must land BEFORE the API,
                  the new API reads LoginHistories.UserAgent / DeviceID)
      2. UI     : Fino_Web\dist -> ui.finocore.net (keeps config.json etc.) + the new panel web.config
                  (security headers; CSP is Report-Only for now - see the note inside that file)
      3. API    : stop pool -> copy deploy\publish-api-finocore (incl. the new web.config) -> start
                  -> /health -> security headers present -> DLL hash

    What changes for users the moment this lands:
      - Sign-in REQUIRES location. A browser/app that refuses location gets "Location is required to
        sign in" and an Allow-location button. To switch it off for this install add to
        appsettings.Production.json:  "Security": { "Login": { "RequireLocation": false } }
        and recycle the api.finocore.net app pool.
      - Sign-in from a Tor exit node is refused. 5 wrong passwords lock that login for 15 minutes
        (admin: POST api/Security/UnlockLogin).
      - Login / OTP endpoints are rate limited per IP (15 a minute); callbacks and Hangfire are not.

    Rides along from the working tree (other sessions' uncommitted work, already the norm on live):
    everything in `git status` under Fino_API and Fino_Web at build time.

    Rollback: robocopy the two folders back from the backup printed at the end (/E), then restore
    web.config from it too. Patch 85 only ADDS tables/columns, so the old API runs fine on it.
#>
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force 'C:\Backups' | Out-Null
Start-Transcript -Path 'C:\Backups\deploy-1116-security.log' -Append | Out-Null
try {
$root     = Split-Path -Parent $PSScriptRoot
$dist     = Join-Path $root 'Fino_Web\dist'
$publish  = Join-Path $root 'deploy\publish-api-finocore'
$patch    = Join-Path $root 'Fino_API\Scripts\install\85_patch_security_audit_and_login_guard.sql'
$uiConfig = Join-Path $root 'deploy\iis\ui.finocore.net.web.config'
$uiLive   = 'C:\inetpub\wwwroot\ui.finocore.net'
$apiLive  = 'C:\inetpub\wwwroot\api.finocore.net'
$appcmd   = "$env:windir\system32\inetsrv\appcmd.exe"
$sqlSrv   = 'localhost\SQLEXPRESS'
$db       = 'finocore_db'
$stamp    = Get-Date -Format 'yyyyMMdd-HHmm'

if (-not (Test-Path (Join-Path $dist 'index.html')))       { throw "No web build at $dist" }
if (-not (Test-Path (Join-Path $publish 'FintechApp.dll'))) { throw "No API publish at $publish" }
if (-not (Test-Path (Join-Path $publish 'web.config')))     { throw "No web.config in the API publish" }
if (-not (Test-Path $patch))                                { throw "No SQL patch at $patch" }
if (-not (Test-Path $uiConfig))                             { throw "No panel web.config at $uiConfig" }
[xml](Get-Content $uiConfig -Raw) | Out-Null   # refuse to ship a malformed web.config (it would 500 the whole panel)
$iis = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\InetStp').MajorVersion
if ($iis -lt 10) { throw "IIS $iis found - the API web.config uses removeServerHeader, which needs IIS 10." }

Write-Host "== 0. Backup" -ForegroundColor Cyan
$bk = "C:\Backups\finocore-$stamp"
New-Item -ItemType Directory -Force "$bk\ui", "$bk\api" | Out-Null
robocopy $uiLive  "$bk\ui"  /E /NFL /NDL /NJH /NP /R:1 /W:1 | Out-Null
robocopy $apiLive "$bk\api" /E /NFL /NDL /NJH /NP /R:1 /W:1 /XD logs Logs | Out-Null
$dbBak = "C:\Backups\finocore-db\finocore_db-before-1116-$stamp.bak"
New-Item -ItemType Directory -Force 'C:\Backups\finocore-db' | Out-Null
sqlcmd -S $sqlSrv -E -C -b -Q "BACKUP DATABASE [$db] TO DISK='$dbBak' WITH COPY_ONLY, INIT" | Select-Object -Last 1
if ($LASTEXITCODE -ne 0) { throw "Database backup failed - nothing was changed." }
Write-Host "   -> $bk  +  $dbBak"

Write-Host "== 1. SQL patch 85" -ForegroundColor Cyan
sqlcmd -S $sqlSrv -E -C -I -b -d $db -i $patch
if ($LASTEXITCODE -ne 0) { throw "SQL patch failed - UI and API were NOT deployed. The database backup is $dbBak." }

Write-Host "== 2. UI -> $uiLive" -ForegroundColor Cyan
robocopy $dist $uiLive /E /NFL /NDL /NJH /NP /R:2 /W:2 /XF config.json app-config.json web.config favicon.ico | Select-Object -Last 4
if ($LASTEXITCODE -ge 8) { throw "robocopy (UI) failed ($LASTEXITCODE)" }
Copy-Item $uiConfig (Join-Path $uiLive 'web.config') -Force
Write-Host "   panel web.config replaced (old one is in $bk\ui)"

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
else {
    foreach ($n in 'X-Content-Type-Options','Content-Security-Policy','Strict-Transport-Security') {
        if ($h.Headers[$n]) { Write-Host "   API $n present" -ForegroundColor Green } else { Write-Warning "API response has no $n header" }
    }
    if ($h.Headers['Server']) { Write-Warning "API still sends Server: $($h.Headers['Server'])" }
}

try {
    $p = Invoke-WebRequest -UseBasicParsing -Uri 'https://finocore.net/' -TimeoutSec 15
    Write-Host "   panel: HTTP $($p.StatusCode)"
    foreach ($n in 'X-Content-Type-Options','X-Frame-Options','Content-Security-Policy-Report-Only') {
        if ($p.Headers[$n]) { Write-Host "   panel $n present" -ForegroundColor Green } else { Write-Warning "panel response has no $n header" }
    }
} catch { Write-Warning "https://finocore.net/ did not load: $($_.Exception.Message). Rollback: Copy-Item $bk\ui\web.config $uiLive\web.config" }

$a = (Get-FileHash (Join-Path $publish 'FintechApp.dll')).Hash
$b = (Get-FileHash (Join-Path $apiLive 'FintechApp.dll')).Hash
if ($a -eq $b) { Write-Host "   FintechApp.dll matches the publish ($a)" -ForegroundColor Green }
else { Write-Warning "FintechApp.dll on the site does NOT match the publish - the API copy did not land." }

$index = Get-Content (Join-Path $uiLive 'index.html') -Raw
$missing = [regex]::Matches($index, '/assets/[^"'' ]+') | ForEach-Object { $_.Value } | Where-Object { -not (Test-Path (Join-Path $uiLive $_.TrimStart('/'))) }
if ($missing) { Write-Warning "index.html points at missing assets: $($missing -join ', ')" } else { Write-Host "   UI assets all present" -ForegroundColor Green }

Write-Host ""
Write-Host "Done. Backup: $bk  /  $dbBak" -ForegroundColor Green
Write-Host "Next: sign in at https://finocore.net (allow location), open the browser console (F12) and click through panel, a receipt print and an invoice preview - any 'Content-Security-Policy' report there must be fixed before the CSP is switched from Report-Only to enforced." -ForegroundColor Yellow
}
finally { Stop-Transcript | Out-Null }
