/* ============================================================================
   RabiPay — payout-as-DMT provider + linked DMT-gateway seed
   ----------------------------------------------------------------------------
   RabiPay (api.rabipay.in, Kadyan Paygate India) is a CODED payout rail:
   every call carries two HS256 JWTs that expire 5 seconds after signing, so
   it lives in the Fino.RabiPayApi library, not in a URL template. Nothing
   here needs Request/Response rows — the library reads RabiPay's replies.

   No schema change. This script only SEEDS two data rows (idempotent):
     1. ProviderMasters "RabiPay Payout"   (Add API / API Providers)
          LoginID          = client_id
          Token            = client_secret   (signs both request JWTs)
          ProviderUniqueID = webhook jwt_secret (a DIFFERENT key — the one you
                             set in RabiPay's Developer Settings → Webhook)
          ProviderUrl      = blank → live; '.../gateway/sandbox' → test money
        Left INACTIVE with blank credentials. Secrets are never kept in source:
        type them in API Providers → Edit.
     2. DMTSettings "RabiPayPayout"  (Settings → DMT Settings)
          ProviderCode = 'RabiPay Payout' (the LINK to row 1)
          IsPayoutDMT  = 1  — payout rail: no sender registration, no OTP
          Sequence     = after every existing row, so it can never jump ahead
                         of a gateway already in service. Move it up in the
                         screen when RabiPay should take the traffic.
        Created INACTIVE.

   Re-runs never touch a row a client already has — including one they
   soft-deleted (that was their decision, not a missing row).

   Run:  sqlcmd -S "SERVER\INSTANCE" -d YourDb -E -C -I -i rabipay_provider_seed.sql
   Then: recycle the API app pool (settings are cached in-process).
   ============================================================================ */

SET NOCOUNT ON;

DECLARE @now      datetime2(7) = SYSUTCDATETIME();
DECLARE @provider varchar(150) = 'RabiPay Payout';
DECLARE @gateway  varchar(500) = 'RabiPayPayout';

/* ---- 1. Provider (API Providers / ProviderMasters) ------------------------ */
IF NOT EXISTS (SELECT 1 FROM dbo.ProviderMasters WHERE ProviderName = @provider)
BEGIN
    INSERT INTO dbo.ProviderMasters
          (ProviderName, ProviderUrl, ProviderUniqueID, IPAddress, IsDelete, IsActive, IsHLR,
           RechargeBalance, DMTBalance, ResponseGroupID, IsRealAPI, LoginID, Token, SupportNumber,
           LowBalanceAmount, [DateTime], UpdatedateTime, IsDeleted, CallbackKey)
    VALUES (@provider,
            '',          -- ProviderUrl: blank = live api.rabipay.in (append /sandbox to test)
            '',          -- ProviderUniqueID = webhook jwt_secret      <-- fill in
            '',          -- IPAddress: RabiPay's webhook source IP (blank = callback key is the lock)
            0,           -- IsDelete
            0,           -- IsActive: off until the credentials are filled in
            0,           -- IsHLR
            0, 0, 0,     -- RechargeBalance, DMTBalance, ResponseGroupID
            1,           -- IsRealAPI
            '',          -- LoginID = client_id                       <-- fill in
            '',          -- Token   = client_secret                   <-- fill in
            '',          -- SupportNumber
            1000,        -- LowBalanceAmount (alert below ₹1,000 in the RabiPay wallet)
            @now, @now,
            0,           -- IsDeleted
            '');         -- CallbackKey: issued when the callback URL is generated in the panel
    PRINT 'RabiPay Payout provider row created (inactive, no credentials).';
END
ELSE
    PRINT 'RabiPay Payout provider row already present - left as it is.';

/* ---- 2. Linked DMT gateway (Settings -> DMT Settings) ---------------------- */
IF NOT EXISTS (SELECT 1 FROM dbo.DMTSettings WHERE Name = @gateway OR ProviderCode = @provider)
BEGIN
    DECLARE @seq int = (SELECT ISNULL(MAX(Sequence), 0) + 1 FROM dbo.DMTSettings);

    INSERT INTO dbo.DMTSettings
        (Name, DisplayName, ProviderCode,
         IsActive, IsActiveForWebsite, IsNeft, IsCCF, IsPayoutDMT, IsExpressDMT,
         MinAmount, SplitAmount, SenderLimit, Sequence, [Mode],
         UserName, Token, WalletID, CallBackURL)
    VALUES
        (@gateway,
         'RabiPay Payout',
         @provider,                -- ProviderCode = ProviderMasters.ProviderName (the LINK)
         0,                        -- IsActive: INACTIVE until credentials are set
         1,                        -- IsActiveForWebsite
         1,                        -- IsNeft: RabiPay also takes NEFT / RTGS
         0,                        -- IsCCF
         1,                        -- IsPayoutDMT: payout rail, no sender registration
         0,                        -- IsExpressDMT
         1,                        -- MinAmount: RabiPay's minimum is ₹1
         0,                        -- SplitAmount
         500000,                   -- SenderLimit
         @seq,                     -- Sequence: after every existing gateway
         'IMPS/NEFT',              -- Mode
         '', '', '', '');          -- UserName, Token, WalletID, CallBackURL (unused: creds come from the provider row)
    PRINT CONCAT('DMTSettings RabiPayPayout created (inactive, Sequence ', @seq, ').');
END
ELSE
    PRINT 'DMTSettings RabiPayPayout already present - left as it is.';
GO

/* ---- 3. (Optional) credentials by script instead of the panel --------------
   Prefer API Providers → Edit, so the secrets are typed, not saved in a file.

UPDATE dbo.ProviderMasters
   SET LoginID          = '<client_id>',
       Token            = '<client_secret>',
       ProviderUniqueID = '<webhook jwt_secret>',
       IsActive         = 1,
       UpdatedateTime   = SYSUTCDATETIME()
 WHERE ProviderName = 'RabiPay Payout';

UPDATE dbo.DMTSettings SET IsActive = 1 WHERE Name = 'RabiPayPayout';
-- then recycle the API app pool
*/
