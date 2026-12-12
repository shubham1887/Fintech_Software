/*
    12 Nov 2026 issue list. Idempotent: safe to run twice; the second run changes nothing.

      1. ProviderMasters.IsManualHold - a provider that is a manual desk, not an API. Placed in a
         switching sequence after the real providers, a transaction that reaches it is held
         PENDING for the admin instead of failing (a provider without response rules is skipped).

      2. CashCollectionMasters.IsCashCollectionEnabled + Key Setting
         CashCollectionSelectedUsersOnly - the admin picks which users have the cash-collection
         (credit) facility. On the first run the flag is switched on for every account that
         already carries a balance or an explicit limit, so nobody's existing book stops working.

      3. Key Setting IsSenderOTP - DMT: true = a new sender gets an OTP that must be entered
         before the beneficiaries open; false = registered and usable at once.

      4. SMS templates reworded. A template is replaced only while it still holds the text this
         product shipped - anything an admin edited is left exactly as it is. None carries a DLT
         template id yet; each must be registered with the operator before live SMS delivery.

    Run by hand: sqlcmd -S localhost\SQLEXPRESS -d <db> -E -C -I -i <this file>
*/
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
GO

-- 1 ── Manual hold provider ──────────────────────────────────────────────────────────────
IF COL_LENGTH('dbo.ProviderMasters', 'IsManualHold') IS NULL
    ALTER TABLE dbo.ProviderMasters ADD IsManualHold bit NOT NULL
        CONSTRAINT DF_ProviderMasters_IsManualHold DEFAULT (0);
GO

-- 2 ── Per-user cash-collection access ───────────────────────────────────────────────────
IF COL_LENGTH('dbo.CashCollectionMasters', 'IsCashCollectionEnabled') IS NULL
BEGIN
    ALTER TABLE dbo.CashCollectionMasters ADD IsCashCollectionEnabled bit NOT NULL
        CONSTRAINT DF_CashCollectionMasters_IsCashCollectionEnabled DEFAULT (0);
    -- Only on the run that adds the column: keep every existing credit book working.
    EXEC (N'UPDATE dbo.CashCollectionMasters SET IsCashCollectionEnabled = 1
            WHERE IsDeleted = 0 AND (Outstanding <> 0 OR HasExplicitLimit = 1)');
END
GO

IF NOT EXISTS (SELECT 1 FROM dbo.SettingMasters WHERE [Key] = 'CashCollectionSelectedUsersOnly')
    INSERT INTO dbo.SettingMasters ([Key], [Value], IsOn, IsSecure, [Description], IsPassword, [DateTime], UpdatedateTime, IsDeleted)
    VALUES ('CashCollectionSelectedUsersOnly', 'true', 1, 0,
            'Cash collection (credit) only for the users an admin enables on Funds > Outstanding. Off = every user has it.',
            0, SYSUTCDATETIME(), SYSUTCDATETIME(), 0);
GO

-- 3 ── DMT sender OTP ────────────────────────────────────────────────────────────────────
IF NOT EXISTS (SELECT 1 FROM dbo.SettingMasters WHERE [Key] = 'IsSenderOTP')
    INSERT INTO dbo.SettingMasters ([Key], [Value], IsOn, IsSecure, [Description], IsPassword, [DateTime], UpdatedateTime, IsDeleted)
    VALUES ('IsSenderOTP', 'true', 1, 0,
            'DMT: send an OTP to a new sender and require it before the beneficiaries open (true/false).',
            0, SYSUTCDATETIME(), SYSUTCDATETIME(), 0);
GO

-- 4 ── SMS templates ─────────────────────────────────────────────────────────────────────
DECLARE @t TABLE ([Type] varchar(100), OldText varchar(500), NewText varchar(500));
INSERT INTO @t VALUES
('Account Activated', 'Dear {CustomerName}, your account has been ACTIVATED. You can sign in and transact again.',
 'Dear {CustomerName}, your {AppName} account is now active. You can sign in and resume transactions. For help, call {SupportNo}. - {AppName}'),
('Account Deactivated', 'Dear {CustomerName}, your account has been DEACTIVATED. Please contact your service provider.',
 'Dear {CustomerName}, your {AppName} account has been deactivated. Please contact your distributor or call {SupportNo} for assistance. - {AppName}'),
('Login OTP', '{OTP} is your {AppName} login OTP. Valid for 10 minutes. Do not share it with anyone for security reasons.',
 '{OTP} is your login OTP. It is valid for 10 minutes. Do not share it with anyone, including our staff. - {AppName}'),
('Forgot Password OTP', '{OTP} is your OTP to reset your {AppName} password. Valid for 10 minutes. Do not share with anyone.',
 '{OTP} is your OTP to reset your password. It is valid for 10 minutes. Do not share it with anyone. - {AppName}'),
('Password Changed', 'Your {AppName} password was changed on {Date}. If this was not you, contact support immediately at {SupportNo}.',
 'Your password was changed on {Date}. If you did not make this change, call {SupportNo} immediately. - {AppName}'),
('New Login Credentials', 'Welcome to {AppName}! Login ID: {Number}, Password: {Password}. Please change your password after first login.',
 'Welcome to {AppName}. Login ID: {Number}, Password: {Password}. Please change your password after your first sign-in. - {AppName}'),
('Recharge Success', 'Recharge SUCCESS. {Operator} {Number} recharged with Rs.{Amount}. Txn ID: {TxnID}. Wallet bal: Rs.{Balance}. - {AppName}',
 'Recharge successful: {Operator} {Number}, Rs.{Amount}. Txn ID {TxnID}. Wallet balance Rs.{Balance}. - {AppName}'),
('Recharge Failed', 'Recharge FAILED for {Operator} {Number} of Rs.{Amount}. Amount refunded to your wallet. Txn ID: {TxnID}. - {AppName}',
 'Recharge failed: {Operator} {Number}, Rs.{Amount}. The amount has been refunded to your wallet. Txn ID {TxnID}. - {AppName}'),
('Recharge Pending', 'Your recharge of Rs.{Amount} for {Operator} {Number} is PENDING. Txn ID: {TxnID}. We will update you shortly. - {AppName}',
 'Recharge in process: {Operator} {Number}, Rs.{Amount}. Txn ID {TxnID}. We will notify you once it is confirmed. - {AppName}'),
('Bill Payment Success', 'Bill payment SUCCESS. {Operator} bill of Rs.{Amount} paid for {Number}. Txn ID: {TxnID}. Wallet bal: Rs.{Balance}. - {AppName}',
 'Bill payment successful: {Operator} for {Number}, Rs.{Amount}. Txn ID {TxnID}. Wallet balance Rs.{Balance}. - {AppName}'),
('Money Transfer Success', 'Rs.{Amount} sent successfully to A/c {Number}. UTR/Txn ID: {TxnID}. Wallet bal: Rs.{Balance}. - {AppName}',
 'Money transfer successful: Rs.{Amount} to A/c {Number}. UTR/Txn ID {TxnID}. Wallet balance Rs.{Balance}. - {AppName}'),
('Money Transfer Failed', 'Money transfer of Rs.{Amount} to A/c {Number} FAILED. Amount refunded to your wallet. Txn ID: {TxnID}. - {AppName}',
 'Money transfer failed: Rs.{Amount} to A/c {Number}. The amount has been refunded to your wallet. Txn ID {TxnID}. - {AppName}'),
('AEPS Withdrawal', 'AEPS cash withdrawal of Rs.{Amount} successful. Txn ID: {TxnID}. Available bal: Rs.{Balance}. - {AppName}',
 'AEPS cash withdrawal successful: Rs.{Amount}. Txn ID {TxnID}. Available balance Rs.{Balance}. - {AppName}'),
('Fund Request Raised', 'Your fund request of Rs.{Amount} has been submitted. You will be notified once it is approved. - {AppName}',
 'Your fund request of Rs.{Amount} has been received and is under review. We will notify you once it is processed. - {AppName}'),
('Fund Request Approved', 'Your fund request of Rs.{Amount} is APPROVED. Rs.{Amount} credited to your wallet. New bal: Rs.{Balance}. - {AppName}',
 'Your fund request of Rs.{Amount} has been approved and credited to your wallet. Updated balance Rs.{Balance}. - {AppName}'),
('Fund Request Rejected', 'Your fund request of Rs.{Amount} was REJECTED. Reason: {Remark}. Please contact your upline for details. - {AppName}',
 'Your fund request of Rs.{Amount} could not be approved. Reason: {Remark}. Please contact your upline for details. - {AppName}'),
('Wallet Credited', 'Rs.{Amount} credited to your {AppName} wallet on {Date}. New balance: Rs.{Balance}. Ref: {TxnID}.',
 'Rs.{Amount} has been credited to your wallet on {Date}. Ref {TxnID}. Updated balance Rs.{Balance}. - {AppName}'),
('Wallet Debited', 'Rs.{Amount} debited from your {AppName} wallet on {Date}. New balance: Rs.{Balance}. Ref: {TxnID}.',
 'Rs.{Amount} has been debited from your wallet on {Date}. Ref {TxnID}. Updated balance Rs.{Balance}. - {AppName}'),
('Low Balance Alert', 'Low balance alert! Your {AppName} wallet balance is Rs.{Balance}. Please add funds to continue transactions.',
 'Low balance alert: your wallet balance is Rs.{Balance}. Please add funds to continue transacting without interruption. - {AppName}'),
('Complaint Registered', 'Your complaint for Txn ID {TxnID} is registered. We will resolve it within 24-48 hours. - {AppName}',
 'Your complaint for Txn ID {TxnID} has been registered. Our team will resolve it within 24-48 hours. - {AppName}'),
('Complaint Resolved', 'Your complaint for Txn ID {TxnID} has been RESOLVED. Thank you for your patience. - {AppName}',
 'Your complaint for Txn ID {TxnID} has been resolved. Thank you for your patience. - {AppName}'),
('KYC Approved', 'Congratulations {CustomerName}! Your KYC is APPROVED. All services are now active on {AppName}.',
 'Dear {CustomerName}, your KYC has been approved. All services are now active on your account. - {AppName}'),
('KYC Rejected', 'Your KYC was REJECTED. Reason: {Remark}. Please re-submit your documents on {AppName}.',
 'Your KYC could not be approved. Reason: {Remark}. Please re-submit your documents to continue. - {AppName}'),
('New User Added', 'A new user {CustomerName} ({Number}) has been added under your network on {AppName}.',
 'A new user, {CustomerName} ({Number}), has been added to your network. - {AppName}'),
('Bill Payment Failed', 'Bill payment failed. {Operator} bill of Rs.{Amount} for {Number} could not be completed and the amount is refunded to your wallet. Txn ID {TxnID}. - {AppName}',
 'Bill payment failed: {Operator} for {Number}, Rs.{Amount}. The amount has been refunded to your wallet. Txn ID {TxnID}. - {AppName}'),
('Welcome / Registration', 'Welcome to {AppName}, {CustomerName}. Your account is active - recharges, bill payments and money transfer are ready to use.',
 'Welcome to {AppName}, {CustomerName}. Your account is active. Recharge, bill payment and money transfer services are ready to use. - {AppName}'),
('Outstanding Credited', 'Rs.{Amount} credit given by {ParentName}. Your total outstanding is now Rs.{Outstanding}. - {AppName}',
 'Rs.{Amount} has been given to you on credit by {ParentName}. Your total outstanding is now Rs.{Outstanding}. - {AppName}'),
('Outstanding Debited', 'Rs.{Amount} received against your outstanding. Balance outstanding Rs.{Outstanding}. - {AppName}',
 'Rs.{Amount} has been received against your outstanding. Balance outstanding: Rs.{Outstanding}. Thank you. - {AppName}');

-- The OTP templates whose shipped text carried a long dash or other punctuation are matched on
-- their opening words plus the token set, so a reworded admin copy is still never touched.
UPDATE m SET m.SmsMessage = t.NewText, m.UpdatedateTime = SYSUTCDATETIME()
FROM dbo.MessageSettings m
JOIN @t t ON t.[Type] = m.[Type]
            -- Binary: the database collation is case-insensitive, and "RESOLVED" -> "resolved"
            -- would otherwise match its own replacement on every later run.
            AND m.SmsMessage COLLATE Latin1_General_BIN = t.OldText COLLATE Latin1_General_BIN
            AND m.SmsMessage COLLATE Latin1_General_BIN <> t.NewText COLLATE Latin1_General_BIN;
PRINT CONCAT('SMS templates reworded: ', @@ROWCOUNT);

DECLARE @o TABLE ([Type] varchar(100), Prefix varchar(200), NewText varchar(500));
INSERT INTO @o VALUES
('API Token', '{OTP} is your OTP to generate a new API token on {AppName}. Valid for 10 minutes.',
 '{OTP} is your OTP to generate a new API token. It is valid for 10 minutes and gives access to your API credentials - do not share it with anyone. - {AppName}'),
('Beneficiary Registration', '{OTP} is your OTP to confirm the new beneficiary you added for money transfer on {AppName}.',
 '{OTP} is your OTP to add a new money transfer beneficiary. It is valid for 10 minutes. Do not share it with anyone. - {AppName}'),
('Forgot MPIN OTP', '{OTP} is your OTP to reset your {AppName} MPIN. Valid for 10 minutes.',
 '{OTP} is your OTP to reset your MPIN. It is valid for 10 minutes. Your MPIN authorises payments - do not share this OTP. - {AppName}'),
('Fund Reverse OTP', '{OTP} is your OTP to authorise a reversal of Rs.{Amount} from your {AppName} wallet.',
 '{OTP} is your OTP to authorise a reversal of Rs.{Amount} from your wallet. It is valid for 10 minutes. Do not share it with anyone. - {AppName}'),
('Fund Reverse Request Raised', 'A reversal of Rs.{Amount} from your {AppName} wallet has been requested and is awaiting approval.',
 'A reversal of Rs.{Amount} from your wallet has been requested and is awaiting approval. Remark: {Remark}. - {AppName}'),
('MPIN Changed', 'Your {AppName} MPIN was changed on {DateTime}.',
 'Your MPIN was changed on {DateTime}. If you did not make this change, call {SupportNo} immediately. - {AppName}'),
('New Device OTP', '{OTP} is your OTP to approve a sign-in from a new device on {AppName}.',
 '{OTP} is your OTP to approve a sign-in from a new device. It is valid for 10 minutes. If this was not you, change your password now. - {AppName}'),
('PIN OTP', '{OTP} is your OTP to set your {AppName} MPIN. Valid for 10 minutes.',
 '{OTP} is your OTP to set your MPIN. It is valid for 10 minutes. Your MPIN authorises payments - do not share this OTP. - {AppName}'),
('Registration OTP', '{OTP} is your OTP to verify your mobile number with {AppName}.',
 '{OTP} is your OTP to verify your mobile number. It is valid for 10 minutes. Do not share it with anyone. - {AppName}'),
('Secure IP', '{OTP} is your OTP to change the whitelisted IP addresses on your {AppName} API account.',
 '{OTP} is your OTP to update the whitelisted IP addresses on your API account. It is valid for 10 minutes. Do not share it with anyone. - {AppName}'),
('Sender Registration', '{OTP} is your OTP to complete money transfer registration with {AppName}.',
 '{OTP} is your OTP to register as a money transfer sender. It is valid for 10 minutes. Do not share it with anyone. - {AppName}'),
('Outstanding Reminder', 'Reminder: Rs.{Outstanding} is outstanding on your account with {ParentName}.',
 'Reminder: Rs.{Outstanding} is outstanding on your account with {ParentName}. Please clear it at the earliest. - {AppName}');

UPDATE m SET m.SmsMessage = o.NewText, m.UpdatedateTime = SYSUTCDATETIME()
FROM dbo.MessageSettings m
JOIN @o o ON o.[Type] = m.[Type]
WHERE LEFT(m.SmsMessage, LEN(o.Prefix)) COLLATE Latin1_General_BIN = o.Prefix COLLATE Latin1_General_BIN
  AND m.SmsMessage COLLATE Latin1_General_BIN <> o.NewText COLLATE Latin1_General_BIN;
PRINT CONCAT('OTP / notice templates reworded: ', @@ROWCOUNT);
GO

SELECT COL_LENGTH('dbo.ProviderMasters', 'IsManualHold') AS ManualHoldColumn,
       COL_LENGTH('dbo.CashCollectionMasters', 'IsCashCollectionEnabled') AS CashAccessColumn;
SELECT [Key], [Value], IsOn FROM dbo.SettingMasters WHERE [Key] IN ('IsSenderOTP', 'CashCollectionSelectedUsersOnly');
GO
