<#
    Deploy of 29 Nov 2026 (evening): every "Profit" / "Net Profit" figure net of GST.

      - API : Service-wise Sale, Provider Sale, Provider Daybook and the admin Dashboard now print
              the same net profit as Profit & Loss / Daybook / Income (ReportAnalyticsService
              NetProfitPerTransaction). They used to print AdminCommission - the margin BEFORE GST
              (live all-time: Rs 1,234 shown vs Rs 508 true; recharge is a Rs 429 loss).
      - UI  : Dashboard "Admin Profit" card shows Total before GST / GST effect / Net profit.
      - SQL : none.

    ALSO RIDES ALONG from the working tree (built today, never deployed - live API is 28 Nov 20:42):
      - the 29 Nov client issue list (Deploy-ClientIssueList-2026-11-29.ps1 was never run):
        retailer work-queue strip off, menu trims, DMT beneficiary flags, login lat/long back-fill,
        profile without MPIN, recharge page, Money Transfer flow, Outstanding pages, Fund Reverse,
        header search. Running THIS script makes that one unnecessary.
      - the Eko integration (Fino.EkoApi). Dormant: finocore_db has no Eko provider row.

    Run from an ELEVATED PowerShell on this server:
      powershell -ExecutionPolicy Bypass -File .\deploy\Deploy-NetProfit-2026-11-29.ps1

    Rollback:
      robocopy <backup>\ui  C:\inetpub\wwwroot\ui.finocore.net  /E
      robocopy <backup>\api C:\inetpub\wwwroot\api.finocore.net /E   (stop/start the app pool around it)
#>
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force 'C:\Backups' | Out-Null
Start-Transcript -Path 'C:\Backups\deploy-1129-net-profit.log' -Append | Out-Null
try {
$root    = Split-Path -Parent $PSScriptRoot
$dist    = Join-Path $root 'Fino_Web\dist'
$apiSrc  = Join-Path $root 'Fino_API'
$newest  = Join-Path $root 'Fino_Web\src\pages\DashboardPage.tsx'
$uiLive  = 'C:\inetpub\wwwroot\ui.finocore.net'
$apiLive = 'C:\inetpub\wwwroot\api.finocore.net'
$appcmd  = "$env:windir\System32\inetsrv\appcmd.exe"
$stamp   = Get-Date -Format 'yyyyMMdd-HHmm'
$publish = Join-Path $env:TEMP "fino-api-publish-$stamp"

# ---------------------------------------------------------------- preflight
if (-not (Test-Path (Join-Path $dist 'index.html'))) { throw "No web build at $dist - run: npm --prefix Fino_Web run build" }
if ((Get-Item (Join-Path $dist 'index.html')).LastWriteTime -lt (Get-Item $newest).LastWriteTime) {
    throw "The web build is older than the dashboard change - run: npm --prefix Fino_Web run build"
}
if (Select-String -Path (Join-Path $dist 'assets\*.js') -Pattern '127\.0\.0\.1:5099' -Quiet) {
    throw "The web build in $dist points at the local test API. Rebuild with: npm --prefix Fino_Web run build"
}
if (-not (Select-String -Path (Join-Path $dist 'assets\*.js') -Pattern 'AdminNetProfit' -Quiet)) {
    throw "The web build in $dist does not contain the net-profit dashboard change. Rebuild with: npm --prefix Fino_Web run build"
}
foreach ($p in @($uiLive, $apiLive)) { if (-not (Test-Path $p)) { throw "Live folder not found: $p" } }

Write-Host "== 1. Backup" -ForegroundColor Cyan
$bk = "C:\Backups\finocore-$stamp"
New-Item -ItemType Directory -Force "$bk\ui", "$bk\api" | Out-Null
robocopy $uiLive  "$bk\ui"  /E /NFL /NDL /NJH /NP /R:1 /W:1 | Out-Null
robocopy $apiLive "$bk\api" /E /NFL /NDL /NJH /NP /R:1 /W:1 /XD logs Logs | Out-Null
Write-Host "   -> $bk"

Write-Host "== 2. API: self-contained publish" -ForegroundColor Cyan
& dotnet publish $apiSrc -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:DebugType=none -o $publish --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed - nothing on the live sites was changed." }
foreach ($dll in 'FintechApp.dll', 'Fino.EkoApi.dll', 'Fino.RabiPayApi.dll') {
    if (-not (Test-Path (Join-Path $publish $dll))) { throw "$dll missing from the publish" }
}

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

Remove-Item -Recurse -Force $publish -ErrorAction SilentlyContinue
Write-Host ""
Write-Host "Done. Backup: $bk" -ForegroundColor Green
Write-Host "Check: Dashboard 'Admin Profit' card and Service-wise Sale 'Net Profit' should now match Profit & Loss for the same dates." -ForegroundColor Yellow
Write-Host "Ask users to refresh once (Ctrl+F5) so the new panel loads." -ForegroundColor Yellow
}
finally { Stop-Transcript | Out-Null }
