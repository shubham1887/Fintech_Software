<#
    Deploy of 12 Dec 2026: admin GST report restricted to admin / support (API only).

      - Tax/SelectGSTDetailReportForAdmin returned every user's GST and commission for the month to ANY
        signed-in user. Now Admin and Support get the report; every other role gets "You don't have
        permission". UserTypeID comes from KeyData, which JwtAuthorization checks against the token.
      - Verified on FinoTest_PerfAgg with tools/verify-dashboard-aggregates (taxcheck): 7 roles x 2 targets
        through the real controller.

    Run from an ELEVATED PowerShell on this server:
      powershell -ExecutionPolicy Bypass -File .\deploy\Deploy-GstAdminOnly-2026-12-12.ps1

    Rollback:
      robocopy <backup>\api C:\inetpub\wwwroot\api.finocore.net /E   (stop/start the app pool around it)
#>
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force 'C:\Backups' | Out-Null
Start-Transcript -Path 'C:\Backups\deploy-1212-gstadminonly.log' -Append | Out-Null
try {
$root    = Split-Path -Parent $PSScriptRoot
$apiSrc  = Join-Path $root 'Fino_API'
$apiLive = 'C:\inetpub\wwwroot\api.finocore.net'
$pool    = 'api.finocore.net'
$appcmd  = "$env:windir\System32\inetsrv\appcmd.exe"
$stamp   = Get-Date -Format 'yyyyMMdd-HHmm'
$publish = Join-Path $env:TEMP "fino-api-publish-$stamp"

if (-not (Test-Path $apiLive)) { throw "Live folder not found: $apiLive" }
if (-not (Select-String -Path (Join-Path $apiSrc 'Repositories\FundTransactionRepository.cs') -Pattern 'GetPendingRaisedCount' -Quiet)) { throw "Source does not contain the uncache change." }

Write-Host "== 1. API: self-contained publish" -ForegroundColor Cyan
& dotnet publish $apiSrc -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:DebugType=none -o $publish --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed - nothing on the site was changed." }

Write-Host "== 2. Backup API" -ForegroundColor Cyan
$bk = "C:\Backups\finocore-gstadminonly-$stamp"
New-Item -ItemType Directory -Force "$bk\api" | Out-Null
robocopy $apiLive "$bk\api" /E /NFL /NDL /NJH /NP /R:1 /W:1 /XD logs Logs whatsapp-bridge | Out-Null
if ($LASTEXITCODE -ge 8) { throw "API backup failed ($LASTEXITCODE)" }
Write-Host "   -> $bk"

Write-Host "== 3. Swap API files (app pool stopped)" -ForegroundColor Cyan
& $appcmd stop apppool /apppool.name:$pool | Out-Null
Start-Sleep -Seconds 6
Get-CimInstance Win32_Process -Filter "Name='node.exe'" |
    Where-Object { $_.CommandLine -and $_.CommandLine -like "*$apiLive\whatsapp-bridge*" } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
robocopy $publish $apiLive /E /NFL /NDL /NJH /NP /R:3 /W:2 `
    /XF appsettings.Production.json fcm-service-account.json version.json /XD logs Logs | Select-Object -Last 4
$rc = $LASTEXITCODE
& $appcmd start apppool /apppool.name:$pool | Out-Null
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

Write-Host "Done. Backup: $bk" -ForegroundColor Green
}
finally { Stop-Transcript | Out-Null }
