/* ============================================================================
   Eko (EPS v3) — provider rows + DMT gateway + AePS setting seed
   ----------------------------------------------------------------------------
   Eko is a CODED provider: every call is HMAC-SHA256 signed with a fresh
   millisecond timestamp, so it lives in the Fino.EkoApi library, not in a URL
   template. No Request/Response rows are needed.

   No schema change. This script only SEEDS data rows (idempotent), all
   INACTIVE with blank credentials — secrets are typed in the panel:

     ProviderMasters (API Providers)              one Eko account, one row per rail
       "Eko DMT"       DMT-Fino rail + AePS + UPI cash + admin utilities
       "Eko BBPS"      bill payments           (Provider Routing → BBPS)
       "Eko Recharge"  prepaid mobile / DTH    (Provider Routing → Recharge)
     Each row:
       LoginID          = initiator_id (registered mobile), optionally
                          "|<user_code>" for the account's own user code
                          e.g. 9962981729|20810200
       Token            = access_key   (only signs requests, never sent)
       ProviderUniqueID = developer_key
       ProviderUrl      = blank → production (api.eko.in/ekoicici/v3)
                          'https://staging.eko.in/ekoapi/v3' → UAT
     For the DMT-Levin rail instead of DMT-Fino, rename "Eko DMT" to
     "Eko DMT Levin" (the name decides) and update the DMT Settings link.

     DMTSettings "EkoDMT"   ProviderCode = 'Eko DMT'. Pure DMT: IsPayoutDMT = 0
                            (sender eKYC + recipient + OTP at Eko). Sequence
                            after every existing row; move it up to use it.

     AEPSSettings "Eko Fingpay"
                            PublicKey  = Fingpay's RSA public key (Base64,
                                         Eko Console → Credentials). Fingpay
                                         has no UAT, so there is no test key.
                            MerchantID = 'Eko DMT' (which Eko row to use)
                            Min/Max    = ₹100 / ₹10,000 per withdrawal

   BBPS / Recharge routes: Setting → Configuration, OpCode per operator =
     operator_id|category[|param1-name|param2-name]   e.g. 53|8, 190|8|district_discome
   (operator ids / categories: EkoLookup/BbpsOperators, EkoLookup/BbpsCategories)

   Run:  sqlcmd -S "SERVER\INSTANCE" -d YourDb -E -C -I -i eko_provider_seed.sql
   Then: recycle the API app pool (settings are cached in-process).
   Check: dotnet run --project tools/verify-eko   and   tools/probe-eko-uat
   ============================================================================ */

SET NOCOUNT ON;

DECLARE @now datetime2(7) = SYSUTCDATETIME();

/* ---- 1. Provider rows ----------------------------------------------------- */
DECLARE @rows TABLE (Name varchar(150), LowBalance int);
INSERT INTO @rows VALUES ('Eko DMT', 5000), ('Eko BBPS', 5000), ('Eko Recharge', 5000);

DECLARE @name varchar(150), @low int;
DECLARE c CURSOR LOCAL FAST_FORWARD FOR SELECT Name, LowBalance FROM @rows;
OPEN c;
FETCH NEXT FROM c INTO @name, @low;
WHILE @@FETCH_STATUS = 0
BEGIN
    IF NOT EXISTS (SELECT 1 FROM dbo.ProviderMasters WHERE ProviderName = @name)
    BEGIN
        INSERT INTO dbo.ProviderMasters
              (ProviderName, ProviderUrl, ProviderUniqueID, IPAddress, IsDelete, IsActive, IsHLR,
               RechargeBalance, DMTBalance, ResponseGroupID, IsRealAPI, LoginID, Token, SupportNumber,
               LowBalanceAmount, [DateTime], UpdatedateTime, IsDeleted, CallbackKey)
        VALUES (@name,
                '',      -- ProviderUrl: blank = production; staging.eko.in/ekoapi/v3 = UAT
                '',      -- ProviderUniqueID = developer_key          <-- fill in
                '',      -- IPAddress
                0, 0, 0, -- IsDelete, IsActive (off until filled in), IsHLR
                0, 0, 0, -- RechargeBalance, DMTBalance, ResponseGroupID
                1,       -- IsRealAPI
                '',      -- LoginID = initiator_id[|user_code]       <-- fill in
                '',      -- Token   = access_key                     <-- fill in
                '',      -- SupportNumber
                @low,
                @now, @now,
                0,       -- IsDeleted
                '');     -- CallbackKey
        PRINT CONCAT(@name, ' provider row created (inactive, no credentials).');
    END
    ELSE
        PRINT CONCAT(@name, ' provider row already present - left as it is.');
    FETCH NEXT FROM c INTO @name, @low;
END
CLOSE c;
DEALLOCATE c;

/* ---- 2. Linked DMT gateway (Settings -> DMT Settings) ---------------------- */
IF NOT EXISTS (SELECT 1 FROM dbo.DMTSettings WHERE Name = 'EkoDMT' OR ProviderCode IN ('Eko DMT', 'Eko DMT Levin'))
BEGIN
    DECLARE @seq int = (SELECT ISNULL(MAX(Sequence), 0) + 1 FROM dbo.DMTSettings);

    INSERT INTO dbo.DMTSettings
        (Name, DisplayName, ProviderCode,
         IsActive, IsActiveForWebsite, IsNeft, IsCCF, IsPayoutDMT, IsExpressDMT,
         MinAmount, SplitAmount, SenderLimit, Sequence, [Mode],
         UserName, Token, WalletID, CallBackURL)
    VALUES
        ('EkoDMT',
         'Eko DMT',
         'Eko DMT',                -- ProviderCode = ProviderMasters.ProviderName (the LINK)
         0,                        -- IsActive: INACTIVE until credentials are set
         1,                        -- IsActiveForWebsite
         0,                        -- IsNeft
         0,                        -- IsCCF
         0,                        -- IsPayoutDMT: PURE DMT (sender eKYC + recipient + OTP at Eko)
         0,                        -- IsExpressDMT
         100,                      -- MinAmount
         5000,                     -- SplitAmount: Eko caps a transfer at ₹5,000
         25000,                    -- SenderLimit: Eko's monthly limit after sender eKYC
         @seq,                     -- Sequence: after every existing gateway
         'IMPS',
         '', '', '', '');          -- UserName, Token, WalletID, CallBackURL (unused)
    PRINT CONCAT('DMTSettings EkoDMT created (inactive, Sequence ', @seq, ').');
END
ELSE
    PRINT 'DMTSettings EkoDMT already present - left as it is.';

/* ---- 3. AePS gateway (Settings -> AEPS Setting) ---------------------------- */
IF NOT EXISTS (SELECT 1 FROM dbo.AEPSSettings WHERE Name = 'Eko Fingpay')
BEGIN
    INSERT INTO dbo.AEPSSettings
        (Name, MerchantID, Token, Slat, PublicKey, IsActiveWeb, IsActive,
         MinimumAmount, MaximumAmount, DisplayName, Sequence, [Mode], IsMerchantVerify,
         [DateTime], UpdatedateTime, IsDeleted)
    VALUES
        ('Eko Fingpay',
         'Eko DMT',                -- MerchantID = which Eko provider row carries the keys
         '', '',                   -- Token, Slat (unused for Eko)
         '',                       -- PublicKey = Fingpay RSA public key      <-- fill in
         0,                        -- IsActiveWeb: AePS runs on the Android app
         0,                        -- IsActive: INACTIVE until the key is set
         100, 10000,               -- Min / Max per withdrawal
         'AePS (Eko)',
         (SELECT ISNULL(MAX(Sequence), 0) + 1 FROM dbo.AEPSSettings),
         'LIVE',
         0,
         @now, @now, 0);
    PRINT 'AEPSSettings Eko Fingpay created (inactive, no key).';
END
ELSE
    PRINT 'AEPSSettings Eko Fingpay already present - left as it is.';
GO

/* ---- 4. (Optional) credentials by script instead of the panel --------------
   Prefer API Providers → Edit, so the secrets are typed, not saved in a file.

UPDATE dbo.ProviderMasters
   SET LoginID          = '<initiator_id>|<user_code>',
       Token            = '<access_key>',
       ProviderUniqueID = '<developer_key>',
       IsActive         = 1,
       UpdatedateTime   = SYSUTCDATETIME()
 WHERE ProviderName IN ('Eko DMT', 'Eko BBPS', 'Eko Recharge');

UPDATE dbo.AEPSSettings SET PublicKey = '<fingpay key>', IsActive = 1 WHERE Name = 'Eko Fingpay';
UPDATE dbo.DMTSettings  SET IsActive = 1 WHERE Name = 'EkoDMT';
-- then recycle the API app pool
*/
