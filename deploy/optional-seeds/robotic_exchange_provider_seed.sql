/* ============================================================================
   Robotic Exchange - recharge provider seed (prepaid + DTH)
   ----------------------------------------------------------------------------
   api.roboticexchange.in is a plain GET-URL API, so it is configured as DATA
   (a "template provider" - see Fino_API/Providers/README.md). No schema change.

     ProviderMasters         the gateway row ("API Providers")
                               LoginID = Apimember_id   (e.g. 4091)
                               Token   = Api_password
     ProviderDetails         recharge (prepaid + DTH), status, balance and
                             complaint endpoints. [LoginID]/[Token] are filled
                             from ProviderMasters at call time.
     ProviderResponseMasters how the replies map to SUCCESS / FAILED / PENDING.
     ProviderConfigurations  operator -> Robotic operator code (AT, JO, VI ...).
     OperatorSequences       Robotic added AFTER whatever is already first, so
                             live routing does not change until the admin moves
                             it up in Provider Routing.

   Circle: the recharge URL sends Circle=[Circle|50]. [Circle] is the circle
   code the recharge screen detected or the retailer picked (the plan-API code
   list, which is Robotic's list too); when it is unknown, 50 = "All" is sent.

   CREDENTIALS ARE LEFT BLANK and the row stays INACTIVE - see the last step.

   Idempotent and re-runnable; matched on natural keys, never identity values.
   Needs 47_seed_service_and_operator_catalogue.sql to have run first.

   Run:  sqlcmd -S "SERVER\INSTANCE" -d YourDb -E -C -I -i robotic_exchange_provider_seed.sql
   ============================================================================ */

SET NOCOUNT ON;

DECLARE @now datetime2(7) = SYSUTCDATETIME();
DECLARE @provider varchar(150) = 'Robotic Exchange';
DECLARE @base nvarchar(200) = N'https://api.roboticexchange.in/Robotics/webservice';

/* ------------------------------------------------------- 1. the gateway row */
IF NOT EXISTS (SELECT 1 FROM dbo.ProviderMasters WHERE ProviderName = @provider AND IsDeleted = 0)
BEGIN
    INSERT INTO dbo.ProviderMasters
          (ProviderName, ProviderUrl, ProviderUniqueID, IPAddress, IsDelete, IsActive, IsHLR,
           RechargeBalance, DMTBalance, ResponseGroupID, IsRealAPI, LoginID, Token, SupportNumber,
           LowBalanceAmount, [DateTime], UpdatedateTime, IsDeleted, CallbackKey)
    VALUES (@provider, 'https://api.roboticexchange.in', '', '', 0, 0, 0,
            0, 0, 0, 1, '', '', '', 100, @now, @now, 0, '');

    PRINT 'Robotic Exchange provider row created (inactive, no credentials).';
END
ELSE
    PRINT 'Robotic Exchange provider row already present - left as it is.';

DECLARE @providerId int =
    (SELECT TOP 1 ProviderID FROM dbo.ProviderMasters WHERE ProviderName = @provider AND IsDeleted = 0);

/* ----------------------------------------------------- 2. the endpoint rows */
/* TRANSACTION needs one row per service (the gateway matches it exactly).
   STATUS / BALANCE / COMPLAINT are account-wide - one row serves both.
   The complaint URL uses the complaint screen's own placeholders
   ([UserName] [Token] [ProviderRequestID] [ReferenceNo] [Remark]).            */
DECLARE @recharge nvarchar(1000) = @base +
    N'/GetMobileRecharge?Apimember_id=[LoginID]&Api_password=[Token]&Mobile_no=[Number]&Operator_code=[OperatorCode]&Amount=[Amount]&Member_request_txnid=[RequestID]&Circle=[Circle|50]&OfferCheck=OFF';

;WITH src (ServiceName, ServiceCategory, UrlType, ProviderURL) AS (
  SELECT * FROM (VALUES
    (N'Prepaid Recharge', N'Mobile Services', N'TRANSACTION', @recharge),
    (N'DTH Recharge',     N'DTH Services',    N'TRANSACTION', @recharge),
    (N'Prepaid Recharge', N'Mobile Services', N'STATUS',
       @base + N'/GetStatus?Apimember_id=[LoginID]&Api_password=[Token]&Member_request_txnid=[RequestID]'),
    (N'Prepaid Recharge', N'Mobile Services', N'BALANCE',
       @base + N'/GetWalletBalance?Apimember_id=[LoginID]&Api_password=[Token]'),
    (N'Prepaid Recharge', N'Mobile Services', N'COMPLAINT',
       @base + N'/RechargeComplaint?Apimember_id=[UserName]&Api_password=[Token]&Member_request_txnid=[ProviderRequestID]&OurRefTxnId=[ReferenceNo]&ComplaintReason=[Remark]')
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

PRINT CONCAT('Robotic Exchange endpoints added: ', @@ROWCOUNT);

/* --------------------------------------------- 3. how to read the replies */
/* Recharge and status replies are one flat JSON object:
     {"ERROR":"0","STATUS":1,"ORDERID":"..","OPTRANSID":"..","MEMBERREQID":"..",
      "MESSAGE":"..","COMMISSION":null,"MOBILENO":"..","AMOUNT":"..",
      "LAPUNO":"..","OPNINGBAL":"..","CLOSINGBAL":".."}
   STATUS 1 = success, 2 = processing, 3 = failed.

   The rule with MORE fragments wins, which is how the exceptions below beat
   the plain STATUS rules (rules matched against the client's own panel):

   TRANSACTION
     - Duplicate request (16), duplicate resend (27), "request is processed"
       (30) and "contact administrator" (31) are HELD, not failed: a resend
       reuses the same request id, so "duplicate" can mean the first one is
       live, and a refund then would pay twice.
     - Internal error (6) with STATUS 3 FAILS, as the client's panel has it.
   STATUS
     - ERROR 5 with STATUS 2 is a failure, not processing (client's panel).
     - A failure otherwise only counts when the reply is transaction-shaped
       (carries MOBILENO and AMOUNT). An auth / IP / "no record" error on the
       ENQUIRY says nothing about the recharge, and refunding on it would
       refund recharges that went through. Such replies match nothing ->
       PENDING.

   A reply that matches no rule is held as PENDING - money only moves on an
   explicit match. Balances / message not captured by a template are read by
   the gateway's JSON backfill (OPNINGBAL / CLOSINGBAL included).
   No fragment may contain a comma - the comma separates fragments.           */
/* Templates are the WHOLE JSON reply, written the way the client's own panel
   has them. Placeholders carry no quotes ("ORDERID":[TxnID]) so a value reads
   whether Robotic sends it quoted or as a bare number - quotes are trimmed.
     OPTRANSID -> [RefID]    reference no. (the operator id)
     ORDERID   -> [TxnID]    Robotic's own order id
     MESSAGE   -> [Message]
     OPNINGBAL / CLOSINGBAL  -> provider opening / closing balance
   The recharge reply is the live shape (with CALLBACKID and BUYERCOMMISSION);
   the enquiry reply ends at LAPUNO. A reply in another shape still settles on
   its status, and the JSON backfill then reads the same values.
   #E# / #S# below are the ERROR / STATUS values each rule's template shows.  */
DECLARE @txnTpl nvarchar(600) =
    N'{"ERROR":#E#,"STATUS":#S#,"ORDERID":[TxnID],"OPTRANSID":[RefID],"MEMBERREQID":[Skip1],"MESSAGE":[Message],"COMMISSION":[Skip2],"MOBILENO":[Skip3],"AMOUNT":[Skip3],"LAPUNO":[Skip3],"OPNINGBAL":[OpeningBalance],"CLOSINGBAL":[ClosingBalance],"CALLBACKID":[Skip3],"BUYERCOMMISSION":[Skip3]}';
DECLARE @stsTpl nvarchar(600) =
    N'{"ERROR":#E#,"STATUS":#S#,"ORDERID":[TxnID],"OPTRANSID":[RefID],"MEMBERREQID":[Skip1],"MESSAGE":[Message],"COMMISSION":[Skip2],"MOBILENO":[Skip3],"AMOUNT":[Skip3],"LAPUNO":[Skip3]}';
DECLARE @balTpl nvarchar(600) =
    N'{"Errorcode":"0","Status":1,"Message":[Message],"BuyerWalletBalance":[Balance],"SellerWalletBalance":[Skip1]}';
DECLARE @balFailTpl nvarchar(600) =
    N'{"Errorcode":[Skip1],"Status":3,"Message":[Message]}';

DECLARE @rules TABLE (TextMustexits nvarchar(200), Type nvarchar(20), Status nvarchar(20), Response nvarchar(600));
INSERT INTO @rules (TextMustexits, Type, Status, Response)
SELECT v.TextMustexits, v.Type, v.Status,
       CASE WHEN v.Tpl = 'T' THEN REPLACE(REPLACE(@txnTpl, N'#E#', v.E), N'#S#', v.S)
            WHEN v.Tpl = 'S' THEN REPLACE(REPLACE(@stsTpl, N'#E#', v.E), N'#S#', v.S)
            WHEN v.Tpl = 'B' THEN @balTpl
            ELSE @balFailTpl END
FROM (VALUES
    /* ---- the recharge call ---------------------------------------------- */
    (N'"ERROR":"0","STATUS":1',   N'TRANSACTION', N'SUCCESS', 'T', N'"0"',     N'1'),
    (N'"ERROR":"0","STATUS":"1"', N'TRANSACTION', N'SUCCESS', 'T', N'"0"',     N'"1"'),
    (N'"STATUS":2',               N'TRANSACTION', N'PENDING', 'T', N'[Skip1]', N'2'),
    (N'"STATUS":"2"',             N'TRANSACTION', N'PENDING', 'T', N'[Skip1]', N'"2"'),
    (N'"STATUS":3',               N'TRANSACTION', N'FAILED',  'T', N'[Skip1]', N'3'),
    (N'"STATUS":"3"',             N'TRANSACTION', N'FAILED',  'T', N'[Skip1]', N'"3"'),
    (N'"ERROR":"16","MESSAGE"',   N'TRANSACTION', N'PENDING', 'T', N'"16"',    N'[Skip2]'),
    (N'"ERROR":"27","MESSAGE"',   N'TRANSACTION', N'PENDING', 'T', N'"27"',    N'[Skip2]'),
    (N'"ERROR":"30","MESSAGE"',   N'TRANSACTION', N'PENDING', 'T', N'"30"',    N'[Skip2]'),
    /* ERROR 6 (internal error) FAILS, as the client's own panel has it.      */
    (N'"ERROR":"6","MESSAGE"',    N'TRANSACTION', N'FAILED',  'T', N'"6"',     N'[Skip2]'),
    (N'"ERROR":"31","MESSAGE"',   N'TRANSACTION', N'PENDING', 'T', N'"31"',    N'[Skip2]'),

    /* ---- the status enquiry (Robotic quotes STATUS here: "STATUS":"1") ---- */
    (N'"ERROR":"0","STATUS":1',   N'STATUS', N'SUCCESS', 'S', N'"0"',     N'1'),
    (N'"ERROR":"0","STATUS":"1"', N'STATUS', N'SUCCESS', 'S', N'"0"',     N'"1"'),
    (N'"STATUS":2',               N'STATUS', N'PENDING', 'S', N'[Skip1]', N'2'),
    (N'"STATUS":"2"',             N'STATUS', N'PENDING', 'S', N'[Skip1]', N'"2"'),
    (N'"STATUS":3,"MOBILENO","AMOUNT"',   N'STATUS', N'FAILED', 'S', N'[Skip1]', N'3'),
    (N'"STATUS":"3","MOBILENO","AMOUNT"', N'STATUS', N'FAILED', 'S', N'[Skip1]', N'"3"'),
    /* ERROR 5 + STATUS 2 on the enquiry is a failure (client's panel).       */
    (N'"ERROR":"5","STATUS":"2"', N'STATUS', N'FAILED', 'S', N'"5"', N'"2"'),
    (N'"ERROR":"5","STATUS":2',   N'STATUS', N'FAILED', 'S', N'"5"', N'2'),

    /* ---- the wallet balance (BuyerWalletBalance pays for recharges) ------ */
    (N'"Errorcode":"0"', N'BALANCE', N'SUCCESS', 'B', N'', N''),
    (N'"Status":1',      N'BALANCE', N'SUCCESS', 'B', N'', N''),
    (N'"Status":3',      N'BALANCE', N'FAILED',  'F', N'', N'')
) v (TextMustexits, Type, Status, Tpl, E, S);

INSERT INTO dbo.ProviderResponseMasters
      (ProviderID, TextMustexits, Type, Status, Response, IsReference, IsActive,
       [DateTime], UpdatedateTime, IsDeleted)
SELECT @providerId, src.TextMustexits, src.Type, src.Status, src.Response, 0, 1, @now, @now, 0
FROM   @rules src
WHERE  NOT EXISTS (
    SELECT 1 FROM dbo.ProviderResponseMasters r
    WHERE  r.ProviderID = @providerId AND r.TextMustexits = src.TextMustexits
      AND  r.Type = src.Type);  -- a rule the client deleted stays deleted

PRINT CONCAT('Robotic Exchange response rules added: ', @@ROWCOUNT);

/* Earlier cuts (27 Nov) carried partial templates. Bring exactly those rows up
   to the full-JSON ones - matched on the earlier text, so a template the client
   wrote themselves is left alone.                                            */
UPDATE r
SET    Response = src.Response, UpdatedateTime = @now
FROM   dbo.ProviderResponseMasters r
JOIN   @rules src ON src.TextMustexits = r.TextMustexits AND src.Type = r.Type
WHERE  r.ProviderID = @providerId AND r.IsDeleted = 0
  AND  r.Response IN (
    N'"ORDERID":"[TxnID]","OPTRANSID":"[RefID]","MEMBERREQID":"[Skip1]","MESSAGE":"[Message]"',
    N'"MESSAGE":"[Message]"',
    N'"Message":"[Message]","BuyerWalletBalance":[Balance],',
    N'"Message":"[Message]"',
    N'"ORDERID":[TxnID],"OPTRANSID":[RefID],"MEMBERREQID":[Skip1],"MESSAGE":[Message],"COMMISSION":[Skip2],"MOBILENO":[Skip3],"AMOUNT":[Skip3],"LAPUNO"',
    N'"Message":[Message],"BuyerWalletBalance":[Balance],"SellerWalletBalance"',
    N'"Message":[Message]');
PRINT CONCAT('Robotic Exchange rule templates brought up to date: ', @@ROWCOUNT);

UPDATE dbo.ProviderResponseMasters
SET    Status = N'FAILED', UpdatedateTime = @now
WHERE  ProviderID = @providerId AND IsDeleted = 0 AND Type = N'TRANSACTION'
  AND  TextMustexits = N'"ERROR":"6","MESSAGE"' AND Status = N'PENDING';
PRINT CONCAT('Robotic Exchange ERROR 6 rule set to FAILED: ', @@ROWCOUNT);

/* ------------------------------------------ 4. operators and Robotic codes */
/* Robotic: AT Airtel, VI Vodafone Idea, JO Jio, BS BSNL, AD Airtel DTH,
   DT Dish TV, TS Tata Sky, VD Videocon (d2h), SD Sun TV. MJ (MyJio) has no
   operator of its own here; MTNL is not offered by Robotic.                  */
;WITH src (ServiceName, ServiceCategory, OperatorName, OpCode) AS (
  SELECT * FROM (VALUES
    (N'Prepaid Recharge', N'Mobile Services', N'Airtel',             N'AT'),
    (N'Prepaid Recharge', N'Mobile Services', N'Reliance Jio',       N'JO'),
    (N'Prepaid Recharge', N'Mobile Services', N'Vodafone Idea (Vi)', N'VI'),
    (N'Prepaid Recharge', N'Mobile Services', N'BSNL',               N'BS'),
    (N'DTH Recharge',     N'DTH Services',    N'Airtel Digital TV',  N'AD'),
    (N'DTH Recharge',     N'DTH Services',    N'Dish TV',            N'DT'),
    (N'DTH Recharge',     N'DTH Services',    N'Tata Play',          N'TS'),
    (N'DTH Recharge',     N'DTH Services',    N'd2h',                N'VD'),
    (N'DTH Recharge',     N'DTH Services',    N'Sun Direct',         N'SD')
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

PRINT CONCAT('Robotic Exchange operator routes added: ', @@ROWCOUNT);

/* ------------------------------------- 5. the switching order per operator */
/* Appended LAST for each operator, so an install that already routes through
   another provider keeps doing so; move Robotic up in Provider Routing.     */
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

PRINT CONCAT('Robotic Exchange switching rows added: ', @@ROWCOUNT);

/* ============================================================================
   LAST STEP - the client's own credentials, then switch it on.

   Panel: API Providers -> Robotic Exchange -> Edit (Login ID = Apimember_id,
   API token = Api_password), or here:

       UPDATE dbo.ProviderMasters
       SET    LoginID  = '<Apimember_id, e.g. 4091>',
              Token    = '<Api_password>',
              IsActive = 1
       WHERE  ProviderName = 'Robotic Exchange' AND IsDeleted = 0;

   Then whitelist this server's outbound IP with Robotic (their GetIpUpdate
   URL or their panel) - every call from an unlisted IP answers
   "Invalid Request From IP" (error 18).

   Config tables are cached ~45 min in-process: after running this file on a
   live install, recycle the API app pool.
   ============================================================================ */
