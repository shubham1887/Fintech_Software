<#
    Deploy of 27 Nov 2026: Recharge Exchange recharge provider.

      - SQL : deploy\optional-seeds\recharge_exchange_provider_seed.sql on finocore_db
              (provider row INACTIVE with no credentials + a callback key, 5 endpoints,
               11 response rules, 9 operator codes, switching rows appended LAST)
      - API : the generic callback parser accepts "yourtransid" (their push names our id so);
              complaint URLs can read a field of the stored provider reply: [REPLY:referenceid];
              "complainid" is read back as the complaint number

    Run from an ELEVATED PowerShell on this server:
      powershell -ExecutionPolicy Bypass -File .\deploy\Deploy-RechargeExchange-2026-11-27.ps1

    Rollback:
      robocopy <backup>\api C:\inetpub\wwwroot\api.finocore.net /E   (stop/start the app pool around it)
      The seed rows are inactive until credentials are set.
#>
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force 'C:\Backups' | Out-Null
Start-Transcript -Path 'C:\Backups\deploy-1127-recharge-exchange.log' -Append | Out-Null
try {
$root    = Split-Path -Parent $PSScriptRoot
$apiSrc  = Join-Path $root 'Fino_API'
$seed    = Join-Path $PSScriptRoot 'optional-seeds\recharge_exchange_provider_seed.sql'
$apiLive = 'C:\inetpub\wwwroot\api.finocore.net'
$appcmd  = "$env:windir\System32\inetsrv\appcmd.exe"
$stamp   = Get-Date -Format 'yyyyMMdd-HHmm'
$publish = Join-Path $env:TEMP "fino-api-publish-$stamp"

# ---------------------------------------------------------------- preflight
if (-not (Test-Path $seed)) { throw "Seed missing: $seed" }
if (-not (Test-Path $apiLive)) { throw "Live folder not found: $apiLive" }

Write-Host "== 0. Check the response rules against Recharge Exchange documented replies" -ForegroundColor Cyan
& dotnet run --project (Join-Path $root 'tools\verify-recharge-exchange') --nologo -v q | Select-Object -Last 1
if ($LASTEXITCODE -ne 0) { throw "verify-recharge-exchange failed - nothing was changed." }

Write-Host "== 1. Backup" -ForegroundColor Cyan
$bk = "C:\Backups\finocore-$stamp"
New-Item -ItemType Directory -Force "$bk\api" | Out-Null
robocopy $apiLive "$bk\api" /E /NFL /NDL /NJH /NP /R:1 /W:1 /XD logs Logs | Out-Null
Write-Host "   -> $bk"

# SQL BEFORE the API restart: config tables are cached in-process, so rows written after the
# restart would stay invisible until the next recycle.
Write-Host "== 2. SQL: Recharge Exchange seed on finocore_db" -ForegroundColor Cyan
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

Write-Host "== 4. What landed" -ForegroundColor Cyan
& sqlcmd -S '.\SQLEXPRESS' -E -C -I -W -d finocore_db -Q "SET NOCOUNT ON; SELECT p.ProviderName, p.IsActive, (SELECT COUNT(*) FROM ProviderDetails d WHERE d.ProviderID=p.ProviderID AND d.IsDeleted=0) Endpoints, (SELECT COUNT(*) FROM ProviderResponseMasters r WHERE r.ProviderID=p.ProviderID AND r.IsDeleted=0) Rules, (SELECT COUNT(*) FROM ProviderConfigurations c WHERE c.ProviderID=p.ProviderID AND c.IsDeleted=0) Operators FROM ProviderMasters p WHERE p.ProviderName='Recharge Exchange' AND p.IsDeleted=0"

Remove-Item -Recurse -Force $publish -ErrorAction SilentlyContinue
Write-Host ""
Write-Host "Done. Backup: $bk" -ForegroundColor Green
Write-Host "Next (panel): API Providers -> Recharge Exchange -> Edit -> Login ID = userid, API token = token, Active." -ForegroundColor Yellow
Write-Host "Give Recharge Exchange the callback URL printed by the seed above (https://api.finocore.net/api/Callback/p/<key>)." -ForegroundColor Yellow
Write-Host "Never use Resend on a Recharge Exchange transaction - it repeats the same transid." -ForegroundColor Yellow
}
finally { Stop-Transcript | Out-Null }
