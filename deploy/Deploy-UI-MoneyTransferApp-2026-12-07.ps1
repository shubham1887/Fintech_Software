<#
    UI-only deploy of 7 Dec 2026: Money Transfer in the Android app / phone layout.
      - Each action is its own step with a Back bar (Send money, Add beneficiary, Verify, Status)
        instead of a form opening above the list. Compact sender card (Remaining / Per transfer / Used),
        beneficiary cards with initials, sticky Send bar. Eko OTP box takes digits only again.
      - Same transfer / OTP / limit logic as before; no API or database change.
      powershell -ExecutionPolicy Bypass -File .\deploy\Deploy-UI-MoneyTransferApp-2026-12-07.ps1
    Rollback: robocopy <backup> C:\inetpub\wwwroot\ui.finocore.net /E
#>
$ErrorActionPreference = 'Stop'
$root   = Split-Path -Parent $PSScriptRoot
$web    = Join-Path $root 'Fino_Web'
$dist   = Join-Path $web 'dist'
$uiLive = 'C:\inetpub\wwwroot\ui.finocore.net'
$stamp  = Get-Date -Format 'yyyyMMdd-HHmm'

Push-Location $web
try {
    npm run build
    if ($LASTEXITCODE -ne 0) { throw "npm run build failed ($LASTEXITCODE)" }
} finally { Pop-Location }
if (-not (Test-Path (Join-Path $dist 'index.html'))) { throw "No web build at $dist" }
if (Select-String -Path (Join-Path $dist 'assets\*.js') -Pattern '127\.0\.0\.1:5099' -Quiet) {
    throw "The web build points at the local test API - nothing on the site was changed."
}

$bk = "C:\Backups\finocore-ui-moneytransferapp-$stamp"
robocopy $uiLive $bk /E /NFL /NDL /NJH /NP /R:1 /W:1 | Out-Null
if ($LASTEXITCODE -ge 8) { throw "backup failed ($LASTEXITCODE)" }
Write-Host "Backup -> $bk"

robocopy $dist $uiLive /E /NFL /NDL /NJH /NP /R:2 /W:2 /XF config.json app-config.json web.config favicon.ico | Select-Object -Last 3
if ($LASTEXITCODE -ge 8) { throw "robocopy (UI) failed ($LASTEXITCODE) - restore from $bk" }

$index = Get-Content (Join-Path $uiLive 'index.html') -Raw
$missing = [regex]::Matches($index, '/assets/[^"'' ]+') | ForEach-Object { $_.Value } | Where-Object { -not (Test-Path (Join-Path $uiLive $_.TrimStart('/'))) }
if ($missing) { Write-Warning "index.html points at missing assets: $($missing -join ', ')" } else { Write-Host "UI assets all present" -ForegroundColor Green }
