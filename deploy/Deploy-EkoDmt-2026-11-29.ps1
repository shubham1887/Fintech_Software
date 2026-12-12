<#
    Deploy of 29 Nov 2026: Eko EPS v3 (Fino.EkoApi) + Eko pure-DMT inside the Money Transfer screen.

      - API : Fino.EkoApi library, 4th DMT rail (lowest Sequence wins), EkoDmt/EkoAeps/EkoUpiCash/
              EkoLookup/EkoAdmin controllers, EkoDmt/Mode, and the JsonElement converter fix.
      - UI  : Money Transfer shows the Eko sender-registration card + transfer OTP ONLY when the
              Eko DMT row is the active rail. Otherwise the screen is unchanged.
      - SQL : deploy\optional-seeds\eko_provider_seed.sql (no schema change): 'Eko DMT', 'Eko BBPS',
              'Eko Recharge' providers, the 'EkoDMT' DMT row and the 'Eko Fingpay' AePS row.
              ALL INACTIVE, no keys, Sequence last.

    Live DMT traffic does NOT change: JaiJui stays at Sequence 0.

    Run from an ELEVATED PowerShell on this server:
      powershell -ExecutionPolicy Bypass -File .\deploy\Deploy-EkoDmt-2026-11-29.ps1

    Rollback:
      robocopy <backup>\ui  C:\inetpub\wwwroot\ui.finocore.net  /E
      robocopy <backup>\api C:\inetpub\wwwroot\api.finocore.net /E   (stop/start the app pool around it)
      The seed rows are inactive; delete them in API Providers / DMT Settings / AEPS Setting if unwanted.
#>
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force 'C:\Backups' | Out-Null
Start-Transcript -Path 'C:\Backups\deploy-1129-eko.log' -Append | Out-Null
try {
$root    = Split-Path -Parent $PSScriptRoot
$dist    = Join-Path $root 'Fino_Web\dist'
$apiSrc  = Join-Path $root 'Fino_API'
$seed    = Join-Path $PSScriptRoot 'optional-seeds\eko_provider_seed.sql'
$screen  = Join-Path $root 'Fino_Web\src\pages\dmt\EkoSender.tsx'
$uiLive  = 'C:\inetpub\wwwroot\ui.finocore.net'
$apiLive = 'C:\inetpub\wwwroot\api.finocore.net'
$appcmd  = "$env:windir\System32\inetsrv\appcmd.exe"
$stamp   = Get-Date -Format 'yyyyMMdd-HHmm'
$publish = Join-Path $env:TEMP "fino-api-publish-$stamp"

# ---------------------------------------------------------------- preflight
if (-not (Test-Path $seed)) { throw "Seed missing: $seed" }
if (-not (Test-Path (Join-Path $dist 'index.html'))) { throw "No web build at $dist - run: npm --prefix Fino_Web run build" }
if ((Get-Item (Join-Path $dist 'index.html')).LastWriteTime -lt (Get-Item $screen).LastWriteTime) { throw "Web build is older than the Eko screen - rebuild." }
if (Select-String -Path (Join-Path $dist 'assets\*.js') -Pattern '127\.0\.0\.1:5099' -Quiet) { throw "Web build points at the local test API - rebuild." }
if (-not (Select-String -Path (Join-Path $dist 'assets\*.js') -Pattern 'Eko registration for this sender' -Quiet)) { throw "Web build does not contain the Eko screen - rebuild." }
foreach ($p in @($uiLive, $apiLive)) { if (-not (Test-Path $p)) { throw "Live folder not found: $p" } }

Write-Host "== 0. Check the Eko integration against Eko's documented replies" -ForegroundColor Cyan
& dotnet run --project (Join-Path $root 'tools\verify-eko') --nologo -v q | Select-Object -Last 1
if ($LASTEXITCODE -ne 0) { throw "verify-eko failed - nothing was changed." }

Write-Host "== 1. Backup" -ForegroundColor Cyan
$bk = "C:\Backups\finocore-$stamp"
New-Item -ItemType Directory -Force "$bk\ui", "$bk\api" | Out-Null
robocopy $uiLive  "$bk\ui"  /E /NFL /NDL /NJH /NP /R:1 /W:1 | Out-Null
robocopy $apiLive "$bk\api" /E /NFL /NDL /NJH /NP /R:1 /W:1 /XD logs Logs | Out-Null
Write-Host "   -> $bk"

# SQL BEFORE the API restart: config tables are cached in-process.
Write-Host "== 2. SQL: Eko seed on finocore_db (inactive rows)" -ForegroundColor Cyan
& sqlcmd -S '.\SQLEXPRESS' -E -C -I -b -d finocore_db -i $seed
if ($LASTEXITCODE -ne 0) { throw "Seed failed ($LASTEXITCODE) - nothing else was changed." }

Write-Host "== 3. API: self-contained publish" -ForegroundColor Cyan
& dotnet publish $apiSrc -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:DebugType=none -o $publish --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }
if (-not (Test-Path (Join-Path $publish 'Fino.EkoApi.dll'))) { throw "Fino.EkoApi.dll missing from the publish" }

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
& sqlcmd -S '.\SQLEXPRESS' -E -C -I -W -d finocore_db -Q "SET NOCOUNT ON; SELECT ProviderID, ProviderName, IsActive FROM ProviderMasters WHERE ProviderName LIKE 'Eko%' AND IsDeleted=0; SELECT Name, ProviderCode, IsActive, IsPayoutDMT, Sequence FROM DMTSettings ORDER BY Sequence; SELECT Name, IsActive FROM AEPSSettings WHERE Name='Eko Fingpay'"

Remove-Item -Recurse -Force $publish -ErrorAction SilentlyContinue
Write-Host ""
Write-Host "Done. Backup: $bk  - ask users to Ctrl+F5." -ForegroundColor Green
Write-Host "Live DMT is unchanged - the Eko rows are INACTIVE with no keys; JaiJui keeps routing." -ForegroundColor Yellow
Write-Host "To use Eko: API Providers -> Eko DMT -> Edit (initiator_id|user_code, access_key, developer_key), Active;" -ForegroundColor Yellow
Write-Host "  DMT Settings -> EkoDMT -> Active, Sequence lower than JaiJui's. Then recycle the API app pool." -ForegroundColor Yellow
}
finally { Stop-Transcript | Out-Null }
