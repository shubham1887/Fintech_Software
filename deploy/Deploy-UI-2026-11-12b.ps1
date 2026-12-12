<#
    UI-only follow-up to Deploy-IssueFixes-2026-11-12: Key Setting now shows "Sender OTP (DMT)"
    and "Cash collection - selected users only". No API or database change.
      powershell -ExecutionPolicy Bypass -File .\deploy\Deploy-UI-2026-11-12b.ps1
#>
$ErrorActionPreference = 'Stop'
$root   = Split-Path -Parent $PSScriptRoot
$dist   = Join-Path $root 'Fino_Web\dist'
$uiLive = 'C:\inetpub\wwwroot\ui.finocore.net'
$stamp  = Get-Date -Format 'yyyyMMdd-HHmm'
if (-not (Test-Path (Join-Path $dist 'index.html'))) { throw "No web build at $dist" }

$bk = "C:\Backups\finocore-ui-$stamp"
robocopy $uiLive $bk /E /NFL /NDL /NJH /NP /R:1 /W:1 | Out-Null
Write-Host "Backup -> $bk"

robocopy $dist $uiLive /E /NFL /NDL /NJH /NP /R:2 /W:2 /XF config.json app-config.json web.config favicon.ico | Select-Object -Last 3
if ($LASTEXITCODE -ge 8) { throw "robocopy (UI) failed ($LASTEXITCODE)" }

$index = Get-Content (Join-Path $uiLive 'index.html') -Raw
$missing = [regex]::Matches($index, '/assets/[^"'' ]+') | ForEach-Object { $_.Value } | Where-Object { -not (Test-Path (Join-Path $uiLive $_.TrimStart('/'))) }
if ($missing) { Write-Warning "index.html points at missing assets: $($missing -join ', ')" } else { Write-Host "UI assets all present" -ForegroundColor Green }
