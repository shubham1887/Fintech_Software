<#
    Deploy of 27 Nov 2026: Robotic Exchange recharge provider + the recharge circle.

      - SQL   : deploy\optional-seeds\robotic_exchange_provider_seed.sql on finocore_db
                (provider row INACTIVE with no credentials, 5 endpoints, 19 response rules,
                 9 operator codes, switching rows appended LAST - live routing does not change)
      - API   : the circle reaches the gateway (RechargeRequest.Circle -> TransactionMaster.Circle
                -> [Circle] placeholder, with [Circle|50] fallback); OPNINGBAL/CLOSINGBAL read
      - UI    : the recharge screen sends the detected / picked circle with the recharge

    Run from an ELEVATED PowerShell on this server:
      powershell -ExecutionPolicy Bypass -File .\deploy\Deploy-RoboticExchange-2026-11-27.ps1

    Then, in the panel (not done by this script - the credentials are the client's):
      API Providers -> Robotic Exchange -> Edit: Login ID = Apimember_id (4091), API token = Api_password,
      Active = on. Whitelist this server's IP with Robotic. Move it up in Provider Routing when wanted.

    Rollback:
      robocopy <backup>\ui  C:\inetpub\wwwroot\ui.finocore.net  /E
      robocopy <backup>\api C:\inetpub\wwwroot\api.finocore.net /E   (stop/start the app pool around it)
      The seed rows are inactive until credentials are set; to remove them, delete the
      'Robotic Exchange' provider in API Providers.
#>
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force 'C:\Backups' | Out-Null
Start-Transcript -Path 'C:\Backups\deploy-1127-robotic-exchange.log' -Append | Out-Null
try {
$root    = Split-Path -Parent $PSScriptRoot
$dist    = Join-Path $root 'Fino_Web\dist'
$apiSrc  = Join-Path $root 'Fino_API'
$seed    = Join-Path $PSScriptRoot 'optional-seeds\robotic_exchange_provider_seed.sql'
$page    = Join-Path $root 'Fino_Web\src\pages\RechargePage.tsx'
$uiLive  = 'C:\inetpub\wwwroot\ui.finocore.net'
$apiLive = 'C:\inetpub\wwwroot\api.finocore.net'
$appcmd  = "$env:windir\System32\inetsrv\appcmd.exe"
$stamp   = Get-Date -Format 'yyyyMMdd-HHmm'
$publish = Join-Path $env:TEMP "fino-api-publish-$stamp"

# ---------------------------------------------------------------- preflight
if (-not (Test-Path $seed)) { throw "Seed missing: $seed" }
if (-not (Test-Path (Join-Path $dist 'index.html'))) { throw "No web build at $dist - run: npm --prefix Fino_Web run build" }
if ((Get-Item (Join-Path $dist 'index.html')).LastWriteTime -lt (Get-Item $page).LastWriteTime) {
    throw "The web build is older than the recharge screen change - run: npm --prefix Fino_Web run build"
}
if (Select-String -Path (Join-Path $dist 'assets\*.js') -Pattern '127\.0\.0\.1:5099' -Quiet) {
    throw "The web build in $dist points at the local test API. Rebuild with: npm --prefix Fino_Web run build"
}
foreach ($p in @($uiLive, $apiLive)) { if (-not (Test-Path $p)) { throw "Live folder not found: $p" } }

Write-Host "== 0. Check the response rules against Robotic's documented replies" -ForegroundColor Cyan
& dotnet run --project (Join-Path $root 'tools\verify-robotic-exchange') --nologo -v q | Select-Object -Last 1
if ($LASTEXITCODE -ne 0) { throw "verify-robotic-exchange failed - nothing was changed." }

Write-Host "== 1. Backup" -ForegroundColor Cyan
$bk = "C:\Backups\finocore-$stamp"
New-Item -ItemType Directory -Force "$bk\ui", "$bk\api" | Out-Null
robocopy $uiLive  "$bk\ui"  /E /NFL /NDL /NJH /NP /R:1 /W:1 | Out-Null
robocopy $apiLive "$bk\api" /E /NFL /NDL /NJH /NP /R:1 /W:1 /XD logs Logs | Out-Null
Write-Host "   -> $bk"

# SQL BEFORE the API restart: config tables are cached in-process, so rows written after the
# restart would stay invisible until the next recycle.
Write-Host "== 2. SQL: Robotic Exchange seed on finocore_db" -ForegroundColor Cyan
& sqlcmd -S '.\SQLEXPRESS' -E -C -I -b -d finocore_db -i $seed
if ($LASTEXITCODE -ne 0) { throw "Seed failed ($LASTEXITCODE) - nothing else was changed." }

Write-Host "== 3. API: self-contained publish" -ForegroundColor Cyan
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

Write-Host "== 4. UI -> $uiLive" -ForegroundColor Cyan
robocopy $dist $uiLive /E /NFL /NDL /NJH /NP /R:2 /W:2 /XF config.json app-config.json web.config favicon.ico /XD app | Select-Object -Last 4
if ($LASTEXITCODE -ge 8) { throw "robocopy (UI) failed ($LASTEXITCODE)" }
$index = Get-Content (Join-Path $uiLive 'index.html') -Raw
$missing = [regex]::Matches($index, '/assets/[^"'' ]+') | ForEach-Object { $_.Value } | Where-Object { -not (Test-Path (Join-Path $uiLive $_.TrimStart('/'))) }
if ($missing) { Write-Warning "index.html points at missing assets: $($missing -join ', ')" } else { Write-Host "   UI assets all present" -ForegroundColor Green }

Write-Host "== 5. What landed" -ForegroundColor Cyan
& sqlcmd -S '.\SQLEXPRESS' -E -C -I -W -d finocore_db -Q "SET NOCOUNT ON; SELECT p.ProviderName, p.IsActive, (SELECT COUNT(*) FROM ProviderDetails d WHERE d.ProviderID=p.ProviderID AND d.IsDeleted=0) Endpoints, (SELECT COUNT(*) FROM ProviderResponseMasters r WHERE r.ProviderID=p.ProviderID AND r.IsDeleted=0) Rules, (SELECT COUNT(*) FROM ProviderConfigurations c WHERE c.ProviderID=p.ProviderID AND c.IsDeleted=0) Operators FROM ProviderMasters p WHERE p.ProviderName='Robotic Exchange' AND p.IsDeleted=0"

Remove-Item -Recurse -Force $publish -ErrorAction SilentlyContinue
Write-Host ""
Write-Host "Done. Backup: $bk" -ForegroundColor Green
Write-Host "Next (panel): API Providers -> Robotic Exchange -> Edit -> Login ID 4091, API token = Api_password, Active." -ForegroundColor Yellow
Write-Host "Then whitelist this server's IP with Robotic, press the balance-refresh icon on the row, and do one Rs 10 recharge." -ForegroundColor Yellow
}
finally { Stop-Transcript | Out-Null }
