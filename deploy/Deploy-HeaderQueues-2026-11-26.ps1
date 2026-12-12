<#
    Deploy of 26 Nov 2026 (UI only): work queues move into a toolbar joined to the header.

    Desktop: a slim bar under the header — "All clear" / "N pending" on the left, one icon per queue on
    the right with a badge only while work waits (Pay1-style). The floating card above every page is gone.
    Phone / Android: one icon next to the bell; its badge is the total and a tap opens the queue list.

    Run from an elevated PowerShell on this server:
      powershell -ExecutionPolicy Bypass -File .\deploy\Deploy-HeaderQueues-2026-11-26.ps1

    Rollback: robocopy <backup>\ui C:\inetpub\wwwroot\ui.finocore.net /E
#>
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force 'C:\Backups' | Out-Null
Start-Transcript -Path 'C:\Backups\deploy-1126-headerqueues.log' -Append | Out-Null
try {
$root   = Split-Path -Parent $PSScriptRoot
$dist   = Join-Path $root 'Fino_Web\dist'
$uiLive = 'C:\inetpub\wwwroot\ui.finocore.net'
$stamp  = Get-Date -Format 'yyyyMMdd-HHmm'

if (-not (Test-Path (Join-Path $dist 'index.html'))) { throw "No web build at $dist" }
if (Select-String -Path (Join-Path $dist 'assets\*.js') -Pattern '127\.0\.0\.1:5099' -Quiet) {
    throw "The web build in $dist points at the local test API. Rebuild with: npm --prefix Fino_Web run build"
}

Write-Host "== 0. Backup" -ForegroundColor Cyan
$bk = "C:\Backups\finocore-$stamp"
New-Item -ItemType Directory -Force "$bk\ui" | Out-Null
robocopy $uiLive "$bk\ui" /E /NFL /NDL /NJH /NP /R:1 /W:1 | Out-Null
Write-Host "   -> $bk"

Write-Host "== 1. UI -> $uiLive" -ForegroundColor Cyan
robocopy $dist $uiLive /E /NFL /NDL /NJH /NP /R:2 /W:2 /XF config.json app-config.json web.config favicon.ico | Select-Object -Last 4
if ($LASTEXITCODE -ge 8) { throw "robocopy (UI) failed ($LASTEXITCODE)" }

Write-Host "== 2. Checks" -ForegroundColor Cyan
$index = Get-Content (Join-Path $uiLive 'index.html') -Raw
$missing = [regex]::Matches($index, '/assets/[^"'' ]+') | ForEach-Object { $_.Value } | Where-Object { -not (Test-Path (Join-Path $uiLive $_.TrimStart('/'))) }
if ($missing) { Write-Warning "index.html points at missing assets: $($missing -join ', ')" } else { Write-Host "   UI assets all present" -ForegroundColor Green }
$a = (Get-FileHash (Join-Path $dist 'index.html')).Hash
$b = (Get-FileHash (Join-Path $uiLive 'index.html')).Hash
if ($a -eq $b) { Write-Host "   index.html matches the build" -ForegroundColor Green } else { Write-Warning "index.html on the site does NOT match the build" }

Write-Host ""
Write-Host "Done. Backup: $bk" -ForegroundColor Green
}
finally { Stop-Transcript | Out-Null }
