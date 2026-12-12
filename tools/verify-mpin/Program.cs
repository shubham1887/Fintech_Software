using System.Net.Http.Headers;
using FintechApp.Data;
using FintechApp.Helpers;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Newtonsoft.Json;

// End-to-end check of the MPIN rule against a RUNNING API on a throwaway database.
//
//   dotnet run --project tools/verify-mpin -- http://127.0.0.1:5099 FinoTest_Mpin off
//   (flip SettingMasters IsMpinEnabled on in the copy, restart the API)
//   dotnet run --project tools/verify-mpin -- http://127.0.0.1:5099 FinoTest_Mpin on

string baseUrl = (args.ElementAtOrDefault(0) ?? "http://127.0.0.1:5099").TrimEnd('/');
string db = args.ElementAtOrDefault(1) ?? string.Empty;
string phase = args.ElementAtOrDefault(2) ?? "off";
if (!db.StartsWith("FinoTest", StringComparison.OrdinalIgnoreCase))
{
    Console.WriteLine("Refusing to run: pass a throwaway database whose name starts with 'FinoTest'.");
    return 2;
}

var config = new ConfigurationBuilder()
    .AddJsonFile(@"C:\Users\Administrator\Desktop\Fintech_Software\Fino_API\appsettings.json", optional: false).Build();
var jwt = new JwtTokenService(config);
var crypto = new EncryptDecrypt(config["Encryption:Key"] ?? "", config["Encryption:IV"] ?? "");

var options = new DbContextOptionsBuilder<ApplicationDbContext>()
    .UseSqlServer($"Server=localhost\\SQLEXPRESS;Database={db};Trusted_Connection=True;TrustServerCertificate=True;")
    .Options;
await using var ctx = new ApplicationDbContext(options);

int passed = 0, failed = 0;
void Check(string what, bool ok, string detail = "")
{
    Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {what}{(detail.Length > 0 ? $"  — {detail}" : "")}");
    if (ok) passed++; else failed++;
}

HttpClient ClientFor(FintechApp.Entities.UserMaster u, out string keyData)
{
    var t = jwt.GenerateJwtToken(u.UserMasterID, u.UserTypeID ?? 0, "User", u.MobileNumber, u.EmailID, u.SessionEpoch);
    var h = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
    h.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", t.AccessToken);
    keyData = crypto.Encrypt(JsonConvert.SerializeObject(new
    {
        UserID = u.UserMasterID, UserTypeID = u.UserTypeID, SessionToken = t.AccessToken, DeviceType = "Web", IPAddress = "127.0.0.1",
    }));
    return h;
}

async Task<(string status, string message, string data)> Post(HttpClient h, string keyData, string path, object body, string? mpin = null)
{
    var form = new MultipartFormDataContent
    {
        { new StringContent(keyData), "KeyData" },
        { new StringContent(crypto.Encrypt(JsonConvert.SerializeObject(body))), "Request" },
    };
    var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/{path}") { Content = form };
    if (mpin != null) req.Headers.Add("X-Mpin", mpin);
    var res = await h.SendAsync(req);
    string raw = await res.Content.ReadAsStringAsync();
    if (!res.IsSuccessStatusCode) return ("HTTP" + (int)res.StatusCode, raw, "");
    dynamic? env = JsonConvert.DeserializeObject<dynamic>(raw);
    string status = (string?)env?.status ?? (string?)env?.Status ?? "";
    string message = (string?)env?.message ?? (string?)env?.Message ?? "";
    string payload = (string?)env?.data ?? (string?)env?.Data ?? "";
    string plain = "";
    if (!string.IsNullOrEmpty(payload)) { try { plain = crypto.Decrypt(payload); } catch { plain = payload; } }
    return (status, message, plain);
}

bool IsMpin(string s) => s.StartsWith("MPIN_", StringComparison.OrdinalIgnoreCase);

// A distributor with a retailer under it (the cash-collection pair), and that retailer.
var dist = await ctx.UserMasters.AsNoTracking()
    .Where(u => !u.IsDeleted && u.UserTypeID == UserTypeCode.Distributor)
    .FirstOrDefaultAsync(u => ctx.UserMasters.Any(r => r.ParentID == u.UserMasterID && !r.IsDeleted));
if (dist == null) { Console.WriteLine("No distributor with a retailer."); return 3; }
var ret = await ctx.UserMasters.AsNoTracking().FirstAsync(r => r.ParentID == dist.UserMasterID && !r.IsDeleted);
Console.WriteLine($"Phase {phase}: distributor #{dist.UserMasterID}, retailer #{ret.UserMasterID}\n");

var http = ClientFor(dist, out string kd);
var collect = new { ReceiverID = ret.UserMasterID, Amount = 1, PayMode = "Cash", UTRNumber = "", Remark = "mpin test" };
var transfer = new { ReceiverID = ret.UserMasterID, Amount = 0, Remark = "mpin test" };
const string Pin = "4826";

async Task<dynamic> Status() => JsonConvert.DeserializeObject<dynamic>((await Post(http, kd, "Credential/MpinStatus", new { })).data)!;

if (phase == "off")
{
    var s = await Status();
    Check("admin OFF + user OFF → Required=false", (bool)s.Required == false, JsonConvert.SerializeObject(s));
    var r = await Post(http, kd, "CashCollection/Add", collect);
    Check("cash collection asks no MPIN (the reported bug)", !IsMpin(r.status), $"{r.status}: {r.message}");
    r = await Post(http, kd, "Fund/Transfer", transfer);
    Check("fund transfer asks no MPIN", !IsMpin(r.status), $"{r.status}: {r.message}");

    // The user switches MPIN on for themself.
    r = await Post(http, kd, "Credential/SetMpin", new { OldMpin = "", NewMpin = Pin, ConfirmMpin = Pin, Enable = true });
    if (r.status != "SUCCESS") // already had one from live: change it
        r = await Post(http, kd, "Credential/SetMpinEnabled", new { Enable = true, Mpin = Pin });
    s = await Status();
    Check("user turned MPIN on → Required=true", (bool)s.Required && (bool)s.UserEnabled, $"{r.status} {r.message}");

    r = await Post(http, kd, "CashCollection/Add", collect);
    Check("no PIN sent → MPIN_REQUIRED", r.status == "MPIN_REQUIRED", $"{r.status}: {r.message}");
    r = await Post(http, kd, "CashCollection/Add", collect, "1111");
    Check("wrong PIN → MPIN_INVALID", r.status == "MPIN_INVALID", r.message);
    r = await Post(http, kd, "CashCollection/Add", collect, Pin);
    Check("right PIN → passes the guard (correct MPIN no longer 'Invalid PIN')", !IsMpin(r.status) && r.message != "Invalid PIN.", $"{r.status}: {r.message}");
    r = await Post(http, kd, "Fund/Transfer", transfer, Pin);
    Check("right PIN on fund transfer → passes guard", !IsMpin(r.status), $"{r.status}: {r.message}");
    r = await Post(http, kd, "Credential/VerifyMpin", new { Mpin = Pin });
    Check("app-open VerifyMpin with right PIN", r.status == "SUCCESS", r.message);

    // Retailer (MPIN off) is unaffected by the distributor's choice.
    var rh = ClientFor(ret, out string rkd);
    r = await Post(rh, rkd, "Fund/Transfer", transfer);
    Check("other user (still off) is not asked", !IsMpin(r.status), $"{r.status}: {r.message}");

    // Turn it off again → nothing asked.
    r = await Post(http, kd, "Credential/SetMpinEnabled", new { Enable = false, Mpin = "9999" });
    Check("turn off with wrong PIN refused", r.status != "SUCCESS", r.message);
    r = await Post(http, kd, "Credential/SetMpinEnabled", new { Enable = false, Mpin = Pin });
    Check("turn off with right PIN", r.status == "SUCCESS", r.message);
    r = await Post(http, kd, "CashCollection/Add", collect);
    Check("after turning off → no MPIN asked", !IsMpin(r.status), $"{r.status}: {r.message}");
}
else
{
    var s = await Status();
    Check("admin ON → Required=true for a user who never opted in", (bool)s.Required && (bool)s.GlobalEnabled, JsonConvert.SerializeObject(s));
    var r = await Post(http, kd, "Credential/SetMpinEnabled", new { Enable = false, Mpin = Pin });
    Check("user cannot turn it off while admin requires it", r.status != "SUCCESS", r.message);

    // A user with no MPIN at all.
    var noPin = await ctx.UserMasters.AsNoTracking()
        .FirstOrDefaultAsync(u => !u.IsDeleted && u.UserTypeID == UserTypeCode.Retailer && (u.MpinHash == null || u.MpinHash == ""));
    if (noPin != null)
    {
        var nh = ClientFor(noPin, out string nkd);
        var ns = JsonConvert.DeserializeObject<dynamic>((await Post(nh, nkd, "Credential/MpinStatus", new { })).data)!;
        Check("user without MPIN → Required, IsSet=false (app forces setup)", (bool)ns.Required && !(bool)ns.IsSet);
        r = await Post(nh, nkd, "TransactionProcessing/Recharge", new { });
        Check("their recharge → MPIN_NOT_SET", r.status == "MPIN_NOT_SET", r.message);
    }

    r = await Post(http, kd, "TransactionProcessing/Recharge", new { });
    Check("recharge without PIN → MPIN_REQUIRED", r.status == "MPIN_REQUIRED", r.message);
    r = await Post(http, kd, "YesBankDMT/MoneyTransfer", new { });
    Check("DMT without PIN → MPIN_REQUIRED", r.status == "MPIN_REQUIRED", r.message);
    r = await Post(http, kd, "TransactionProcessing/Payout", new { });
    Check("payout without PIN → MPIN_REQUIRED", r.status == "MPIN_REQUIRED", r.message);
    r = await Post(http, kd, "Fund/RequestInsert", new { });
    Check("fund request without PIN → MPIN_REQUIRED", r.status == "MPIN_REQUIRED", r.message);
    r = await Post(http, kd, "CashCollection/Add", collect, Pin);
    Check("cash collection with right PIN → passes guard", !IsMpin(r.status), $"{r.status}: {r.message}");
    r = await Post(http, kd, "Dashboard/GetDashboard", new { });
    Check("non-transaction endpoint never asks", !IsMpin(r.status), r.status);

    // Lockout after 5 wrong.
    string last = "";
    for (int i = 0; i < 5; i++) last = (await Post(http, kd, "CashCollection/Add", collect, "0000")).status;
    Check("5 wrong PINs → MPIN_LOCKED", last == "MPIN_LOCKED", last);
    r = await Post(http, kd, "CashCollection/Add", collect, Pin);
    Check("even the right PIN is refused while locked", r.status == "MPIN_LOCKED", r.message);
}

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
