<#
    Deploy of 9 Dec 2026: WhatsApp full sync, attachments, automatic messages (API + UI + bridge + SQL).

      - Bridge 1.3.0: every group and every chat of the phone is listed (not only those with a
        message here); archive / pin / delete follow the phone; "Sync now" re-reads every group
        and the phone's contact names; attachments not downloaded when they arrived are fetched
        when opened; older messages of a chat can be asked for from the phone.
      - API : WhatsApp/Sync, /FetchOlder, /Contacts, /Settings, /SaveSettings, /SendTest.
              Automatic WhatsApp messages (OTP, receipts, alerts) can go from the linked number
              instead of the gateway - switched in WhatsApp Inbox -> Connection; default stays
              the gateway. SQL 91_patch_whatsapp_sync.sql runs by itself at start-up.
      - UI  : drag and drop / paste / several files at once with previews; sync button; new-chat
              picker that searches phone contacts and system users by name; "Load older messages
              from the phone"; "System" tag on automatic messages; Automatic messages settings.

    The WhatsApp link itself is kept (the session lives in C:\ProgramData\Fino\whatsapp): no QR
    scan is needed after this deploy. The bridge restarts once, which takes ~5 seconds.

    Run from an ELEVATED PowerShell on this server:
      powershell -ExecutionPolicy Bypass -File .\deploy\Deploy-WhatsAppSync-2026-12-09.ps1

    Rollback:
      robocopy <backup>\ui  C:\inetpub\wwwroot\ui.finocore.net  /E
      robocopy <backup>\api C:\inetpub\wwwroot\api.finocore.net /E   (stop/start the app pool around it)
      copy <backup>\bridge.mjs C:\inetpub\wwwroot\api.finocore.net\whatsapp-bridge\bridge.mjs
      (the two new SQL columns and three settings rows are harmless to the old version)
#>
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force 'C:\Backups' | Out-Null
Start-Transcript -Path 'C:\Backups\deploy-1209-whatsappsync.log' -Append | Out-Null
try {
$root    = Split-Path -Parent $PSScriptRoot
$web     = Join-Path $root 'Fino_Web'
$dist    = Join-Path $web 'dist'
$apiSrc  = Join-Path $root 'Fino_API'
$uiLive  = 'C:\inetpub\wwwroot\ui.finocore.net'
$apiLive = 'C:\inetpub\wwwroot\api.finocore.net'
$pool    = 'api.finocore.net'
$appcmd  = "$env:windir\System32\inetsrv\appcmd.exe"
$stamp   = Get-Date -Format 'yyyyMMdd-HHmm'
$publish = Join-Path $env:TEMP "fino-api-publish-$stamp"

# ---------------------------------------------------------------- preflight
foreach ($p in @($uiLive, $apiLive)) { if (-not (Test-Path $p)) { throw "Live folder not found: $p" } }
if (-not (Select-String -Path (Join-Path $root 'Fino_WhatsAppBridge\bridge.mjs') -Pattern "BRIDGE_VERSION = '1.3.0'" -Quiet)) { throw "Bridge source is not 1.3.0." }
if (-not (Test-Path (Join-Path $apiSrc 'Scripts\install\91_patch_whatsapp_sync.sql'))) { throw "SQL patch 91 is missing." }

Write-Host "== 1. Build UI" -ForegroundColor Cyan
Push-Location $web
try {
    npm run build
    if ($LASTEXITCODE -ne 0) { throw "npm run build failed ($LASTEXITCODE) - nothing on the site was changed." }
} finally { Pop-Location }
if (-not (Select-String -Path (Join-Path $dist 'assets\*.js') -Pattern 'WhatsApp/Contacts' -Quiet)) { throw "Web build does not contain the WhatsApp sync change." }
if (Select-String -Path (Join-Path $dist 'assets\*.js') -Pattern '127\.0\.0\.1:5099' -Quiet) { throw "Web build points at the local test API - nothing on the site was changed." }

Write-Host "== 2. Backup" -ForegroundColor Cyan
$bk = "C:\Backups\finocore-whatsappsync-$stamp"
New-Item -ItemType Directory -Force "$bk\ui", "$bk\api" | Out-Null
robocopy $uiLive  "$bk\ui"  /E /NFL /NDL /NJH /NP /R:1 /W:1 | Out-Null
if ($LASTEXITCODE -ge 8) { throw "UI backup failed ($LASTEXITCODE)" }
robocopy $apiLive "$bk\api" /E /NFL /NDL /NJH /NP /R:1 /W:1 /XD logs Logs whatsapp-bridge | Out-Null
if ($LASTEXITCODE -ge 8) { throw "API backup failed ($LASTEXITCODE)" }
Copy-Item (Join-Path $apiLive 'whatsapp-bridge\bridge.mjs') "$bk\bridge.mjs" -ErrorAction SilentlyContinue
Write-Host "   -> $bk"

Write-Host "== 3. API: self-contained publish (includes whatsapp-bridge)" -ForegroundColor Cyan
& dotnet publish $apiSrc -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:DebugType=none -o $publish --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed - nothing on the site was changed." }
if (-not (Select-String -Path (Join-Path $publish 'whatsapp-bridge\bridge.mjs') -Pattern "BRIDGE_VERSION = '1.3.0'" -Quiet)) { throw "Publish carries an old bridge.mjs." }
if (-not (Test-Path (Join-Path $publish 'Scripts\install\91_patch_whatsapp_sync.sql'))) { throw "Publish lacks SQL patch 91." }

Write-Host "== 4. Swap API files (app pool stopped)" -ForegroundColor Cyan
& $appcmd stop apppool /apppool.name:$pool | Out-Null
Start-Sleep -Seconds 6
Get-CimInstance Win32_Process -Filter "Name='node.exe'" |
    Where-Object { $_.CommandLine -and $_.CommandLine -like "*$apiLive\whatsapp-bridge*" } |
    ForEach-Object { Write-Host "   stopping WhatsApp bridge pid $($_.ProcessId)"; Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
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

Write-Host "== 5. UI -> $uiLive" -ForegroundColor Cyan
robocopy $dist $uiLive /E /NFL /NDL /NJH /NP /R:2 /W:2 /XF config.json app-config.json web.config favicon.ico /XD app | Select-Object -Last 4
if ($LASTEXITCODE -ge 8) { throw "robocopy (UI) failed ($LASTEXITCODE) - restore from $bk\ui" }
$index = Get-Content (Join-Path $uiLive 'index.html') -Raw
$missing = [regex]::Matches($index, '/assets/[^"'' ]+') | ForEach-Object { $_.Value } | Where-Object { -not (Test-Path (Join-Path $uiLive $_.TrimStart('/'))) }
if ($missing) { Write-Warning "index.html points at missing assets: $($missing -join ', ')" } else { Write-Host "   UI assets all present" -ForegroundColor Green }

Remove-Item -Recurse -Force $publish -ErrorAction SilentlyContinue
Write-Host ""
Write-Host "Done. Backup: $bk  - ask admins to Ctrl+F5, then press the sync button in WhatsApp Inbox once." -ForegroundColor Green
}
finally { Stop-Transcript | Out-Null }
