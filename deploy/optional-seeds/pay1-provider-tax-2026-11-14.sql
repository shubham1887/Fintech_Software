/* =====================================================================
   Pay1 (ProviderID 4) provider tax profile + TDS on bills already settled.
   Needs 84_patch_provider_tax.sql (the API applies it on start; safe to
   run by hand first - every statement checks before it acts).

   What Pay1 does, read off its statement:
     commission 92.40 -> "TDS on Commission" 1.85   = 2 % u/s 194H, per bill
   What we bill Pay1 each month (decided 14 Nov 2026):
     GST 18 % ON TOP of the commission (EXCLUSIVE), one invoice per
     service per month, Pay1 pays invoice value less its TDS.

   Pay1's GSTIN, legal name and address are NOT filled in here - put them
   on the Provider Tax screen. Until then the invoice run says so and
   raises nothing (a B2B invoice needs the GSTIN).
   ===================================================================== */
USE finocore_db;
GO
SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRAN;

IF NOT EXISTS (SELECT 1 FROM ProviderTaxProfiles WHERE ProviderID = 4 AND ServiceID = 0 AND IsDeleted = 0)
    INSERT INTO ProviderTaxProfiles
          (ProviderID, ServiceID, LegalName, GSTIN, StateCode, Address, GSTMode, GSTRatePercent, SACCode,
           TDSEnabled, TDSSectionCode, TDSRatePercent, IsActive, Remark, DateTime, UpdatedateTime, IsDeleted)
    VALUES (4, 0, '', '', '', '', 'EXCLUSIVE', 18, '998599',
            1, '194H', 2, 1, 'Pay1: 2% TDS u/s 194H on commission; GST 18% billed on top, monthly.',
            GETDATE(), GETDATE(), 0);

-- TDS on every settled Pay1 bill that earned a commission (2 %, rounded per bill like Pay1).
UPDATE TransactionMasters
   SET ProviderTDS = ROUND(ProviderCommission * 0.02, 2)
 WHERE ProviderID = 4 AND Status = 'SUCCESS' AND IsDeleted = 0
   AND ProviderCommission > 0 AND ProviderTDS <> ROUND(ProviderCommission * 0.02, 2);
DECLARE @n int = @@ROWCOUNT;

COMMIT;

SELECT @n AS BillsStamped;
SELECT ServiceID, COUNT(*) Bills, SUM(Amount) BillAmount, SUM(ProviderCommission) Commission,
       SUM(ProviderTDS) TDS, SUM(ProviderCommission) - SUM(ProviderTDS) CreditedByPay1
  FROM TransactionMasters
 WHERE ProviderID = 4 AND Status = 'SUCCESS' AND IsDeleted = 0 AND ProviderCommission > 0
 GROUP BY ServiceID;
GO
