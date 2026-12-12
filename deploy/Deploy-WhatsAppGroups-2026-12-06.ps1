<#
    Deploy of 6 Dec 2026: WhatsApp groups shown as on WhatsApp (API + UI + bridge, no SQL).

      - Bridge 1.2.0: version read from web.whatsapp.com (the 405 "Connection Failure" fix),
        POST /group-members, contacts marked saved / not saved.
      - API : group senders named as WhatsApp names them (saved name first, else "~ their name"
              with the number); saved names kept in <session>\contacts.json so an API restart
              no longer loses them; WhatsApp/GroupMembers for the chat header.
      - UI  : group header lists members ("Asha, +91 98116 38888, You"); sender line in bubbles
              like WhatsApp; no "Rename contact" on groups.

    Run from an ELEVATED PowerShell on this server:
      powershell -ExecutionPolicy Bypass -File .\deploy\Deploy-WhatsAppGroups-2026-12-06.ps1

    Rollback:
      robocopy <backup>\ui  C:\inetpub\wwwroot\ui.finocore.net  /E
      robocopy <backup>\api C:\inetpub\wwwroot\api.finocore.net /E   (stop/start the app pool around it)
#>
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force 'C:\Backups' | Out-Null
Start-Transcript -Path 'C:\Backups\deploy-1206-whatsappgroups.log' -Append | Out-Null
try {
$root    = Split-Path -Parent $PSScriptRoot
$dist    = Join-Path $root 'Fino_Web\dist'
$apiSrc  = Join-Path $root 'Fino_API'
$screen  = Join-Path $root 'Fino_Web\src\features\whatsapp\Conversation.tsx'
$uiLive  = 'C:\inetpub\wwwroot\ui.finocore.net'
$apiLive = 'C:\inetpub\wwwroot\api.finocore.net'
$pool    = 'api.finocore.net'
$appcmd  = "$env:windir\System32\inetsrv\appcmd.exe"
$stamp   = Get-Date -Format 'yyyyMMdd-HHmm'
$publish = Join-Path $env:TEMP "fino-api-publish-$stamp"

# ---------------------------------------------------------------- preflight
if (-not (Test-Path (Join-Path $dist 'index.html'))) { throw "No web build at $dist - run: npm --prefix Fino_Web run build" }
if ((Get-Item (Join-Path $dist 'index.html')).LastWriteTime -lt (Get-Item $screen).LastWriteTime) { throw "Web build is older than the WhatsApp screens - rebuild." }
if (-not (Select-String -Path (Join-Path $dist 'assets\*.js') -Pattern 'WhatsApp/GroupMembers' -Quiet)) { throw "Web build does not contain the group members change - rebuild." }
if (Select-String -Path (Join-Path $dist 'assets\*.js') -Pattern '127\.0\.0\.1:5099' -Quiet) { throw "Web build points at the local test API - rebuild." }
if (-not (Select-String -Path (Join-Path $root 'Fino_WhatsAppBridge\bridge.mjs') -Pattern "group-members" -Quiet)) { throw "Bridge source lacks /group-members." }
foreach ($p in @($uiLive, $apiLive)) { if (-not (Test-Path $p)) { throw "Live folder not found: $p" } }

Write-Host "== 1. Backup" -ForegroundColor Cyan
$bk = "C:\Backups\finocore-$stamp"
New-Item -ItemType Directory -Force "$bk\ui", "$bk\api" | Out-Null
robocopy $uiLive  "$bk\ui"  /E /NFL /NDL /NJH /NP /R:1 /W:1 | Out-Null
robocopy $apiLive "$bk\api" /E /NFL /NDL /NJH /NP /R:1 /W:1 /XD logs Logs whatsapp-bridge | Out-Null
Copy-Item (Join-Path $apiLive 'whatsapp-bridge\bridge.mjs') "$bk\bridge.mjs" -ErrorAction SilentlyContinue
Write-Host "   -> $bk"

Write-Host "== 2. API: self-contained publish (includes whatsapp-bridge)" -ForegroundColor Cyan
& dotnet publish $apiSrc -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:DebugType=none -o $publish --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed - nothing on the site was changed." }
if (-not (Select-String -Path (Join-Path $publish 'whatsapp-bridge\bridge.mjs') -Pattern 'group-members' -Quiet)) { throw "Publish carries an old bridge.mjs." }

Write-Host "== 3. Swap files (app pool stopped)" -ForegroundColor Cyan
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

Write-Host "== 4. UI -> $uiLive" -ForegroundColor Cyan
robocopy $dist $uiLive /E /NFL /NDL /NJH /NP /R:2 /W:2 /XF config.json app-config.json web.config favicon.ico /XD app | Select-Object -Last 4
if ($LASTEXITCODE -ge 8) { throw "robocopy (UI) failed ($LASTEXITCODE)" }
$index = Get-Content (Join-Path $uiLive 'index.html') -Raw
$missing = [regex]::Matches($index, '/assets/[^"'' ]+') | ForEach-Object { $_.Value } | Where-Object { -not (Test-Path (Join-Path $uiLive $_.TrimStart('/'))) }
if ($missing) { Write-Warning "index.html points at missing assets: $($missing -join ', ')" } else { Write-Host "   UI assets all present" -ForegroundColor Green }

Remove-Item -Recurse -Force $publish -ErrorAction SilentlyContinue
Write-Host ""
Write-Host "Done. Backup: $bk  - ask admins to Ctrl+F5." -ForegroundColor Green
}
finally { Stop-Transcript | Out-Null }
