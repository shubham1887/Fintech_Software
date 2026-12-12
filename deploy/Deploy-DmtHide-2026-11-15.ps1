<#
    Deploy of 15 Nov 2026: the DMT name disappears from the app while the DMT wallet is switched off
    (menu for every role incl. admin, admin dashboard, Transactions filter, "DMT Bal" column, /dmt),
    and "money transfer" is removed from the login page text.

    No SQL patch. Run from an elevated PowerShell on this server:
      powershell -ExecutionPolicy Bypass -File .\deploy\Deploy-DmtHide-2026-11-15.ps1

    Steps:
      0. Backup : UI + API folders -> C:\Backups\finocore-<stamp>
      1. UI     : Fino_Web\dist -> C:\inetpub\wwwroot\ui.finocore.net (keeps config.json etc.)
      2. Login  : "money transfer" taken out of loginSubtext in both live config.json files
      3. API    : stop pool -> copy deploy\publish-api-finocore -> start pool -> /health -> DLL hash
#>
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force 'C:\Backups' | Out-Null
Start-Transcript -Path 'C:\Backups\deploy-1115-dmthide.log' -Append | Out-Null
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

Write-Host "== 0. Backup" -ForegroundColor Cyan
$bk = "C:\Backups\finocore-$stamp"
New-Item -ItemType Directory -Force "$bk\ui", "$bk\api" | Out-Null
robocopy $uiLive  "$bk\ui"  /E /NFL /NDL /NJH /NP /R:1 /W:1 | Out-Null
if ($LASTEXITCODE -ge 8) { throw "UI backup failed ($LASTEXITCODE) - nothing was changed." }
robocopy $apiLive "$bk\api" /E /NFL /NDL /NJH /NP /R:1 /W:1 /XD logs Logs | Out-Null
if ($LASTEXITCODE -ge 8) { throw "API backup failed ($LASTEXITCODE) - nothing was changed." }
Write-Host "   -> $bk"

Write-Host "== 1. UI -> $uiLive" -ForegroundColor Cyan
robocopy $dist $uiLive /E /NFL /NDL /NJH /NP /R:2 /W:2 /XF config.json app-config.json web.config favicon.ico | Select-Object -Last 4
if ($LASTEXITCODE -ge 8) { throw "robocopy (UI) failed ($LASTEXITCODE)" }

Write-Host "== 2. Login text" -ForegroundColor Cyan
$utf8 = New-Object System.Text.UTF8Encoding($false)
foreach ($f in @("$uiLive\config.json", "$apiLive\wwwroot\panel\config.json")) {
    if (-not (Test-Path $f)) { Write-Host "   skip (not found): $f"; continue }
    $t = [System.IO.File]::ReadAllText($f)
    $n = $t -replace 'Recharges, money transfer, AEPS,', 'Recharges, AEPS, bill payments,'
    if ($n -ne $t) { [System.IO.File]::WriteAllText($f, $n, $utf8); Write-Host "   updated: $f" } else { Write-Host "   already clean: $f" }
}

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
Write-Host "Done. Backup: $bk" -ForegroundColor Green
}
finally { Stop-Transcript | Out-Null }
