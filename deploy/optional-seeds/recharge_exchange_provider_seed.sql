/* ============================================================================
   Recharge Exchange - recharge provider seed (prepaid + DTH)
   ----------------------------------------------------------------------------
   api.RechargeExchange.com is a plain GET-URL API, so it is configured as DATA
   (a "template provider" - see Fino_API/Providers/README.md). No schema change.

     ProviderMasters         the gateway row ("API Providers")
                               LoginID = userid  (Dashboard)
                               Token   = token   (My Profile -> API Setting)
                             A callback key is generated, so the callback URL
                             to give Recharge Exchange exists straight away.
     ProviderDetails         recharge (prepaid + DTH) and complaint on
                             api.RechargeExchange.com; status and balance on
                             status.rechargeexchange.com - as they document it.
     ProviderResponseMasters SUCCESS / FAIL / PENDING (+ REFUND on enquiry).
     ProviderConfigurations  operator -> Recharge Exchange opcode (Live Operator list).
     OperatorSequences       appended LAST, so live routing does not change.

   CREDENTIALS ARE LEFT BLANK and the row stays INACTIVE - see the last step.
   Idempotent and re-runnable; matched on natural keys, never identity values.

   Run:  sqlcmd -S "SERVER\INSTANCE" -d YourDb -E -C -I -i recharge_exchange_provider_seed.sql
   ============================================================================ */

SET NOCOUNT ON;

DECLARE @now datetime2(7) = SYSUTCDATETIME();
DECLARE @provider varchar(150) = 'Recharge Exchange';
DECLARE @api    nvarchar(200) = N'https://api.rechargeexchange.com/API.asmx';
DECLARE @status nvarchar(200) = N'https://status.rechargeexchange.com/API.asmx';

/* ------------------------------------------------------- 1. the gateway row */
IF NOT EXISTS (SELECT 1 FROM dbo.ProviderMasters WHERE ProviderName = @provider AND IsDeleted = 0)
BEGIN
    INSERT INTO dbo.ProviderMasters
          (ProviderName, ProviderUrl, ProviderUniqueID, IPAddress, IsDelete, IsActive, IsHLR,
           RechargeBalance, DMTBalance, ResponseGroupID, IsRealAPI, LoginID, Token, SupportNumber,
           LowBalanceAmount, [DateTime], UpdatedateTime, IsDeleted, CallbackKey)
    VALUES (@provider, 'https://api.rechargeexchange.com', '', '', 0, 0, 0,
            0, 0, 0, 1, '', '', '', 100, @now, @now, 0,
            'pv_' + LOWER(CONVERT(varchar(24), CRYPT_GEN_RANDOM(12), 2)));

    PRINT 'Recharge Exchange provider row created (inactive, no credentials).';
END
ELSE
    PRINT 'Recharge Exchange provider row already present - left as it is.';

DECLARE @providerId int =
    (SELECT TOP 1 ProviderID FROM dbo.ProviderMasters WHERE ProviderName = @provider AND IsDeleted = 0);

/* A row created by an older run, or by hand, may have no key yet. */
UPDATE dbo.ProviderMasters
SET    CallbackKey = 'pv_' + LOWER(CONVERT(varchar(24), CRYPT_GEN_RANDOM(12), 2))
WHERE  ProviderID = @providerId AND ISNULL(CallbackKey, '') = '';

/* ----------------------------------------------------- 2. the endpoint rows */
/* The complaint is booked against THEIR referenceid, which only their reply
   carries - [REPLY:referenceid] reads it from the reply stored on the
   transaction. Their docs: only SUCCESS transactions can be complained.      */
DECLARE @recharge nvarchar(1000) = @api +
    N'/Transaction?userid=[LoginID]&token=[Token]&opcode=[OperatorCode]&number=[Number]&amount=[Amount]&transid=[RequestID]';

;WITH src (ServiceName, ServiceCategory, UrlType, ProviderURL) AS (
  SELECT * FROM (VALUES
    (N'Prepaid Recharge', N'Mobile Services', N'TRANSACTION', @recharge),
    (N'DTH Recharge',     N'DTH Services',    N'TRANSACTION', @recharge),
    (N'Prepaid Recharge', N'Mobile Services', N'STATUS',
       @status + N'/TransactionStatus?userid=[LoginID]&token=[Token]&transid=[RequestID]'),
    (N'Prepaid Recharge', N'Mobile Services', N'BALANCE',
       @status + N'/BalanceNew?userid=[LoginID]&token=[Token]'),
    (N'Prepaid Recharge', N'Mobile Services', N'COMPLAINT',
       @api + N'/Complain?userid=[UserName]&token=[Token]&referenceid=[REPLY:referenceid]&remark=[Remark]')
  ) v (ServiceName, ServiceCategory, UrlType, ProviderURL)
)
INSERT INTO dbo.ProviderDetails
      (ProviderID, ServiceID, UrlType, ProviderURL, MethodType, Balance, HeaderJson, DateFormat,
       IsActive, TransactionIDPrefix, [DateTime], UpdatedateTime, IsDeleted)
SELECT @providerId, s.ServiceID, src.UrlType, src.ProviderURL, N'GET', 0, '', '',
       1, '', @now, @now, 0
FROM   src
JOIN   dbo.ServiceMasters s
       ON s.Name = src.ServiceName AND s.ServiceCategory = src.ServiceCategory AND s.IsDeleted = 0
WHERE  NOT EXISTS (
    SELECT 1 FROM dbo.ProviderDetails d
    WHERE  d.ProviderID = @providerId AND d.ServiceID = s.ServiceID
      AND  d.UrlType = src.UrlType);  -- a row the client deleted stays deleted

PRINT CONCAT('Recharge Exchange endpoints added: ', @@ROWCOUNT);

/* --------------------------------------------- 3. how to read the replies */
/* SUCCESS, FAIL and PENDING all answer in the SAME shape. A real reply:
     {"status":"SUCCESS","message":"Transaction Success","transid":"2611...",
      "optransid":"234986722","referenceid":965135551,"number":"9003525026",
      "amount":219,"balance":0,"margin":2.00}
   The templates below are written in that real shape (bare numbers), the way
   the client's own panel had them, so the Response screen shows what is read:
       optransid   -> [RefID]      reference no. (the operator id)
       referenceid -> [TxnID]      their id (the complaint URL reads it back
                                   from the stored reply: [REPLY:referenceid])
       message     -> [Message]
       balance     -> [Balance]    provider closing balance
       margin      -> [Commission] provider commission, in RUPEES (used when
                                   Provider Setting -> Commission is left at 0)
   A template is the first reader, not the only one: when a reply is quoted
   differently or carries extra fields and the template does not match, the
   gateway still reads the same values out of the reply as JSON - so the rule
   never depends on the exact text. The operator id (optransid) is always the
   reference no., whichever reader found it.

   An enquiry may also say REFUND (their docs: pending -> fail is refunded)
   or UNKNOW (no transaction with this transid - nothing was taken).
   STATUS failures only count when the reply is transaction-shaped (carries
   number and amount): a bad-token / blocked reply to an ENQUIRY says nothing
   about the recharge, and refunding on it would refund delivered recharges.
   No fragment may contain a comma - the comma separates fragments.           */
DECLARE @txnTpl nvarchar(400) =
    N'{"status":"[Skip1]","message":"[Message]","transid":"[Skip2]","optransid":"[RefID]","referenceid":[TxnID],"number":"[Skip3]","amount":[Skip3],"balance":[Balance],"margin":[Commission]}';
DECLARE @stsTpl nvarchar(400) =
    N'{"status":"[Skip1]","message":"[Message]","optransid":"[RefID]","referenceid":"[TxnID]","number":"[Skip2]","amount":"[Skip3]","margin":[Commission]}';
DECLARE @balTpl nvarchar(400) =
    N'{"status":"SUCCESS","message":"[Message]","balance":"[Balance]","sellbalance":[Skip1]}';
DECLARE @msgTpl nvarchar(400) =
    N'"message":"[Message]"';

;WITH src (TextMustexits, Type, Status, Response) AS (
  SELECT * FROM (VALUES
    /* ---- the recharge call ---------------------------------------------- */
    (N'"status":"SUCCESS"', N'TRANSACTION', N'SUCCESS', @txnTpl),
    (N'"status":"PENDING"', N'TRANSACTION', N'PENDING', @txnTpl),
    (N'"status":"FAIL"',    N'TRANSACTION', N'FAILED',  @txnTpl),
    (N'"status":"FAILED"',  N'TRANSACTION', N'FAILED',  @txnTpl),

    /* ---- the status enquiry --------------------------------------------- */
    (N'"status":"SUCCESS","number","amount"', N'STATUS', N'SUCCESS', @stsTpl),
    (N'"status":"PENDING"',                   N'STATUS', N'PENDING', @stsTpl),
    (N'"status":"FAIL","number","amount"',    N'STATUS', N'FAILED',  @stsTpl),
    (N'"status":"FAILED","number","amount"',  N'STATUS', N'FAILED',  @stsTpl),
    (N'"status":"REFUND","number","amount"',  N'STATUS', N'FAILED',  @stsTpl),
    /* UNKNOW (their spelling): {"status":"UNKNOW","message":"..","optransid":"",
       "referenceid":"","number":"","amount":"0","margin":0}                  */
    (N'"status":"UNKNOW","number","amount"',  N'STATUS', N'FAILED',  @stsTpl),
    (N'"status":"UNKNOWN","number","amount"', N'STATUS', N'FAILED',  @stsTpl),

    /* ---- the wallet balance --------------------------------------------- */
    (N'"status":"SUCCESS"', N'BALANCE', N'SUCCESS', @balTpl),
    (N'"status":"FAIL"',    N'BALANCE', N'FAILED',  @msgTpl)
  ) v (TextMustexits, Type, Status, Response)
)
INSERT INTO dbo.ProviderResponseMasters
      (ProviderID, TextMustexits, Type, Status, Response, IsReference, IsActive,
       [DateTime], UpdatedateTime, IsDeleted)
SELECT @providerId, src.TextMustexits, src.Type, src.Status, src.Response, 0, 1, @now, @now, 0
FROM   src
WHERE  NOT EXISTS (
    SELECT 1 FROM dbo.ProviderResponseMasters r
    WHERE  r.ProviderID = @providerId AND r.TextMustexits = src.TextMustexits
      AND  r.Type = src.Type);  -- a rule the client deleted stays deleted

PRINT CONCAT('Recharge Exchange response rules added: ', @@ROWCOUNT);

/* Earlier cuts (27 Nov) left these rows with a blank template, or with a text
   template in the quoted doc shape. Bring exactly those up to the templates
   above - matched on that text, so a template the client wrote is left alone. */
UPDATE dbo.ProviderResponseMasters
SET    Response = CASE
           WHEN Type = N'TRANSACTION' THEN @txnTpl
           WHEN Type = N'STATUS'      THEN @stsTpl
           WHEN Type = N'BALANCE' AND Status = N'SUCCESS' THEN @balTpl
           ELSE @msgTpl END,
       UpdatedateTime = @now
WHERE  ProviderID = @providerId AND IsDeleted = 0
  AND  ISNULL(Response, N'') IN (
    N'',
    N'"transid":"[Skip1]","optransid":"[RefID]","referenceid":"[TxnID]"',
    N'"optransid":"[RefID]","referenceid":"[TxnID]"',
    N'"balance":"[Balance]"',
    N'"status":"[Skip1]","message":"[Message]","transid":"[Skip2]","optransid":"[RefID]","referenceid":"[TxnID]","number":"[Skip3]","amount":"[Skip3]","balance":"[Balance]"',
    N'"status":"[Skip1]","optransid":"[RefID]","referenceid":"[TxnID]","amount":"[Skip2]","number":"[Skip3]","message":"[Message]"')
  AND  NOT (Type = N'BALANCE' AND Status <> N'SUCCESS' AND Response = @msgTpl);
PRINT CONCAT('Recharge Exchange rule templates brought up to date: ', @@ROWCOUNT);

/* ------------------------------------------ 4. operators and opcodes */
/* From their "Live Operator" table (the OperatorList sample above it in their
   docs uses different numbers - the live table is the one to trust; re-check
   with .../API.asmx/OperatorList once credentials work).
   BSNL: 12 = Talktime (top-up). 11 = Special Tariff (STV) is not mapped - this
   install has one BSNL operator; change the code to 11 if STV is what sells.  */
;WITH src (ServiceName, ServiceCategory, OperatorName, OpCode) AS (
  SELECT * FROM (VALUES
    (N'Prepaid Recharge', N'Mobile Services', N'Airtel',             N'10'),
    (N'Prepaid Recharge', N'Mobile Services', N'BSNL',               N'12'),
    (N'Prepaid Recharge', N'Mobile Services', N'Reliance Jio',       N'14'),
    (N'Prepaid Recharge', N'Mobile Services', N'Vodafone Idea (Vi)', N'15'),
    (N'DTH Recharge',     N'DTH Services',    N'Airtel Digital TV',  N'16'),
    (N'DTH Recharge',     N'DTH Services',    N'Dish TV',            N'17'),
    (N'DTH Recharge',     N'DTH Services',    N'Sun Direct',         N'18'),
    (N'DTH Recharge',     N'DTH Services',    N'Tata Play',          N'19'),
    (N'DTH Recharge',     N'DTH Services',    N'd2h',                N'20')
  ) v (ServiceName, ServiceCategory, OperatorName, OpCode)
)
INSERT INTO dbo.ProviderConfigurations
      (OperatorID, ProviderID, ServiceID, OpCode, Type, Lapu, Quantity, AdminComm, AdminCommType,
       IsActive, CommissionCategory, PendingCount, PendingInMinute, FailCount, FailInMinute,
       [DateTime], UpdatedateTime, IsDeleted)
SELECT o.OperatorID, @providerId, s.ServiceID, src.OpCode, '', '', 0, 0, 'Fix',
       1, '', 0, 0, 0, 0, @now, @now, 0
FROM   src
JOIN   dbo.ServiceMasters s
       ON s.Name = src.ServiceName AND s.ServiceCategory = src.ServiceCategory AND s.IsDeleted = 0
JOIN   dbo.OperatorMasters o
       ON o.ServiceID = s.ServiceID AND o.OperatorName = src.OperatorName AND o.IsDeleted = 0
WHERE  NOT EXISTS (
    SELECT 1 FROM dbo.ProviderConfigurations c
    WHERE  c.ProviderID = @providerId AND c.OperatorID = o.OperatorID);  -- a code the client deleted stays deleted

PRINT CONCAT('Recharge Exchange operator routes added: ', @@ROWCOUNT);

/* ------------------------------------- 5. the switching order per operator */
INSERT INTO dbo.OperatorSequences (ServiceID, OperatorID, ProviderID, [Count], [DateTime], UpdatedateTime, IsDeleted)
SELECT c.ServiceID, c.OperatorID, c.ProviderID,
       ISNULL((SELECT MAX(q.[Count]) FROM dbo.OperatorSequences q
               WHERE q.OperatorID = c.OperatorID AND q.IsDeleted = 0), 0) + 1,
       @now, @now, 0
FROM   dbo.ProviderConfigurations c
WHERE  c.ProviderID = @providerId AND c.IsDeleted = 0
  AND  NOT EXISTS (
    SELECT 1 FROM dbo.OperatorSequences q
    WHERE  q.OperatorID = c.OperatorID AND q.ProviderID = c.ProviderID);  -- a route the client removed stays removed

PRINT CONCAT('Recharge Exchange switching rows added: ', @@ROWCOUNT);

SELECT 'Callback URL for Recharge Exchange' AS Note,
       'https://<api host>/api/Callback/p/' + CallbackKey AS CallbackUrl
FROM   dbo.ProviderMasters WHERE ProviderID = @providerId;

/* ============================================================================
   LAST STEP - the client's own credentials, then switch it on.

   Panel: API Providers -> Recharge Exchange -> Edit (Login ID = userid,
   API token = token), Active. Give Recharge Exchange the callback URL printed
   above, and put their server IP on the provider row (the callback is
   unsigned - the key and that IP are its only lock).

   DO NOT use "Resend" on a Recharge Exchange transaction: it repeats the same
   transid and their docs say a duplicate transid is not their responsibility.
   Recycle the API app pool after running this on a live install.
   ============================================================================ */
