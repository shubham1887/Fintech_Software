<#
    Deploy of 24 Nov 2026: the work-queue strip shows pending transactions per service.

    Live (17 Nov build) counted only Recharge and DMT, so a pending bill payment left the strip
    reading "All clear". This build counts every service kind (Recharge, DMT, Bill Payment, Payout,
    AEPS, Micro ATM, Cash Deposit), always shows a named chip for each kind the install sells
    (zero included), and links each chip to the pending queue that settles it.

    Run from an elevated PowerShell on this server:
      powershell -ExecutionPolicy Bypass -File .\deploy\Deploy-WorkQueue-2026-11-24.ps1

    Steps:
      0. Backup : UI + API folders -> C:\Backups\finocore-<stamp>   (no SQL changes in this deploy)
      1. UI     : Fino_Web\dist -> ui.finocore.net (keeps config.json, app-config.json, web.config)
      2. API    : stop pool -> copy deploy\publish-api-finocore -> start -> /health -> DLL hash

    Rides along from the working tree (changed since the 17 Nov build): MenuService.cs,
    TransactionMasterRepository, TopNav.tsx, Topbar.tsx, MessageSettingScreen.tsx.

    Rollback: robocopy the two folders back from the backup printed at the end (/E).
#>
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force 'C:\Backups' | Out-Null
Start-Transcript -Path 'C:\Backups\deploy-1124-workqueue.log' -Append | Out-Null
try {
$root    = Split-Path -Parent $PSScriptRoot
$dist    = Join-Path $root 'Fino_Web\dist'
$publish = Join-Path $root 'deploy\publish-api-finocore'
$uiLive  = 'C:\inetpub\wwwroot\ui.finocore.net'
$apiLive = 'C:\inetpub\wwwroot\api.finocore.net'
$appcmd  = "$env:windir\system32\inetsrv\appcmd.exe"
$stamp   = Get-Date -Format 'yyyyMMdd-HHmm'

if (-not (Test-Path (Join-Path $dist 'index.html')))       { throw "No web build at $dist" }
if (-not (Test-Path (Join-Path $publish 'FintechApp.dll'))) { throw "No API publish at $publish" }
# A dist built against a local test API must never reach live.
if (Select-String -Path (Join-Path $dist 'assets\*.js') -Pattern '127\.0\.0\.1:5099' -Quiet) {
    throw "The web build in $dist points at the local test API. Rebuild with: npm --prefix Fino_Web run build"
}

Write-Host "== 0. Backup" -ForegroundColor Cyan
$bk = "C:\Backups\finocore-$stamp"
New-Item -ItemType Directory -Force "$bk\ui", "$bk\api" | Out-Null
robocopy $uiLive  "$bk\ui"  /E /NFL /NDL /NJH /NP /R:1 /W:1 | Out-Null
robocopy $apiLive "$bk\api" /E /NFL /NDL /NJH /NP /R:1 /W:1 /XD logs Logs | Out-Null
Write-Host "   -> $bk"

Write-Host "== 1. UI -> $uiLive" -ForegroundColor Cyan
robocopy $dist $uiLive /E /NFL /NDL /NJH /NP /R:2 /W:2 /XF config.json app-config.json web.config favicon.ico | Select-Object -Last 4
if ($LASTEXITCODE -ge 8) { throw "robocopy (UI) failed ($LASTEXITCODE)" }

Write-Host "== 2. API -> $apiLive" -ForegroundColor Cyan
& $appcmd stop apppool /apppool.name:"api.finocore.net"
Start-Sleep -Seconds 3
robocopy $publish $apiLive /E /NFL /NDL /NJH /NP /R:5 /W:3 /XF appsettings.Production.json appsettings.Development.json fcm-service-account.json version.json /XD wwwroot Logs logs | Select-Object -Last 4
$rc = $LASTEXITCODE
& $appcmd start apppool /apppool.name:"api.finocore.net"
if ($rc -ge 8) { throw "robocopy (API) failed ($rc) - pool restarted on the old files" }

Write-Host "== 3. Checks" -ForegroundColor Cyan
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
Write-Host "Done. Backup: $bk" -ForegroundColor Green
Write-Host "Next: sign in at https://finocore.net - the strip above every page should read Recharge / DMT / Bill Payment 1 / Payout ..." -ForegroundColor Yellow
}
finally { Stop-Transcript | Out-Null }
