<#
    Deploy of 2 Dec 2026: admin WhatsApp Inbox + fresh-install bootstrap fix.

      - SQL : Fino_API\Scripts\install\89_patch_whatsapp_inbox.sql (two new tables, idempotent).
      - API : WhatsAppController + Services\WhatsApp (bridge supervisor), whatsapp-bridge\ folder
              with its own node.exe inside the publish; DatabaseBootstrapper fix for new installs
              (does nothing on an existing database unless the installer built it).
      - UI  : floating WhatsApp button (bottom-right, unread badge), Support -> WhatsApp Inbox.
      - IIS : api.finocore.net app pool set to AlwaysRunning, no idle timeout, no 29-hour recycle,
              so the WhatsApp link stays up around the clock (Hangfire benefits too).

    After it runs: open https://finocore.net -> WhatsApp button -> settings -> Show QR code and scan it
    from the business phone (WhatsApp -> Linked devices -> Link a device). Nothing is linked until then.

    Run from an ELEVATED PowerShell on this server:
      powershell -ExecutionPolicy Bypass -File .\deploy\Deploy-WhatsApp-2026-12-02.ps1

    Rollback:
      robocopy <backup>\ui  C:\inetpub\wwwroot\ui.finocore.net  /E
      robocopy <backup>\api C:\inetpub\wwwroot\api.finocore.net /E   (stop/start the app pool around it)
      The two WhatsApp tables can stay; nothing else reads them.
#>
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force 'C:\Backups' | Out-Null
Start-Transcript -Path 'C:\Backups\deploy-1202-whatsapp.log' -Append | Out-Null
try {
$root    = Split-Path -Parent $PSScriptRoot
$dist    = Join-Path $root 'Fino_Web\dist'
$apiSrc  = Join-Path $root 'Fino_API'
$patch   = Join-Path $apiSrc 'Scripts\install\89_patch_whatsapp_inbox.sql'
$patch90 = Join-Path $apiSrc 'Scripts\install\90_patch_whatsapp_groups.sql'
$screen  = Join-Path $root 'Fino_Web\src\features\whatsapp\WhatsAppLauncher.tsx'
$bridge  = Join-Path $root 'Fino_WhatsAppBridge'
$uiLive  = 'C:\inetpub\wwwroot\ui.finocore.net'
$apiLive = 'C:\inetpub\wwwroot\api.finocore.net'
$pool    = 'api.finocore.net'
$appcmd  = "$env:windir\System32\inetsrv\appcmd.exe"
$stamp   = Get-Date -Format 'yyyyMMdd-HHmm'
$publish = Join-Path $env:TEMP "fino-api-publish-$stamp"

function Stop-OldBridge {
    # A bridge left from a previous deploy would hold node.exe open and block the copy.
    Get-CimInstance Win32_Process -Filter "Name='node.exe'" |
        Where-Object { $_.CommandLine -and $_.CommandLine -like "*$apiLive\whatsapp-bridge*" } |
        ForEach-Object { Write-Host "   stopping old WhatsApp bridge pid $($_.ProcessId)"; Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
}

# ---------------------------------------------------------------- preflight
if (-not (Test-Path $patch)) { throw "Patch missing: $patch" }
if (-not (Test-Path $patch90)) { throw "Patch missing: $patch90" }
if (-not (Select-String -Path (Join-Path $dist 'assets\*.js') -Pattern 'WaitVersion' -Quiet)) { throw "Web build predates the group/long-poll changes - rebuild." }
if (-not (Test-Path (Join-Path $bridge 'node_modules'))) { throw "Fino_WhatsAppBridge\node_modules missing - run: npm --prefix Fino_WhatsAppBridge ci --ignore-scripts" }
if (-not (Test-Path (Join-Path $dist 'index.html'))) { throw "No web build at $dist - run: npm --prefix Fino_Web run build" }
if ((Get-Item (Join-Path $dist 'index.html')).LastWriteTime -lt (Get-Item $screen).LastWriteTime) { throw "Web build is older than the WhatsApp screens - rebuild." }
if (Select-String -Path (Join-Path $dist 'assets\*.js') -Pattern '127\.0\.0\.1:5099' -Quiet) { throw "Web build points at the local test API - rebuild." }
if (-not (Select-String -Path (Join-Path $dist 'assets\*.js') -Pattern 'WhatsApp Inbox' -Quiet)) { throw "Web build does not contain the WhatsApp inbox - rebuild." }
foreach ($p in @($uiLive, $apiLive)) { if (-not (Test-Path $p)) { throw "Live folder not found: $p" } }

Write-Host "== 1. Backup" -ForegroundColor Cyan
$bk = "C:\Backups\finocore-$stamp"
New-Item -ItemType Directory -Force "$bk\ui", "$bk\api" | Out-Null
robocopy $uiLive  "$bk\ui"  /E /NFL /NDL /NJH /NP /R:1 /W:1 | Out-Null
robocopy $apiLive "$bk\api" /E /NFL /NDL /NJH /NP /R:1 /W:1 /XD logs Logs whatsapp-bridge | Out-Null
Write-Host "   -> $bk"

Write-Host "== 2. SQL: 89 (inbox) + 90 (groups) on finocore_db" -ForegroundColor Cyan
foreach ($p in @($patch, $patch90)) {
    & sqlcmd -S '.\SQLEXPRESS' -E -C -I -b -d finocore_db -i $p
    if ($LASTEXITCODE -ne 0) { throw "Patch $p failed ($LASTEXITCODE) - nothing else was changed." }
}

Write-Host "== 3. API: self-contained publish (includes whatsapp-bridge + node.exe)" -ForegroundColor Cyan
& dotnet publish $apiSrc -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:DebugType=none -o $publish --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }
foreach ($f in @('whatsapp-bridge\bridge.mjs', 'whatsapp-bridge\node\node.exe', 'whatsapp-bridge\node_modules\@whiskeysockets\baileys\package.json', 'Scripts\install\89_patch_whatsapp_inbox.sql', 'Scripts\install\90_patch_whatsapp_groups.sql')) {
    if (-not (Test-Path (Join-Path $publish $f))) { throw "$f missing from the publish" }
}

& $appcmd stop apppool /apppool.name:$pool | Out-Null
Start-Sleep -Seconds 6
Stop-OldBridge
robocopy $publish $apiLive /E /NFL /NDL /NJH /NP /R:3 /W:2 `
    /XF appsettings.Production.json fcm-service-account.json version.json /XD logs Logs | Select-Object -Last 4
$rc = $LASTEXITCODE

Write-Host "== 4. IIS: keep the API (and so WhatsApp) running 24x7" -ForegroundColor Cyan
& $appcmd set apppool /apppool.name:$pool /startMode:AlwaysRunning /processModel.idleTimeout:00:00:00 /recycling.periodicRestart.time:00:00:00 | Out-Null
try { & $appcmd set app "$pool/" /preloadEnabled:true | Out-Null } catch { Write-Warning "preloadEnabled not set: $_" }
& $appcmd list apppool $pool /config:* | Select-String -Pattern 'startMode=|idleTimeout=|periodicRestart' | ForEach-Object { '   ' + $_.Line.Trim() }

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

# The supervisor starts the bridge a few seconds after the API comes up.
$engine = $null
for ($i = 0; $i -lt 15 -and -not $engine; $i++) {
    Start-Sleep -Seconds 2
    $engine = Get-CimInstance Win32_Process -Filter "Name='node.exe'" | Where-Object { $_.CommandLine -like "*$apiLive\whatsapp-bridge*" } | Select-Object -First 1
}
if ($engine) {
    $port = (Get-NetTCPConnection -OwningProcess $engine.ProcessId -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1).LocalPort
    Write-Host "   WhatsApp engine running (pid $($engine.ProcessId), 127.0.0.1:$port)" -ForegroundColor Green
    if ($port) { try { Write-Host "   $((Invoke-WebRequest "http://127.0.0.1:$port/health" -UseBasicParsing -TimeoutSec 5).Content)" } catch { } }
} else {
    Write-Warning "WhatsApp engine not seen yet - open the WhatsApp panel; its status line says why."
}

Write-Host "== 5. UI -> $uiLive" -ForegroundColor Cyan
robocopy $dist $uiLive /E /NFL /NDL /NJH /NP /R:2 /W:2 /XF config.json app-config.json web.config favicon.ico /XD app | Select-Object -Last 4
if ($LASTEXITCODE -ge 8) { throw "robocopy (UI) failed ($LASTEXITCODE)" }
$index = Get-Content (Join-Path $uiLive 'index.html') -Raw
$missing = [regex]::Matches($index, '/assets/[^"'' ]+') | ForEach-Object { $_.Value } | Where-Object { -not (Test-Path (Join-Path $uiLive $_.TrimStart('/'))) }
if ($missing) { Write-Warning "index.html points at missing assets: $($missing -join ', ')" } else { Write-Host "   UI assets all present" -ForegroundColor Green }

Write-Host "== 6. What landed" -ForegroundColor Cyan
& sqlcmd -S '.\SQLEXPRESS' -E -C -I -W -d finocore_db -Q "SET NOCOUNT ON; SELECT name, create_date FROM sys.tables WHERE name IN ('WhatsAppChats','WhatsAppMessages'); SELECT 'IsGroup column' AS chk, COL_LENGTH('WhatsAppChats','IsGroup') AS len;"
Get-ChildItem "$env:ProgramData\Fino\whatsapp" -Directory -ErrorAction SilentlyContinue | ForEach-Object { Write-Host "   session folder: $($_.FullName)" }

Remove-Item -Recurse -Force $publish -ErrorAction SilentlyContinue
Write-Host ""
Write-Host "Done. Backup: $bk  - ask admins to Ctrl+F5." -ForegroundColor Green
Write-Host "Next: finocore.net -> green WhatsApp button -> settings -> Show QR code -> scan from the business phone." -ForegroundColor Yellow
}
finally { Stop-Transcript | Out-Null }
