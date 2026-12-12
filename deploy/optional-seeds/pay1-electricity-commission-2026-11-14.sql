/* =====================================================================
   Pay1 Utility BBPS (ProviderID 4) - Electricity Bill Payment (ServiceID 19)
   Provider rate card, read off the Pay1 statement (Oct 2026):

     Bill  <  1000   ->  flat Rs 1.50          (850 -> 1.50, 980 -> 1.50)
     Bill 1000 - 10,00,000 -> 0.70 % of bill   (1120 -> 7.84, 13200 -> 92.40)
     TDS 2 % of the commission, deducted separately by Pay1
                     (92.40 -> 1.85, 1.50 -> 0.03)

   ProviderCommission stores the GROSS figure (before TDS). The TDS Pay1
   deducts is not a cost - it shows in 26AS and is claimed against our
   income-tax, so it is NOT netted off here.

   Written once per electricity operator Pay1 routes (OperatorID has a
   foreign key, so 0 = "any" cannot be stored). Edit one operator's rows
   on Provider Setting -> Commission to give it a different rate.

   Needs the API build with the ProviderGatewayService fix (Pay1 path now
   reads these bands). Takes effect after an app-pool recycle (settings
   cache) - or add/edit them on the Provider Setting screen instead.
   ===================================================================== */
USE finocore_db;
GO

SET XACT_ABORT ON;
BEGIN TRAN;

-- Retire any earlier bands for this provider + service so two cards never overlap.
UPDATE ProviderConfigurationAdminCommissions
   SET IsDeleted = 1, UpdatedateTime = GETDATE()
 WHERE ProviderID = 4 AND ServiceID = 19 AND IsDeleted = 0;

-- OperatorID has a foreign key, so "0 = any operator" cannot be stored: write the two
-- bands for every electricity operator Pay1 has a route for.
INSERT INTO ProviderConfigurationAdminCommissions
      (ProviderID, ServiceID, OperatorID, FromAmount, ToAmount, AdminComm, AdminCommType,
       AdminCommissionCategory, GSTType, GSTRatePercent, DateTime, UpdatedateTime, IsDeleted)
SELECT 4, 19, o.OperatorID, b.FromAmount, b.ToAmount, b.AdminComm, b.AdminCommType,
       'Commission', 'DEFAULT', 0, GETDATE(), GETDATE(), 0
  FROM OperatorMasters o
 CROSS JOIN (VALUES (1.00,  999.99, 1.50, 'Fix'),
                    (1000.00, 1000000.00, 0.70, 'Flexi')) b(FromAmount, ToAmount, AdminComm, AdminCommType)
 WHERE o.ServiceID = 19
   AND EXISTS (SELECT 1 FROM ProviderConfigurations c
                WHERE c.ProviderID = 4 AND c.OperatorID = o.OperatorID AND c.IsDeleted = 0);

COMMIT;
GO

-- Check: what the new card gives on every successful electricity bill so far,
-- next to what was recorded (0 today). Compare the Commission/TDS/Net columns
-- with the Pay1 statement.
SELECT t.TransactionMasterID, t.DateTime, o.OperatorName, t.Amount,
       t.ProviderCommission                                   AS RecordedCommission,
       c.Commission                                           AS Pay1Commission,
       ROUND(c.Commission * 0.02, 2)                          AS Pay1TDS,
       c.Commission - ROUND(c.Commission * 0.02, 2)           AS NetReceived,
       t.RetailerCommission + ISNULL(t.DistributerCommission,0)
         + ISNULL(t.SuperDistributerCommission,0)             AS PaidDownChain,
       c.Commission - (t.RetailerCommission + ISNULL(t.DistributerCommission,0)
         + ISNULL(t.SuperDistributerCommission,0))            AS AdminProfit
  FROM TransactionMasters t
  JOIN OperatorMasters o ON o.OperatorID = t.OperatorID
 CROSS APPLY (SELECT CASE WHEN t.Amount < 1000 THEN 1.50
                          ELSE ROUND(t.Amount * 0.007, 2) END AS Commission) c
 WHERE t.ServiceID = 19 AND t.ProviderID = 4 AND t.Status = 'SUCCESS'
 ORDER BY t.DateTime DESC;
