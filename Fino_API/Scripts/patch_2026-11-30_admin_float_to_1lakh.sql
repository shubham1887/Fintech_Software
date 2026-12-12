-- 30 Nov 2026: bring the Administrator's three float wallets (Recharge 1, DMT 2, AEPS 3) down to
-- Rs 1,00,000 each, the same way the app itself posts money:
--   * UserWalletMasters.Balance moves under an update lock,
--   * a TransactionDetailss DEBIT row records the exact opening/closing (wallet statement stays whole),
--   * a VirtualBalances row with a negative Amount shows the reversal on the Virtual Balance page,
--   * the books: only the part of the float that was ever booked to bank (WALLET_TOPUP outbox rows,
--     VirtualBalance 6/7/8 = 30L AEPS + 40L DMT) is reversed, Dr 2000 User Wallet / Cr 1000 Bank.
--     The 4 Oct Rs 10 cr top-ups pre-date the posting rule and never reached the ledger, so
--     reversing them there would push Bank negative by money that was never in it.
--
-- Dry run by default. Run with  -v Apply=1  to commit.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;

DECLARE @Apply bit = $(Apply);
DECLARE @AdminID int = 1;
DECLARE @Target decimal(18,5) = 100000;
DECLARE @Now datetime2 = SYSDATETIME();

IF NOT EXISTS (SELECT 1 FROM UserMasters WHERE UserMasterID = @AdminID AND UserTypeID = 1)
BEGIN RAISERROR('UserID 1 is not the Administrator - aborting.', 16, 1); RETURN; END

BEGIN TRAN;

IF NOT EXISTS (SELECT 1 FROM AcctPostingRules WHERE EventType = 'WALLET_TOPUP_REVERSAL' AND IsDeleted = 0)
    INSERT INTO AcctPostingRules (EventType, [LineNo], DebitAccountCode, CreditAccountCode, AmountField, Narration, IsActive, DateTime, UpdatedateTime, IsDeleted)
    VALUES ('WALLET_TOPUP_REVERSAL', 1, '2000', '1000', 'Amount', 'Wallet float withdrawn back to bank', 1, @Now, @Now, 0);

DECLARE @w TABLE (WalletID int, Opening decimal(18,5), Debit decimal(18,5), Closing decimal(18,5), Booked decimal(18,5), BookReverse decimal(18,5), VBID int NULL);

INSERT INTO @w (WalletID, Opening, Debit, Closing, Booked)
SELECT uw.WalletID, uw.Balance, uw.Balance - @Target, @Target,
       ISNULL((SELECT SUM(TRY_CAST(JSON_VALUE(o.PayloadJson, '$.Amount') AS decimal(18,5)))
               FROM AcctPostingOutbox o
               WHERE o.EventType = 'WALLET_TOPUP' AND o.Status = 'Posted' AND o.IsDeleted = 0
                 AND o.Narration LIKE 'Float top-up into wallet ' + CAST(uw.WalletID AS varchar(10)) + ' %'), 0)
       - ISNULL((SELECT SUM(TRY_CAST(JSON_VALUE(o.PayloadJson, '$.Amount') AS decimal(18,5)))
               FROM AcctPostingOutbox o
               WHERE o.EventType = 'WALLET_TOPUP_REVERSAL' AND o.IsDeleted = 0
                 AND o.Narration LIKE 'Float withdrawn from wallet ' + CAST(uw.WalletID AS varchar(10)) + ' %'), 0)
FROM UserWalletMasters uw WITH (UPDLOCK, HOLDLOCK)
WHERE uw.UserID = @AdminID AND uw.WalletID IN (1, 2, 3) AND uw.Balance > @Target;

UPDATE @w SET BookReverse = CASE WHEN Booked <= 0 THEN 0 WHEN Debit < Booked THEN Debit ELSE Booked END;

-- 1. Wallet balances
UPDATE uw SET uw.Balance = w.Closing
FROM UserWalletMasters uw JOIN @w w ON w.WalletID = uw.WalletID
WHERE uw.UserID = @AdminID;

-- 2. Wallet statement rows
INSERT INTO TransactionDetailss (UserID, ReferenceID, AssignedUserID, OperatorID, ServiceID, WalletID, DOCType,
       OpeningBalance, ClosingBalance, TransactionAmount, DiscountAmount, GST, TDS, AmountCreditDebit,
       CommissionCreditDebit, TransactionDescription, ConsumerNumber, PayMode, DateTime, UpdatedateTime, IsDeleted)
SELECT @AdminID, 0, @AdminID, 0, 0, WalletID, 'VirtualBalance',
       Opening, Closing, Debit, 0, 0, 0, 'DEBIT',
       'NONE', 'Virtual balance reversal (set to 1,00,000)', '', '', @Now, @Now, 0
FROM @w;

-- 3. Virtual Balance page rows (negative amount = reversal)
DECLARE @vb TABLE (VirtualBalanceID int, WalletID int);
INSERT INTO VirtualBalances (UserID, Amount, WalletID, DOCType, OpeningBalance, ClosingBalance, DateTime)
OUTPUT inserted.VirtualBalanceID, inserted.WalletID INTO @vb
SELECT @AdminID, -Debit, WalletID, 'VirtualBalanceReversal', Opening, Closing, @Now FROM @w;
UPDATE w SET VBID = vb.VirtualBalanceID FROM @w w JOIN @vb vb ON vb.WalletID = w.WalletID;

-- 4. Books: reverse only what was booked
INSERT INTO AcctPostingOutbox (EventType, EventKey, EventDate, PayloadJson, Narration, Status, AttemptCount,
       LastAttemptOn, LastError, PostedVoucherID, DateTime, UpdatedateTime, IsDeleted)
SELECT 'WALLET_TOPUP_REVERSAL', 'WALLET_TOPUP_REVERSAL:VirtualBalance:' + CAST(VBID AS varchar(10)),
       CAST(@Now AS date), '{"Amount":' + CONVERT(varchar(30), CAST(BookReverse AS decimal(18,2))) + '}',
       'Float withdrawn from wallet ' + CAST(WalletID AS varchar(10)) + ' (VirtualBalance ' + CAST(VBID AS varchar(10)) + ')',
       'Pending', 0, NULL, '', 0, @Now, @Now, 0
FROM @w WHERE BookReverse > 0;

SELECT WalletID, Opening AS OpeningBalance, Debit AS Debited, Closing AS NewBalance,
       Booked AS BookedToBank, BookReverse AS BankReversal, VBID AS VirtualBalanceID FROM @w ORDER BY WalletID;

IF @Apply = 1 BEGIN COMMIT; PRINT 'APPLIED - committed.'; END
ELSE BEGIN ROLLBACK; PRINT 'DRY RUN - rolled back, nothing changed. Re-run with -v Apply=1.'; END

SELECT uw.WalletID, uw.Balance FROM UserWalletMasters uw WHERE uw.UserID = @AdminID ORDER BY uw.WalletID;
