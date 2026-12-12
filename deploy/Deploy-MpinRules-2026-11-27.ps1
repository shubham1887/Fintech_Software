<#
    Deploy of 27 Nov 2026: MPIN rules fixed end to end.

      - SQL : Fino_API\Scripts\patch_2026-11-27_mpin_optin_reset.sql on finocore_db
              (clears per-user MPIN flags the old Account-security screen switched on by itself;
               MPIN hashes are kept)
      - API : one MPIN guard for every money-moving action (recharge/bill pay, DMT, payout, fund
              transfer/request/approve/reverse, cash collection, admin settlements); checks the
              hashed MPIN the user set (cash collection compared the legacy int column -> "Invalid PIN");
              5 wrong tries lock MPIN for 15 min; new Credential/SetMpinEnabled (user on/off switch)
      - UI  : shared MPIN prompt appears only when the server asks; MPIN field removed from the cash
              collection form; Account security gets On/Off; app-open gate forces setup when the
              admin switch is on and the user has no MPIN

    Run from an ELEVATED PowerShell on this server:
      powershell -ExecutionPolicy Bypass -File .\deploy\Deploy-MpinRules-2026-11-27.ps1

    Rollback:
      robocopy <backup>\ui  C:\inetpub\wwwroot\ui.finocore.net  /E
      robocopy <backup>\api C:\inetpub\wwwroot\api.finocore.net /E   (stop/start the app pool around it)
#>
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force 'C:\Backups' | Out-Null
Start-Transcript -Path 'C:\Backups\deploy-1127-mpin.log' -Append | Out-Null
try {
$root    = Split-Path -Parent $PSScriptRoot
$dist    = Join-Path $root 'Fino_Web\dist'
$apiSrc  = Join-Path $root 'Fino_API'
$patch   = Join-Path $apiSrc 'Scripts\patch_2026-11-27_mpin_optin_reset.sql'
$marker  = Join-Path $root 'Fino_Web\src\features\security\MpinPrompt.tsx'
$uiLive  = 'C:\inetpub\wwwroot\ui.finocore.net'
$apiLive = 'C:\inetpub\wwwroot\api.finocore.net'
$appcmd  = "$env:windir\System32\inetsrv\appcmd.exe"
$stamp   = Get-Date -Format 'yyyyMMdd-HHmm'
$publish = Join-Path $env:TEMP "fino-api-publish-$stamp"

# ---------------------------------------------------------------- preflight
if (-not (Test-Path $patch)) { throw "Patch missing: $patch" }
if (-not (Test-Path (Join-Path $dist 'index.html'))) { throw "No web build at $dist - run: npm --prefix Fino_Web run build" }
if ((Get-Item (Join-Path $dist 'index.html')).LastWriteTime -lt (Get-Item $marker).LastWriteTime) {
    throw "The web build is older than the MPIN change - run: npm --prefix Fino_Web run build"
}
if (Select-String -Path (Join-Path $dist 'assets\*.js') -Pattern '127\.0\.0\.1:5099' -Quiet) {
    throw "The web build in $dist points at the local test API. Rebuild with: npm --prefix Fino_Web run build"
}
if (-not (Select-String -Path (Join-Path $dist 'assets\*.js') -Pattern 'MPIN_REQUIRED' -Quiet)) {
    throw "The web build does not contain the MPIN prompt - rebuild with: npm --prefix Fino_Web run build"
}
foreach ($p in @($uiLive, $apiLive)) { if (-not (Test-Path $p)) { throw "Live folder not found: $p" } }

Write-Host "== 1. Backup" -ForegroundColor Cyan
$bk = "C:\Backups\finocore-$stamp"
New-Item -ItemType Directory -Force "$bk\ui", "$bk\api" | Out-Null
robocopy $uiLive  "$bk\ui"  /E /NFL /NDL /NJH /NP /R:1 /W:1 | Out-Null
robocopy $apiLive "$bk\api" /E /NFL /NDL /NJH /NP /R:1 /W:1 /XD logs Logs | Out-Null
& sqlcmd -S '.\SQLEXPRESS' -E -C -I -W -d finocore_db -o "$bk\mpin-flags-before.txt" -Q "SET NOCOUNT ON; SELECT UserMasterID, IsMpinEnabled FROM UserMasters WHERE IsMpinEnabled=1"
Write-Host "   -> $bk"

Write-Host "== 2. SQL: clear accidental per-user MPIN opt-ins" -ForegroundColor Cyan
& sqlcmd -S '.\SQLEXPRESS' -E -C -I -b -d finocore_db -i $patch
if ($LASTEXITCODE -ne 0) { throw "Patch failed ($LASTEXITCODE) - nothing else was changed." }

Write-Host "== 3. API: self-contained publish" -ForegroundColor Cyan
& dotnet publish $apiSrc -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:DebugType=none -o $publish --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

# The stop/start also clears the in-process user cache, so the SQL above is seen at once.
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
& sqlcmd -S '.\SQLEXPRESS' -E -C -I -W -d finocore_db -Q "SET NOCOUNT ON; SELECT (SELECT IsOn FROM SettingMasters WHERE [Key]='IsMpinEnabled') AdminSwitch, (SELECT COUNT(*) FROM UserMasters WHERE IsMpinEnabled=1) UsersOptedIn, (SELECT COUNT(*) FROM UserMasters WHERE LEN(MpinHash)>0) UsersWithMpinSet"

Remove-Item -Recurse -Force $publish -ErrorAction SilentlyContinue
Write-Host ""
Write-Host "Done. Backup: $bk" -ForegroundColor Green
Write-Host "Phone app: close and reopen it (it loads the new panel). Cash collection no longer asks for MPIN while MPIN is off." -ForegroundColor Yellow
}
finally { Stop-Transcript | Out-Null }
