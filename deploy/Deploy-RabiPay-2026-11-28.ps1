<#
    Deploy of 28 Nov 2026: RabiPay payout-as-DMT provider (api.rabipay.in).

      - API   : Fino.RabiPayApi library + RabiPay DMT rail (lowest Sequence wins across
                JaiJui / Nexmint / RabiPay), RabiPay webhook parser, balance button
      - UI    : API Providers shows RabiPay's credential labels; DMT Settings hint
      - SQL   : deploy\optional-seeds\rabipay_provider_seed.sql on finocore_db
                ('RabiPay Payout' provider + 'RabiPayPayout' DMT row, BOTH INACTIVE, Sequence last)
      - Keys  : optional step 5 - YOU type client_id / client_secret / webhook jwt_secret at a
                hidden prompt. They go straight into the provider row, never into a file or log,
                and the row is pointed at RabiPay's SANDBOX. Then the sandbox probe runs.

    Live DMT traffic does NOT change: the RabiPay DMT row stays inactive and JaiJui keeps routing.

    Run from an ELEVATED PowerShell on this server:
      powershell -ExecutionPolicy Bypass -File .\deploy\Deploy-RabiPay-2026-11-28.ps1

    Rollback:
      robocopy <backup>\ui  C:\inetpub\wwwroot\ui.finocore.net  /E
      robocopy <backup>\api C:\inetpub\wwwroot\api.finocore.net /E   (stop/start the app pool around it)
      The seed rows are inactive; to remove them delete 'RabiPay Payout' in API Providers.
#>
param([switch]$SkipKeys)   # -SkipKeys: deploy + seed only, no credential prompt
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force 'C:\Backups' | Out-Null
# The transcript never sees the keys: they are read with -AsSecureString and only ever passed as
# SQL parameters / child-process environment.
Start-Transcript -Path 'C:\Backups\deploy-1128-rabipay.log' -Append | Out-Null
try {
$root    = Split-Path -Parent $PSScriptRoot
$dist    = Join-Path $root 'Fino_Web\dist'
$apiSrc  = Join-Path $root 'Fino_API'
$seed    = Join-Path $PSScriptRoot 'optional-seeds\rabipay_provider_seed.sql'
$screen  = Join-Path $root 'Fino_Web\src\screens\ProviderHubScreen.tsx'
$uiLive  = 'C:\inetpub\wwwroot\ui.finocore.net'
$apiLive = 'C:\inetpub\wwwroot\api.finocore.net'
$appcmd  = "$env:windir\System32\inetsrv\appcmd.exe"
$stamp   = Get-Date -Format 'yyyyMMdd-HHmm'
$publish = Join-Path $env:TEMP "fino-api-publish-$stamp"
$conn    = 'Server=.\SQLEXPRESS;Database=finocore_db;Trusted_Connection=True;TrustServerCertificate=True;Encrypt=False;'

# ---------------------------------------------------------------- preflight
if (-not (Test-Path $seed)) { throw "Seed missing: $seed" }
if (-not (Test-Path (Join-Path $dist 'index.html'))) { throw "No web build at $dist - run: npm --prefix Fino_Web run build" }
if ((Get-Item (Join-Path $dist 'index.html')).LastWriteTime -lt (Get-Item $screen).LastWriteTime) {
    throw "The web build is older than the API Providers screen change - run: npm --prefix Fino_Web run build"
}
if (Select-String -Path (Join-Path $dist 'assets\*.js') -Pattern '127\.0\.0\.1:5099' -Quiet) {
    throw "The web build in $dist points at the local test API. Rebuild with: npm --prefix Fino_Web run build"
}
foreach ($p in @($uiLive, $apiLive)) { if (-not (Test-Path $p)) { throw "Live folder not found: $p" } }

Write-Host "== 0. Check the RabiPay integration against RabiPay's documented replies" -ForegroundColor Cyan
& dotnet run --project (Join-Path $root 'tools\verify-rabipay-payout') --nologo -v q | Select-Object -Last 1
if ($LASTEXITCODE -ne 0) { throw "verify-rabipay-payout failed - nothing was changed." }

Write-Host "== 1. Backup" -ForegroundColor Cyan
$bk = "C:\Backups\finocore-$stamp"
New-Item -ItemType Directory -Force "$bk\ui", "$bk\api" | Out-Null
robocopy $uiLive  "$bk\ui"  /E /NFL /NDL /NJH /NP /R:1 /W:1 | Out-Null
robocopy $apiLive "$bk\api" /E /NFL /NDL /NJH /NP /R:1 /W:1 /XD logs Logs | Out-Null
Write-Host "   -> $bk"

# SQL BEFORE the API restart: config tables are cached in-process.
Write-Host "== 2. SQL: RabiPay seed on finocore_db" -ForegroundColor Cyan
& sqlcmd -S '.\SQLEXPRESS' -E -C -I -b -d finocore_db -i $seed
if ($LASTEXITCODE -ne 0) { throw "Seed failed ($LASTEXITCODE) - nothing else was changed." }

Write-Host "== 3. API: self-contained publish" -ForegroundColor Cyan
& dotnet publish $apiSrc -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:DebugType=none -o $publish --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }
if (-not (Test-Path (Join-Path $publish 'Fino.RabiPayApi.dll'))) { throw "Fino.RabiPayApi.dll missing from the publish" }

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

# ---------------------------------------------------------------- 5. keys (optional)
Write-Host "== 5. RabiPay credentials (optional - Enter on a blank client_id skips this)" -ForegroundColor Cyan
$clientId = if ($SkipKeys) { '' } else { (Read-Host '   client_id').Trim() }
if ($clientId.Length -gt 0) {
    $plain = { param($s) [Runtime.InteropServices.Marshal]::PtrToStringBSTR([Runtime.InteropServices.Marshal]::SecureStringToBSTR($s)) }
    $secret  = (& $plain (Read-Host '   client_secret (hidden)' -AsSecureString)).Trim()
    $webhook = (& $plain (Read-Host '   webhook jwt_secret from RabiPay Developer Settings (hidden, Enter if not set yet)' -AsSecureString)).Trim()
    if ($secret.Length -eq 0) { throw "client_secret was blank - provider left unchanged." }

    # Parameterised: the secrets never appear in a command line, a SQL text or this transcript.
    # The row points at the SANDBOX; the DMT row stays inactive, so no retailer transfer reaches it.
    $cn = New-Object System.Data.SqlClient.SqlConnection $conn
    $cn.Open()
    $cmd = $cn.CreateCommand()
    $cmd.CommandText = @"
UPDATE dbo.ProviderMasters
   SET LoginID = @id, Token = @secret, ProviderUniqueID = @hook,
       ProviderUrl = 'https://api.rabipay.in/api/v1/gateway/sandbox',
       IsActive = 1, UpdatedateTime = SYSUTCDATETIME()
 WHERE ProviderName = 'RabiPay Payout' AND IsDeleted = 0;
"@
    [void]$cmd.Parameters.AddWithValue('@id', $clientId)
    [void]$cmd.Parameters.AddWithValue('@secret', $secret)
    [void]$cmd.Parameters.AddWithValue('@hook', $webhook)
    $n = $cmd.ExecuteNonQuery()
    $cn.Close()
    if ($n -ne 1) { throw "Expected to update 1 'RabiPay Payout' row, updated $n." }
    Write-Host "   Credentials saved on 'RabiPay Payout' (sandbox URL, provider active, DMT row still inactive)" -ForegroundColor Green

    # Provider rows are cached in-process; recycle so the panel's balance button sees the keys.
    & $appcmd recycle apppool /apppool.name:'api.finocore.net' | Out-Null

    Write-Host "== 6. Sandbox probe (balance + 4 test payouts, no real money)" -ForegroundColor Cyan
    $env:RABIPAY_CLIENT_ID = $clientId; $env:RABIPAY_CLIENT_SECRET = $secret
    try { & dotnet run --project (Join-Path $root 'tools\probe-rabipay-sandbox') --nologo -v q }
    finally { Remove-Item Env:RABIPAY_CLIENT_ID, Env:RABIPAY_CLIENT_SECRET -ErrorAction SilentlyContinue }
    $secret = $null; $webhook = $null
}
else { Write-Host "   skipped - fill them later in API Providers -> RabiPay Payout -> Edit" }

Write-Host "== 7. What landed" -ForegroundColor Cyan
& sqlcmd -S '.\SQLEXPRESS' -E -C -I -W -d finocore_db -Q "SET NOCOUNT ON; SELECT ProviderID, ProviderName, IsActive, CASE WHEN LEN(LoginID)>0 THEN 'set' ELSE 'blank' END client_id, CASE WHEN LEN(Token)>0 THEN 'set' ELSE 'blank' END client_secret, CASE WHEN LEN(ProviderUniqueID)>0 THEN 'set' ELSE 'blank' END webhook_secret, ProviderUrl FROM ProviderMasters WHERE ProviderName='RabiPay Payout' AND IsDeleted=0; SELECT Name, ProviderCode, IsActive, IsPayoutDMT, Sequence FROM DMTSettings ORDER BY Sequence"

Remove-Item -Recurse -Force $publish -ErrorAction SilentlyContinue
Write-Host ""
Write-Host "Done. Backup: $bk" -ForegroundColor Green
if ($clientId.Length -gt 0) { Write-Host "Live DMT is unchanged - the RabiPay DMT row is INACTIVE and its provider points at the SANDBOX." -ForegroundColor Yellow }
else { Write-Host "Live DMT is unchanged - the RabiPay rows are INACTIVE with no keys. When adding keys in the panel, set Base URL to https://api.rabipay.in/api/v1/gateway/sandbox first." -ForegroundColor Yellow }
Write-Host "To go live later: API Providers -> RabiPay Payout -> Edit -> clear Base URL;" -ForegroundColor Yellow
Write-Host "  DMT Settings -> RabiPayPayout -> Active, Payout DMT ticked, Sequence lower than JaiJui's (or move JaiJui's up)." -ForegroundColor Yellow
Write-Host "  NEVER activate the DMT row while Base URL still ends in /sandbox - retailers would be debited and nothing paid." -ForegroundColor Red
}
finally { Stop-Transcript | Out-Null }
