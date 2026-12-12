<#
    27 Nov 2026: Recharge Exchange reply rules - read every field from SUCCESS, FAIL and PENDING.

    The first cut read the operator id / their referenceid only from SUCCESS and the balance from
    nothing. SUCCESS, FAIL and PENDING answer in the same shape, so all of them now read
    optransid, referenceid, message and balance. SQL only - no build, no file copy.

    Re-runs the (idempotent) seed on finocore_db, then recycles the API app pool, because response
    rules are cached in-process and a row changed in SQL is not seen until the recycle.

    Run from an ELEVATED PowerShell on this server:
      powershell -ExecutionPolicy Bypass -File .\deploy\Update-RechargeExchangeRules-2026-11-27.ps1
#>
$ErrorActionPreference = 'Stop'
$root   = Split-Path -Parent $PSScriptRoot
$seed   = Join-Path $PSScriptRoot 'optional-seeds\recharge_exchange_provider_seed.sql'
$appcmd = "$env:windir\System32\inetsrv\appcmd.exe"

Write-Host "== 0. Check the rules against the documented replies" -ForegroundColor Cyan
& dotnet run --project (Join-Path $root 'tools\verify-recharge-exchange') --nologo -v q | Select-Object -Last 1
if ($LASTEXITCODE -ne 0) { throw "verify-recharge-exchange failed - nothing was changed." }

Write-Host "== 1. SQL: seed (updates the first-cut rule rows)" -ForegroundColor Cyan
& sqlcmd -S '.\SQLEXPRESS' -E -C -I -b -d finocore_db -i $seed
if ($LASTEXITCODE -ne 0) { throw "Seed failed ($LASTEXITCODE)." }

Write-Host "== 2. Recycle the API so the cached rules are re-read" -ForegroundColor Cyan
& $appcmd recycle apppool /apppool.name:'api.finocore.net' | Out-Null
$ok = $false
for ($i = 0; $i -lt 30 -and -not $ok; $i++) {
    Start-Sleep -Seconds 2
    try { $h = Invoke-WebRequest 'https://api.finocore.net/health' -UseBasicParsing -TimeoutSec 10; $ok = $h.Content -match '"ok"' } catch { }
}
if ($ok) { Write-Host "   API healthy" -ForegroundColor Green } else { Write-Warning "API health did not answer ok within 60s - check https://api.finocore.net/health" }

Write-Host "== 3. Rules now on live" -ForegroundColor Cyan
& sqlcmd -S '.\SQLEXPRESS' -E -C -I -W -d finocore_db -Q "SET NOCOUNT ON; SELECT r.Type, r.Status, r.TextMustexits, LEFT(r.Response, 60) AS Template FROM ProviderResponseMasters r JOIN ProviderMasters p ON p.ProviderID = r.ProviderID WHERE p.ProviderName = 'Recharge Exchange' AND p.IsDeleted = 0 AND r.IsDeleted = 0 ORDER BY r.Type, r.Status"
