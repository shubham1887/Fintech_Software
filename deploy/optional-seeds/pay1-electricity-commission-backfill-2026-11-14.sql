/* =====================================================================
   BACKFILL - Pay1 electricity commission on bills already settled
   (ServiceID 19, ProviderID 4, Status SUCCESS, ProviderCommission still 0)

   Run AFTER pay1-electricity-commission-2026-11-14.sql. Same rate card:
       bill < 1000  -> Rs 1.50 flat
       bill >= 1000 -> 0.70 %          (gross, before Pay1's 2 % TDS)

   Does exactly what the app does when a bill settles (RechargeService
   step 10 + AccountCoreProcessingService.CreditAdminOutcome). Electricity
   is NOT a chain-funded "recharge" service, so it takes the legacy path:
     1. TransactionMasters: ProviderCommission = P,
        AdminCommission = AdminProfit = P - (commission paid down the chain)
     2. If that admin figure is positive, credit it to the admin's wallet
        (same WalletID as the bill) with one ledger row
        "Admin commission, from txn #N to: <consumer>".
        A negative figure (Pay1's Rs 1.50 is less than the retailer's cut)
        posts nothing - same as the app; it shows as a loss in the reports.

   Safe to run twice: a bill whose ProviderCommission is already set, or
   that already has its admin ledger row, is skipped.
   Whole thing is one transaction - any error and nothing changes.
   ===================================================================== */
USE finocore_db;
GO

SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @AdminID int = (SELECT TOP 1 UserMasterID FROM UserMasters
                         WHERE UserTypeID = 1 AND ParentID IS NULL ORDER BY UserMasterID);
IF @AdminID IS NULL THROW 50001, 'Admin user not found.', 1;

IF OBJECT_ID('tempdb..#bf') IS NOT NULL DROP TABLE #bf;

SELECT t.TransactionMasterID, t.UserID, t.WalletID, t.ServiceID, t.OperatorID,
       ISNULL(t.ConsumerNumber, '') AS ConsumerNumber, t.Amount,
       CAST(CASE WHEN t.Amount < 1000 THEN 1.50
                 ELSE ROUND(t.Amount * 0.007, 2) END AS decimal(18,5)) AS P,
       t.RetailerCommission + ISNULL(t.DistributerCommission, 0)
         + ISNULL(t.SuperDistributerCommission, 0)      AS ChainPaid
  INTO #bf
  FROM TransactionMasters t
 WHERE t.ServiceID = 19 AND t.ProviderID = 4 AND t.Status = 'SUCCESS'
   AND t.IsDeleted = 0
   AND t.ProviderCommission = 0
   AND NOT EXISTS (SELECT 1 FROM TransactionDetailss d
                    WHERE d.ReferenceID = t.TransactionMasterID AND d.UserID = @AdminID
                      AND d.TransactionDescription LIKE 'Admin commission, from txn #%');

BEGIN TRAN;

-- 1. The commission outcome on each bill.
UPDATE t
   SET t.ProviderCommission = b.P,
       t.AdminCommission    = b.P - b.ChainPaid,
       t.AdminProfit        = b.P - b.ChainPaid,
       t.UpdatedateTime     = SYSUTCDATETIME()
  FROM TransactionMasters t
  JOIN #bf b ON b.TransactionMasterID = t.TransactionMasterID;

-- 2. Admin wallet credit + ledger row, one bill at a time so every row
--    carries the real opening/closing balance (same UPDATE ... OUTPUT the
--    app's TryApplyDelta uses).
DECLARE @id int, @user int, @wallet int, @svc int, @op int, @cons nvarchar(200), @amt decimal(18,5);
DECLARE @bal TABLE (OpeningBalance decimal(18,5), ClosingBalance decimal(18,5));

DECLARE c CURSOR LOCAL FAST_FORWARD FOR
    SELECT TransactionMasterID, UserID, WalletID, ServiceID, OperatorID, ConsumerNumber, P - ChainPaid
      FROM #bf WHERE P - ChainPaid > 0.00001 ORDER BY TransactionMasterID;
OPEN c;
FETCH NEXT FROM c INTO @id, @user, @wallet, @svc, @op, @cons, @amt;
WHILE @@FETCH_STATUS = 0
BEGIN
    IF NOT EXISTS (SELECT 1 FROM UserWalletMasters WHERE UserID = @AdminID AND WalletID = @wallet)
        INSERT INTO UserWalletMasters (UserID, WalletID, Balance, BalanceHash) VALUES (@AdminID, @wallet, 0, NULL);

    DELETE FROM @bal;
    UPDATE UserWalletMasters
       SET Balance = Balance + @amt, BalanceHash = NULL
    OUTPUT deleted.Balance, inserted.Balance INTO @bal
     WHERE UserID = @AdminID AND WalletID = @wallet;

    INSERT INTO TransactionDetailss
          (UserID, ReferenceID, AssignedUserID, OperatorID, ServiceID, WalletID, DOCType,
           OpeningBalance, ClosingBalance, TransactionAmount, DiscountAmount, GST, TDS,
           AmountCreditDebit, CommissionCreditDebit, TransactionDescription, ConsumerNumber,
           PayMode, DateTime, UpdatedateTime, IsDeleted)
    SELECT @AdminID, @id, @user, @op, @svc, @wallet, 'Recharge',
           OpeningBalance, ClosingBalance, 0, @amt, 0, 0,
           'CREDIT', 'CREDIT', CONCAT('Admin commission, from txn #', @id, ' to: ', @cons), @cons,
           '', GETDATE(), GETDATE(), 0
      FROM @bal;

    FETCH NEXT FROM c INTO @id, @user, @wallet, @svc, @op, @cons, @amt;
END
CLOSE c; DEALLOCATE c;

COMMIT;

-- Summary of what just changed.
SELECT COUNT(*)                                             AS BillsUpdated,
       SUM(Amount)                                          AS BillAmount,
       SUM(P)                                               AS Pay1Commission,
       SUM(ROUND(P * 0.02, 2))                              AS Pay1TDS,
       SUM(ChainPaid)                                       AS PaidToRetailers,
       SUM(P - ChainPaid)                                   AS AdminNet,
       SUM(CASE WHEN P - ChainPaid > 0.00001 THEN P - ChainPaid ELSE 0 END) AS CreditedToAdminWallet,
       SUM(CASE WHEN P - ChainPaid < 0 THEN 1 ELSE 0 END)   AS LossMakingBills
  FROM #bf;
GO
