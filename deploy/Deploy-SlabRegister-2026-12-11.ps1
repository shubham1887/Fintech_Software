<#
    Deploy of 11 Dec 2026: Commission Slabs register (API + UI, no SQL).

      - /s/Slabs is now a dedicated register instead of the generic CRUD grid: slab name,
        platform/reseller type and parent, owner and role, assigned users (split by role, with
        inactive count), rate coverage (bands / services / operators), bands over limit,
        active toggle, last updated, with search, filters, sorting and CSV export.
      - Slabs/GetAll returns the extra register fields (UserCount, UsersByRole, BandCount,
        ServiceCount, OperatorCount, ServiceNames, InvalidBandCount, ChildSlabCount, ...).
      - Slabs/Delete refuses a slab that is still assigned to users or has reseller slabs cut
        from it; Slabs/Update refuses a rename onto another slab's name or an empty name.
      - Assign Slab accepts ?slab=<name> to open filtered to that slab.

    Run from an ELEVATED PowerShell on this server:
      powershell -ExecutionPolicy Bypass -File .\deploy\Deploy-SlabRegister-2026-12-11.ps1

    Rollback:
      robocopy <backup>\api C:\inetpub\wwwroot\api.finocore.net /E   (stop/start the app pool around it)
      robocopy <backup>\ui  C:\inetpub\wwwroot\ui.finocore.net /E
#>
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force 'C:\Backups' | Out-Null
Start-Transcript -Path 'C:\Backups\deploy-1211-slabregister.log' -Append | Out-Null
try {
$root    = Split-Path -Parent $PSScriptRoot
$apiSrc  = Join-Path $root 'Fino_API'
$web     = Join-Path $root 'Fino_Web'
$dist    = Join-Path $web 'dist'
$apiLive = 'C:\inetpub\wwwroot\api.finocore.net'
$uiLive  = 'C:\inetpub\wwwroot\ui.finocore.net'
$pool    = 'api.finocore.net'
$appcmd  = "$env:windir\System32\inetsrv\appcmd.exe"
$stamp   = Get-Date -Format 'yyyyMMdd-HHmm'
$publish = Join-Path $env:TEMP "fino-api-publish-$stamp"

if (-not (Test-Path $apiLive)) { throw "Live folder not found: $apiLive" }
if (-not (Select-String -Path (Join-Path $apiSrc 'Services\SlabMasterService.cs') -Pattern 'InvalidBandCount' -Quiet) -or -not (Test-Path (Join-Path $web 'src\screens\SlabMasterScreen.tsx'))) { throw "Source does not contain the slab register change." }

Write-Host "== 1. Build UI" -ForegroundColor Cyan
Push-Location $web
try {
    npm run build
    if ($LASTEXITCODE -ne 0) { throw "npm run build failed ($LASTEXITCODE) - nothing on the site was changed." }
} finally { Pop-Location }
if (-not (Test-Path (Join-Path $dist 'index.html'))) { throw "No web build at $dist" }
if (Select-String -Path (Join-Path $dist 'assets\*.js') -Pattern '127\.0\.0\.1:5099' -Quiet) {
    throw "The web build points at the local test API - nothing on the site was changed."
}

Write-Host "== 2. API: self-contained publish" -ForegroundColor Cyan
& dotnet publish $apiSrc -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:DebugType=none -o $publish --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed - nothing on the site was changed." }

Write-Host "== 3. Backup API and UI" -ForegroundColor Cyan
$bk = "C:\Backups\finocore-slabregister-$stamp"
New-Item -ItemType Directory -Force "$bk\api", "$bk\ui" | Out-Null
robocopy $apiLive "$bk\api" /E /NFL /NDL /NJH /NP /R:1 /W:1 /XD logs Logs whatsapp-bridge | Out-Null
if ($LASTEXITCODE -ge 8) { throw "API backup failed ($LASTEXITCODE)" }
robocopy $uiLive "$bk\ui" /E /NFL /NDL /NJH /NP /R:1 /W:1 | Out-Null
if ($LASTEXITCODE -ge 8) { throw "UI backup failed ($LASTEXITCODE)" }
Write-Host "   -> $bk"

Write-Host "== 4. Swap API files (app pool stopped)" -ForegroundColor Cyan
& $appcmd stop apppool /apppool.name:$pool | Out-Null
Start-Sleep -Seconds 6
Get-CimInstance Win32_Process -Filter "Name='node.exe'" |
    Where-Object { $_.CommandLine -and $_.CommandLine -like "*$apiLive\whatsapp-bridge*" } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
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

Write-Host "== 5. Swap UI files" -ForegroundColor Cyan
robocopy $dist $uiLive /E /NFL /NDL /NJH /NP /R:2 /W:2 /XF config.json app-config.json web.config favicon.ico | Select-Object -Last 3
if ($LASTEXITCODE -ge 8) { throw "robocopy (UI) failed ($LASTEXITCODE) - restore from $bk\ui" }
$index = Get-Content (Join-Path $uiLive 'index.html') -Raw
$missing = [regex]::Matches($index, '/assets/[^"'' ]+') | ForEach-Object { $_.Value } | Where-Object { -not (Test-Path (Join-Path $uiLive $_.TrimStart('/'))) }
if ($missing) { Write-Warning "index.html points at missing assets: $($missing -join ', ')" } else { Write-Host "   UI assets all present" -ForegroundColor Green }

Write-Host "Done. Backup: $bk" -ForegroundColor Green
}
finally { Stop-Transcript | Out-Null }
