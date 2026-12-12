# Sets the Administrator's Recharge, DMT and AEPS wallets to Rs 1,00,000 each on finocore_db.
# Shows a dry run first, asks for YES, then commits. Safe to re-run: a wallet already at 1 lakh is skipped.
$sql = Join-Path $PSScriptRoot '..\Fino_API\Scripts\patch_2026-11-30_admin_float_to_1lakh.sql'
$sql = (Resolve-Path $sql).Path
$srv = 'localhost\SQLEXPRESS'

Write-Host "`n=== DRY RUN (nothing is changed) ===" -ForegroundColor Cyan
& sqlcmd -S $srv -E -C -I -d finocore_db -W -s "|" -v Apply=0 -i $sql
if ($LASTEXITCODE -ne 0) { Write-Host 'Dry run failed - stopping.' -ForegroundColor Red; exit 1 }

$ans = Read-Host "`nType YES to debit these amounts for real"
if ($ans -ne 'YES') { Write-Host 'Cancelled. Nothing changed.'; exit 0 }

Write-Host "`n=== APPLYING ===" -ForegroundColor Yellow
& sqlcmd -S $srv -E -C -I -d finocore_db -W -s "|" -v Apply=1 -i $sql
if ($LASTEXITCODE -ne 0) { Write-Host 'Apply failed - the transaction rolled back.' -ForegroundColor Red; exit 1 }
Write-Host "`nDone. Wallets now read 1,00,000 each; the bank reversal posts on the next ledger outbox run." -ForegroundColor Green
