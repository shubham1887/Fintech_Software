using System.Net.Http.Headers;
using FintechApp.Data;
using FintechApp.Helpers;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// End-to-end checks for the 12 Nov 2026 issue list, against a RUNNING test API on a throwaway
// database (name must start with FinoTest). Nothing here may touch a live database.
//
//   dotnet run --project tools/verify-1112 -- http://127.0.0.1:5099 FinoTest_1112 <path-to-appsettings.json>

string baseUrl = (args.ElementAtOrDefault(0) ?? "http://127.0.0.1:5099").TrimEnd('/');
string db = args.ElementAtOrDefault(1) ?? string.Empty;
string settingsPath = args.ElementAtOrDefault(2) ?? string.Empty;
if (!db.StartsWith("FinoTest", StringComparison.OrdinalIgnoreCase))
{
    Console.WriteLine("Refusing to run: pass a throwaway database whose name starts with 'FinoTest'.");
    return 2;
}

var config = new ConfigurationBuilder().AddJsonFile(settingsPath, optional: false).Build();
var jwt = new JwtTokenService(config);
var crypto = new EncryptDecrypt(config["Encryption:Key"] ?? "", config["Encryption:IV"] ?? "");
string cs = $"Server=localhost\\SQLEXPRESS;Database={db};Trusted_Connection=True;TrustServerCertificate=True;";
var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(cs).Options;
ApplicationDbContext Ctx() => new(options);

using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };

int passed = 0, failed = 0;
void Check(string what, bool ok, string detail = "")
{
    Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {what}{(detail.Length > 0 ? $"  — {detail}" : "")}");
    if (ok) passed++; else failed++;
}

async Task<(bool ok, string message, string data)> Post(int userId, int userTypeId, string path, object? body = null)
{
    await using var ctx = Ctx();
    var u = await ctx.UserMasters.AsNoTracking().FirstAsync(x => x.UserMasterID == userId);
    var tokens = jwt.GenerateJwtToken(u.UserMasterID, userTypeId, "T", u.MobileNumber, u.EmailID, u.SessionEpoch);
    string keyData = crypto.Encrypt(JsonConvert.SerializeObject(new
    {
        UserID = userId, UserTypeID = userTypeId, SessionToken = tokens.AccessToken, DeviceType = "Web", IPAddress = "127.0.0.1",
    }));
    using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/{path}");
    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
    req.Content = new MultipartFormDataContent
    {
        { new StringContent(keyData), "KeyData" },
        { new StringContent(crypto.Encrypt(JsonConvert.SerializeObject(body ?? new { }))), "Request" },
    };
    var res = await http.SendAsync(req);
    string raw = await res.Content.ReadAsStringAsync();
    if (!res.IsSuccessStatusCode) return (false, $"HTTP {(int)res.StatusCode} {raw}", string.Empty);
    var env = JObject.Parse(raw);
    string status = (string?)(env["status"] ?? env["Status"]) ?? string.Empty;
    string message = (string?)(env["message"] ?? env["Message"]) ?? string.Empty;
    string payload = (env["data"] ?? env["Data"])?.ToString() ?? string.Empty;
    string plain = payload;
    if (!string.IsNullOrEmpty(payload)) { try { plain = crypto.Decrypt(payload); } catch { plain = payload; } }
    return (status.Equals("SUCCESS", StringComparison.OrdinalIgnoreCase), message, plain);
}

async Task Sql(string sql)
{
    await using var ctx = Ctx();
    await ctx.Database.ExecuteSqlRawAsync(sql);
}

const int Admin = 1;           // UserMasterID 1, finocore
const int Dist = 4;            // "Test", distributor, parent = admin
const int Retailer = 6;        // "Shubham", retailer under Dist

// ── 1. Routing: immediate decline → next provider → manual hold ─────────────────────────────
Console.WriteLine("1. Provider routing — BBPS electricity, operator 33 (Mock declines, Pay1 unconfigured, hold desk)");
{
    var r = await Post(Retailer, UserTypeCode.Retailer, "TransactionProcessing/Recharge", new
    {
        OperatorID = 33, ServiceID = 19, ConsumerNumber = "TEST1112A", Amount = 10m, Through = "WEB",
        Param1 = "BU-42",
    });
    Console.WriteLine($"     reply: ok={r.ok} msg={r.message} data={Trim(r.data)}");
    await using var ctx = Ctx();
    var txn = await ctx.TransactionMasters.AsNoTracking().Where(t => t.ConsumerNumber == "TEST1112A")
        .OrderByDescending(t => t.TransactionMasterID).FirstOrDefaultAsync();
    Check("a transaction was created", txn != null);
    if (txn != null)
    {
        var logs = await ctx.ProviderRequestResponseLogs.AsNoTracking().Where(l => l.TransactionID == txn.TransactionMasterID)
            .OrderBy(l => l.ProviderRequestResponseLogID).Select(l => new { l.ProviderID, l.Request }).ToListAsync();
        Console.WriteLine($"     txn #{txn.TransactionMasterID} {txn.Status} provider={txn.ProviderID} desc={txn.Description}");
        Console.WriteLine($"     providers tried: {string.Join(" → ", logs.Select(l => l.ProviderID))}");
        Check("the declining provider was tried first", logs.FirstOrDefault()?.ProviderID == 10);
        Check("the sequence moved on to the manual hold desk (provider 8)", txn.ProviderID == 8);
        Check("the transaction is held PENDING, not failed", txn.Status == "PENDING");
        Check("the decline reason is kept in the description", (txn.Description ?? "").Contains("Held for manual processing"));
        Check("the biller parameter was stored for a later re-route", txn.Bill_Optional1 == "BU-42");
    }
}

// ── 2. Routing: provider accepted, then FAILED by callback → re-route ───────────────────────
Console.WriteLine();
Console.WriteLine("2. Provider routing — Payin accepted, then sent FAILURE by callback (operator 3: Payin → hold desk)");
{
    string oldReq = "RCH63" + Guid.NewGuid().ToString("N")[..25];
    await Sql($@"
        INSERT INTO TransactionMasters (UserID, ServiceID, OperatorID, WalletID, ConsumerNumber, Amount, DebitAmount, OpeningBalance, ClosingBalance,
            [Status], [Description], ProviderID, ProviderOpeningBalance, ProviderCommission, ProviderClosingBalance, ProviderRequestID, ReferenceNo,
            APIUserRequestID, ProviderDOCNo, ProviderRefNo, AdminGST, RetailerTDS, DistributerTDS, SuperDistributerTDS, RetailerGST, DistributerGST,
            SuperDistributerGST, Bill_CustomerMessageMobileNo, RetailerCommission, DistributerCommission, SuperDistributerCommission, CashBack, HitBackCount,
            ErrorCode, Bill_Optional1, Bill_Optional2, Bill_Optional3, Bill_Optional4, Bill_Optional5, Bill_Optional6, DMT_SenderID, DMT_SenderName,
            DMT_SenderNumber, DMT_BeneficiaryID, DMT_BeneficiaryName, DMT_Bank, DMT_IFSC, DMT_BeneficaryNameByBank, DMT_PaymentType, DMT_BillNumber,
            DMT_OriginalAmount, DMT_StatusCode, IsDispute, Location, SimCardDetails, Through, IPAddress, Response, Circle, DistributerUserID,
            SuperDistributerUserID, ComplaintStatus, AdminCommission, CardType, StateID, IsROffer, IsOnlineDMT, IsProviderLowBalance, ChangeStatus,
            ChangeStatusDOC, AEPSResponseJSON, PendingProviderStatus, AdminProfit, ResponseType, ROfferCommission, RetailerCommissionHold,
            DistributerCommissionHold, SuperDistributerCommissionHold, SettlementAtProviderEnd, BBPS_CustomerName, IsCCF, NetCommission, Charge,
            [DateTime], UpdatedateTime, IsDeleted)
        SELECT UserID, ServiceID, OperatorID, WalletID, 'TEST1112B', Amount, DebitAmount, OpeningBalance, ClosingBalance,
            'PENDING', 'Recharge request accepted', 1, ProviderOpeningBalance, 0, ProviderClosingBalance, '{oldReq}', ReferenceNo,
            '', ProviderDOCNo, '', AdminGST, RetailerTDS, DistributerTDS, SuperDistributerTDS, RetailerGST, DistributerGST,
            SuperDistributerGST, Bill_CustomerMessageMobileNo, RetailerCommission, DistributerCommission, SuperDistributerCommission, CashBack, HitBackCount,
            ErrorCode, '', '', '', '', '', '', DMT_SenderID, DMT_SenderName,
            DMT_SenderNumber, DMT_BeneficiaryID, DMT_BeneficiaryName, DMT_Bank, DMT_IFSC, DMT_BeneficaryNameByBank, DMT_PaymentType, DMT_BillNumber,
            DMT_OriginalAmount, DMT_StatusCode, IsDispute, Location, SimCardDetails, Through, IPAddress, Response, Circle, DistributerUserID,
            SuperDistributerUserID, ComplaintStatus, 0, CardType, StateID, IsROffer, IsOnlineDMT, IsProviderLowBalance, ChangeStatus,
            ChangeStatusDOC, AEPSResponseJSON, PendingProviderStatus, 0, ResponseType, ROfferCommission, RetailerCommissionHold,
            DistributerCommissionHold, SuperDistributerCommissionHold, SettlementAtProviderEnd, BBPS_CustomerName, IsCCF, NetCommission, Charge,
            SYSDATETIME(), SYSDATETIME(), 0
        FROM TransactionMasters WHERE TransactionMasterID = 1318;");
    var cb = await http.GetStringAsync($"{baseUrl}/api/Callback/recharge?RequestID={oldReq}&Status=FAILURE&Description=Operator%20down");
    await using var ctx = Ctx();
    var txn = await ctx.TransactionMasters.AsNoTracking().Where(t => t.ConsumerNumber == "TEST1112B")
        .OrderByDescending(t => t.TransactionMasterID).FirstAsync();
    Console.WriteLine($"     txn #{txn.TransactionMasterID} {txn.Status} provider={txn.ProviderID} req={txn.ProviderRequestID} desc={txn.Description}");
    Check("the FAILURE callback did not refund — the next provider got it", txn.Status == "PENDING");
    Check("it now sits with the hold desk (provider 8)", txn.ProviderID == 8);
    Check("it has a fresh request id (RCHR…)", txn.ProviderRequestID.StartsWith("RCHR") && txn.ProviderRequestID != oldReq);

    // A late duplicate FAILURE from the declining provider must not touch it any more.
    await http.GetStringAsync($"{baseUrl}/api/Callback/recharge?RequestID={oldReq}&Status=FAILURE");
    await using var ctx2 = Ctx();
    var again = await ctx2.TransactionMasters.AsNoTracking().FirstAsync(t => t.TransactionMasterID == txn.TransactionMasterID);
    Check("a late callback on the OLD request id changes nothing", again.Status == "PENDING" && again.ProviderID == 8);
}

// ── 3. Outstanding: direct downline only, drill-down on request ─────────────────────────────
Console.WriteLine();
Console.WriteLine("3. Outstanding — scoping and per-user access");
{
    var r = await Post(Admin, UserTypeCode.Admin, "CashCollection/OutstandingReport", new { ShowAll = true });
    var rows = JObject.Parse(r.data)["data"] as JArray ?? new JArray();
    var ids = rows.Select(x => (int)x["UserID"]!).ToList();
    Console.WriteLine($"     admin sees: {string.Join(", ", rows.Select(x => $"{x["FirmName"]}#{x["UserID"]}"))}");
    Check("admin's list holds its direct users (distributor #4)", ids.Contains(Dist));
    Check("admin's list does NOT hold the retailer under the distributor (#6)", !ids.Contains(Retailer));

    var drill = await Post(Admin, UserTypeCode.Admin, "CashCollection/OutstandingReport", new { ShowAll = true, ParentUserID = Dist });
    var dIds = (JObject.Parse(drill.data)["data"] as JArray ?? new JArray()).Select(x => (int)x["UserID"]!).ToList();
    Check("opening the distributor shows its retailer", dIds.Contains(Retailer), string.Join(",", dIds));

    var asDist = await Post(Dist, UserTypeCode.Distributor, "CashCollection/OutstandingReport", new { ShowAll = true });
    var distIds = (JObject.Parse(asDist.data)["data"] as JArray ?? new JArray()).Select(x => (int)x["UserID"]!).ToList();
    Check("the distributor sees its own direct users", distIds.Contains(Retailer), string.Join(",", distIds));

    var off = await Post(Admin, UserTypeCode.Admin, "CashCollection/SetAccess", new { UserID = Retailer, Enabled = false });
    Check("admin can switch a user's cash collection off", off.ok, off.message);
    var refused = await Post(Dist, UserTypeCode.Distributor, "CashCollection/SetAccess", new { UserID = Retailer, Enabled = true });
    Check("a distributor cannot switch it", !refused.ok, refused.message);
    var on = await Post(Admin, UserTypeCode.Admin, "CashCollection/SetAccess", new { UserID = Retailer, Enabled = true });
    Check("admin can switch it back on", on.ok, on.message);
}

// ── 4. Fund pickers ─────────────────────────────────────────────────────────────────────────
Console.WriteLine();
Console.WriteLine("4. Fund transfer / reversal pickers");
{
    var a = await Post(Admin, UserTypeCode.Admin, "Users/SelectFundTargets", new { });
    var aIds = JArray.Parse(string.IsNullOrEmpty(a.data) ? "[]" : a.data).Select(x => (int)x["UserID"]!).ToList();
    Check("admin: direct users only by default", aIds.Contains(Dist) && !aIds.Contains(Retailer), string.Join(",", aIds));
    var inc = await Post(Admin, UserTypeCode.Admin, "Users/SelectFundTargets", new { IncludeUserID = Retailer });
    var incIds = JArray.Parse(string.IsNullOrEmpty(inc.data) ? "[]" : inc.data).Select(x => (int)x["UserID"]!).ToList();
    Check("admin: the user opened from the user list is added", incIds.Contains(Retailer));
    var d = await Post(Dist, UserTypeCode.Distributor, "Users/SelectFundTargets", new { });
    var dIds = JArray.Parse(string.IsNullOrEmpty(d.data) ? "[]" : d.data).Select(x => (int)x["UserID"]!).ToList();
    Check("distributor: its direct retailers", dIds.Contains(Retailer), string.Join(",", dIds));
}

// ── 5. DMT charge invoice ───────────────────────────────────────────────────────────────────
Console.WriteLine();
Console.WriteLine("5. DMT charge invoice (Wp Imperial, October) — dry run");
{
    // The live October documents are released in the copy so the period can be re-run.
    await Sql(@"UPDATE TaxInvoiceAnnexureLines SET IsDeleted = 1 WHERE TaxInvoiceHeaderID IN (SELECT TaxInvoiceHeaderID FROM TaxInvoiceHeaders WHERE PartyUserID = 3 AND PeriodKey = '202610');
                UPDATE TaxInvoiceHeaders SET IsDeleted = 1, [Status] = 'Cancelled' WHERE PartyUserID = 3 AND PeriodKey = '202610';");
    var r = await Post(Admin, UserTypeCode.Admin, "TaxInvoice/GenerateCommission", new
    {
        PeriodFrom = new DateTime(2026, 10, 1), PeriodTo = new DateTime(2026, 10, 31), DryRun = true, OnlyPartyUserID = 3, CompanyGSTIN = "27ABCCS3656G1Z8", SupplierStateCode = "27",
    });
    Console.WriteLine($"     reply: ok={r.ok} msg={r.message}");
    var res = string.IsNullOrEmpty(r.data) ? new JObject() : JObject.Parse(r.data);
    decimal taxable = (decimal?)res["TaxableTotal"] ?? 0m, tax = (decimal?)res["TaxTotal"] ?? 0m;
    Console.WriteLine($"     taxable={taxable} tax={tax} total={taxable + tax} docs={res["DocumentsGenerated"]} warnings={res["Warnings"]}");
    Check("taxable is the charge base the retailer paid (₹3,870.74)", taxable == 3870.74m);
    Check("GST is the stamped 18% inside it (₹695.86)", tax == 695.86m);
}

// ── 6. Coded provider balance enquiry leaves a log row ──────────────────────────────────────
Console.WriteLine();
Console.WriteLine("6. Provider balance enquiry is logged for built-in integrations");
{
    var r = await Post(Admin, UserTypeCode.Admin, "ProviderGateway/CheckBalance", new { ProviderID = 4 });
    await using var ctx = Ctx();
    var log = await ctx.ProviderRequestResponseLogs.AsNoTracking().Where(l => l.ProviderID == 4 && l.Request.StartsWith("BALANCE"))
        .OrderByDescending(l => l.ProviderRequestResponseLogID).FirstOrDefaultAsync();
    Console.WriteLine($"     reply: ok={r.ok} msg={r.message}; log: {Trim(log?.Response ?? "(none)")}");
    Check("a BALANCE log row was written for Pay1", log != null);
}

Console.WriteLine();
Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

static string Trim(string s) => s.Length > 220 ? s[..220] + "…" : s;
