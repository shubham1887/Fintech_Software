# Removes the "money transfer" (DMT) wording from the live login page text.
# The login subtext is read at runtime from config.json, so no rebuild or app-pool recycle is needed:
# the next page load shows the new text. Each file is backed up next to itself first.
#
# Run as Administrator:  powershell -ExecutionPolicy Bypass -File .\Remove-DmtLoginText-2026-11-15.ps1

$ErrorActionPreference = 'Stop'
$files = @(
    'C:\inetpub\wwwroot\ui.finocore.net\config.json',
    'C:\inetpub\wwwroot\api.finocore.net\wwwroot\panel\config.json'
)
$utf8 = New-Object System.Text.UTF8Encoding($false)
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'

foreach ($f in $files) {
    if (-not (Test-Path $f)) { Write-Host "skip (not found): $f" -ForegroundColor Yellow; continue }
    $text = [System.IO.File]::ReadAllText($f)
    $new  = $text -replace 'Recharges, money transfer, AEPS,', 'Recharges, AEPS, bill payments,'
    if ($new -eq $text) { Write-Host "already clean: $f" -ForegroundColor Green; continue }
    Copy-Item $f "$f.bak-$stamp"
    [System.IO.File]::WriteAllText($f, $new, $utf8)
    Write-Host "updated: $f  (backup: $f.bak-$stamp)" -ForegroundColor Cyan
}

Write-Host "`nCheck: open https://finocore.net/login (Ctrl+F5) - the text under the headline should no longer say 'money transfer'."
