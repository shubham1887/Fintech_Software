<#
    UI-only deploy, 29 Nov 2026 (late): Outstanding -> Collect now asks for the Sub Mode
    (which bank / QR / office the money was received in) after the Mode, from the same
    admin -> Payment Modes master as Fund Request. Saved on the statement line as
    "Mode / Sub Mode" (e.g. "Bank / SBI"). No API or SQL change.

    Run: powershell -ExecutionPolicy Bypass -File .\deploy\Deploy-CollectionSubMode-2026-11-29.ps1
    Rollback: robocopy <backup>\ui C:\inetpub\wwwroot\ui.finocore.net /E
#>
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force 'C:\Backups' | Out-Null
Start-Transcript -Path 'C:\Backups\deploy-1129-collection-submode.log' -Append | Out-Null
try {
$root   = Split-Path -Parent $PSScriptRoot
$dist   = Join-Path $root 'Fino_Web\dist'
$newest = Join-Path $root 'Fino_Web\src\screens\OutstandingScreen.tsx'
$uiLive = 'C:\inetpub\wwwroot\ui.finocore.net'
$stamp  = Get-Date -Format 'yyyyMMdd-HHmm'

if (-not (Test-Path (Join-Path $dist 'index.html'))) { throw "No web build at $dist - run: npm --prefix Fino_Web run build" }
if ((Get-Item (Join-Path $dist 'index.html')).LastWriteTime -lt (Get-Item $newest).LastWriteTime) { throw "Web build is older than the Outstanding change - rebuild." }
if (Select-String -Path (Join-Path $dist 'assets\*.js') -Pattern '127\.0\.0\.1:5099' -Quiet) { throw "Web build points at the local test API - rebuild." }
if (-not (Select-String -Path (Join-Path $dist 'assets\*.js') -Pattern 'Sub Mode \(received in\)' -Quiet)) { throw "Web build does not contain the Sub Mode change - rebuild." }

Write-Host "== 1. Backup UI" -ForegroundColor Cyan
$bk = "C:\Backups\finocore-$stamp-ui"
New-Item -ItemType Directory -Force $bk | Out-Null
robocopy $uiLive $bk /E /NFL /NDL /NJH /NP /R:1 /W:1 | Out-Null
Write-Host "   -> $bk"

Write-Host "== 2. UI -> $uiLive" -ForegroundColor Cyan
robocopy $dist $uiLive /E /NFL /NDL /NJH /NP /R:2 /W:2 /XF config.json app-config.json web.config favicon.ico /XD app | Select-Object -Last 4
if ($LASTEXITCODE -ge 8) { throw "robocopy (UI) failed ($LASTEXITCODE)" }
$index = Get-Content (Join-Path $uiLive 'index.html') -Raw
$missing = [regex]::Matches($index, '/assets/[^"'' ]+') | ForEach-Object { $_.Value } | Where-Object { -not (Test-Path (Join-Path $uiLive $_.TrimStart('/'))) }
if ($missing) { Write-Warning "index.html points at missing assets: $($missing -join ', ')" } else { Write-Host "   UI assets all present" -ForegroundColor Green }
Write-Host "Done. Backup: $bk  - ask users to Ctrl+F5." -ForegroundColor Green
}
finally { Stop-Transcript | Out-Null }
