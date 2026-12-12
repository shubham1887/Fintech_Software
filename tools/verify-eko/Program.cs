// Verifies the Eko integration's decisions without credentials, a database or money:
// access policy, the provider-row mapping, Aadhaar encryption, and — the part that is money —
// how every documented Eko reply is read (success / failed / pending).
//
//   dotnet run --project tools/verify-eko
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Fino.EkoApi.Responses;
using Fino.EkoApi.Security;
using Fino.EkoApi.Services;
using FintechApp.Entities;
using FintechApp.Providers;
using FintechApp.StaticModels;
using Microsoft.AspNetCore.Mvc;

int pass = 0, fail = 0;
void Check(string what, bool ok, string detail = "")
{
    if (ok) pass++; else fail++;
    Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {what}{(detail.Length > 0 ? "  -> " + detail : "")}");
}
void Section(string t) => Console.WriteLine($"\n== {t}");

// ---- reflection handles on the real decision code ------------------------------------------
var parse = typeof(EkoApiService).GetMethod("Parse", BindingFlags.NonPublic | BindingFlags.Static)!;
EkoResponse Reply(int http, string raw) => (EkoResponse)parse.Invoke(null, new object[] { http, raw, "test", "REF" })!;
EkoResponse Timeout() => new() { Attempted = true, Received = false, HttpStatus = 0, Message = "timeout" };
EkoResponse NotSent() => EkoResponse.NotSent("no creds");

var dmtMap = typeof(DynamicBankTransferProviderClient).GetMethod("MapEkoOutcome", BindingFlags.NonPublic | BindingFlags.Static)!;
string Dmt(EkoResponse r, bool sending) => (string)dmtMap.Invoke(null, new object[] { r, sending })!;
var billMap = typeof(FintechApp.Providers.Coded.EkoBillerProviderBase).GetMethod("Outcome", BindingFlags.NonPublic | BindingFlags.Static)!;
string Bill(EkoResponse r, bool sending) => (string)billMap.Invoke(null, new object[] { r, sending })!;
var aepsMap = typeof(FintechApp.Services.Eko.EkoAepsService).GetMethod("WithdrawalOutcome", BindingFlags.NonPublic | BindingFlags.Static)!;
string Aeps(EkoResponse r) => (string)aepsMap.Invoke(null, new object[] { r })!;

const string S = StatusType.Success, F = StatusType.Failed, P = StatusType.Pending;

// ---- 1. access policy ----------------------------------------------------------------------
Section("Access policy (deny-by-default: an unlisted controller is admin-only)");
foreach (var t in typeof(FintechApp.Controllers.EkoControllerBase).Assembly.GetTypes()
             .Where(t => t.IsSubclassOf(typeof(FintechApp.Controllers.EkoControllerBase)) && !t.IsAbstract))
{
    string controller = t.Name[..^"Controller".Length];
    bool adminOnly = controller == "EkoAdmin";
    foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                       .Where(m => m.GetCustomAttributes<HttpPostAttribute>().Any()))
    {
        var roles = ApiAccessPolicy.Resolve(controller, m.Name);
        bool retailer = roles.Contains(UserTypeCode.Retailer);
        Check($"{controller}.{m.Name} {(adminOnly ? "closed to" : "open to")} retailer", adminOnly ? !retailer : retailer,
              string.Join(",", roles));
    }
}

// ---- 2. provider row -> credentials --------------------------------------------------------
Section("Provider row mapping");
var row = new ProviderMaster
{
    ProviderName = "Eko DMT", LoginID = " 9962981729|20810200 ", Token = "acc", ProviderUniqueID = "dev",
    ProviderUrl = "https://staging.eko.in/ekoapi/v3"
};
var c = EkoProviderResolver.CredentialsFrom(row, "KEY");
Check("initiator_id split off LoginID", c.InitiatorId == "9962981729", c.InitiatorId);
Check("default user_code from LoginID suffix", c.DefaultUserCode == "20810200", c.DefaultUserCode);
Check("Token = access_key, ProviderUniqueID = developer_key", c.AccessKey == "acc" && c.DeveloperKey == "dev");
Check("blank URL means production",
    EkoProviderResolver.CredentialsFrom(new ProviderMaster { ProviderName = "Eko" }).EffectiveBaseUrl == "https://api.eko.in/ekoicici/v3");
foreach (var (name, eko) in new[] { ("Eko DMT", true), ("EKO", true), ("Eko Levin", true), ("EkoBBPS", true), ("Gekko Pay", false), ("Pay1", false), ("RabiPay", false) })
    Check($"IsEko(\"{name}\") = {eko}", EkoProviderResolver.IsEko(name) == eko);
Check("Levin detected", EkoProviderResolver.IsLevin("Eko DMT Levin") && !EkoProviderResolver.IsLevin("Eko DMT"));

string pr = ("DMT12" + Guid.NewGuid().ToString("N"))[..30];
string cref = EkoProviderResolver.ClientRef(pr);
Check("client_ref_id is 10-20 chars", cref.Length is >= 10 and <= 20, $"{cref} ({cref.Length})");
Check("client_ref_id is a pure function of ProviderRequestID", cref == EkoProviderResolver.ClientRef(pr));
Check("short ids padded to 10", EkoProviderResolver.ClientRef("AB12").Length == 10);

// Coded-provider families: each Eko row lands in the right routing grid.
var registry = new CodedProviderRegistry(new FintechApp.Interfaces.Providers.ICodedProvider[]
{
    new FintechApp.Providers.Coded.EkoRechargeCodedProvider(null, null, null, null),
    new FintechApp.Providers.Coded.EkoBbpsCodedProvider(null, null, null, null),
    new FintechApp.Providers.Coded.EkoAccountCodedProvider(null, null, null, null),
});
Check("\"Eko Recharge\" -> RECHARGE", registry.FamilyOf("Eko Recharge") == ServiceKinds.Recharge, registry.FamilyOf("Eko Recharge"));
Check("\"Eko BBPS\" -> BBPS", registry.FamilyOf("Eko BBPS") == ServiceKinds.BBPS, registry.FamilyOf("Eko BBPS"));
Check("\"Eko DMT\" -> DMT", registry.FamilyOf("Eko DMT") == ServiceKinds.DMT, registry.FamilyOf("Eko DMT"));
Check("\"Pay1\" not claimed by Eko", registry.FamilyOf("Pay1") == string.Empty);

// ---- 3. Aadhaar encryption ----------------------------------------------------------------
Section("Fingpay Aadhaar encryption (RSA PKCS#1 v1.5, Base64)");
using (var rsa = RSA.Create(2048))
{
    string pub = Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo());
    var (cipher, err) = EkoAadhaar.Encrypt("1234 5678 9012", pub);
    Check("encrypts with the configured key", err == "" && cipher.Length > 0, err);
    string back = Encoding.UTF8.GetString(rsa.Decrypt(Convert.FromBase64String(cipher), RSAEncryptionPadding.Pkcs1));
    Check("decrypts to the 12 plain digits", back == "123456789012", back);
    Check("randomised padding (two encryptions differ)", cipher != EkoAadhaar.Encrypt("123456789012", pub).Cipher);
    Check("refuses 11 digits", EkoAadhaar.Encrypt("12345678901", pub).Error.Length > 0);
    Check("refuses a missing key", EkoAadhaar.Encrypt("123456789012", "").Error.Length > 0);
    Check("mask shows last 4 only", EkoAadhaar.Mask("123456789012") == "XXXX XXXX 9012");
}

// ---- 4. money rules ------------------------------------------------------------------------
// Bodies are Eko's documented samples, plus a real UAT reply for an unknown reference.
string dmtOk = """{"status":0,"response_status_id":0,"message":"Transaction successful","response_type_id":325,"data":{"tx_status":"0","tid":"3570311831","bank_ref_num":"620415011744"}}""";
string wrongOtp = """{"status":302,"response_status_id":1,"message":"Wrong OTP","response_type_id":-1,"data":{}}""";
string refundPending = """{"status":0,"response_status_id":0,"response_type_id":70,"message":"ok","data":{"tx_status":"3","tid":"12839273"}}""";
string refunded = """{"status":0,"response_status_id":0,"response_type_id":70,"message":"ok","data":{"tx_status":"4","tid":"12839273"}}""";
string awaited = """{"status":0,"response_status_id":0,"response_type_id":70,"message":"ok","data":{"tx_status":"2","tid":"1"}}""";
string failedInq = """{"status":0,"response_status_id":0,"response_type_id":70,"message":"ok","data":{"tx_status":"1","tid":"1"}}""";
string notFound = """{"response_status_id":1,"invalid_params":{"tid":"Please provide a valid TID"},"data":{"tx_status":"1","txstatus_desc":"Failed"},"response_type_id":-1,"message":"failed!inquired.tx.not.found","status":69}""";
string authFail = """{"status":2484,"response_status_id":1,"message":"Invalid secret-key"}""";

Section("DMT transfer - sending");
Check("325 / tx 0 -> SUCCESS", Dmt(Reply(200, dmtOk), true) == S);
Check("wrong OTP (302, no tid) -> FAILED", Dmt(Reply(200, wrongOtp), true) == F);
Check("HTTP 401 auth refusal -> FAILED", Dmt(Reply(401, authFail), true) == F);
Check("timeout -> PENDING (money may have moved)", Dmt(Timeout(), true) == P);
Check("HTTP 500 HTML -> PENDING", Dmt(Reply(500, "<html>oops</html>"), true) == P);
Check("HTTP 200 unreadable -> PENDING", Dmt(Reply(200, "not json"), true) == P);
Check("never sent -> FAILED", Dmt(NotSent(), true) == F);
Check("tx 3 refund pending -> PENDING", Dmt(Reply(200, refundPending), true) == P);

Section("DMT transfer - status enquiry");
Check("tx 0 -> SUCCESS", Dmt(Reply(200, dmtOk), false) == S);
Check("tx 1 -> FAILED", Dmt(Reply(200, failedInq), false) == F);
Check("tx 2 awaited -> PENDING", Dmt(Reply(200, awaited), false) == P);
Check("tx 3 refund pending -> PENDING (customer OTP refund first)", Dmt(Reply(200, refundPending), false) == P);
Check("tx 4 refunded -> FAILED (now refund the retailer)", Dmt(Reply(200, refunded), false) == F);
Check("NOT FOUND (status 69, tx \"1\") -> PENDING, never refund", Dmt(Reply(200, notFound), false) == P);
Check("timeout -> PENDING", Dmt(Timeout(), false) == P);
Check("enquiry not sent -> PENDING", Dmt(NotSent(), false) == P);

Section("BBPS / recharge");
string billOk = """{"response_status_id":0,"data":{"tx_status":"0","tid":"3570553488"},"response_type_id":333,"message":"Success","status":0}""";
string mismatch = """{"response_status_id":1,"data":{"tid":"3570553489"},"response_type_id":208,"message":"Amount mismatch","status":208}""";
Check("333 / tx 0 -> SUCCESS", Bill(Reply(200, billOk), true) == S);
Check("amount mismatch WITH tid, no tx_status -> PENDING (enquiry decides)", Bill(Reply(200, mismatch), true) == P);
Check("auth refusal -> FAILED", Bill(Reply(401, authFail), true) == F);
Check("timeout -> PENDING", Bill(Timeout(), true) == P);
Check("status: not found -> PENDING", Bill(Reply(200, notFound), false) == P);
Check("status: tx 4 -> FAILED", Bill(Reply(200, refunded), false) == F);

Section("AePS cash withdrawal");
Check("1463 -> SUCCESS", Aeps(Reply(200, """{"status":0,"response_type_id":1463,"data":{"tx_status":"0","tid":"1"}}""")) == S);
Check("1464 -> FAILED", Aeps(Reply(200, """{"status":0,"response_type_id":1464,"data":{"tx_status":"1"}}""")) == F);
Check("1465 -> PENDING", Aeps(Reply(200, """{"status":0,"response_type_id":1465,"data":{}}""")) == P);
Check("1459 OTP required, nothing withdrawn -> FAILED", Aeps(Reply(200, """{"status":0,"response_type_id":1459,"data":{"fp_transaction_id":"FP1"}}""")) == F);
Check("timeout -> PENDING (customer may have the cash)", Aeps(Timeout()) == P);

Section("Envelope parsing");
var balance = Reply(200, """{"response_status_id":-1,"data":{"balance":"2.20834002375E9"},"response_type_id":1,"message":"SUCCESS","status":0}""");
Check("scientific-notation balance parses", balance.Dec("balance") == 2208340023.75m, balance.Dec("balance").ToString());
var circle = Reply(200, """{"response_status_id":0,"dependent_params":[{"name":"phone_operator_code","value":1},{"name":"circle_area","value":15}],"status":0}""");
Check("dependent_params read", circle.DependentParam("circle_area") == "15" && circle.DependentParam("phone_operator_code") == "1");

// ---- 5. live, read-only, through the REAL adapter (only when EKO_* keys are in the environment) ----
string dev = Environment.GetEnvironmentVariable("EKO_DEVELOPER_KEY") ?? "";
if (dev.Length > 0)
{
    Section("Live UAT through EkoBbpsCodedProvider (read-only)");
    var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
    Fino.EkoApi.Extensions.EkoApiServiceCollectionExtensions.AddEkoApi(services);
    var eko = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
        .GetRequiredService<IEkoApiService>(Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services));
    var liveRow = new ProviderMaster
    {
        ProviderID = 0,
        ProviderName = "Eko BBPS",
        ProviderUrl = Environment.GetEnvironmentVariable("EKO_BASE_URL") ?? Fino.EkoApi.Configuration.EkoCredentials.SandboxUrl,
        ProviderUniqueID = dev,
        Token = Environment.GetEnvironmentVariable("EKO_ACCESS_KEY") ?? "",
        LoginID = (Environment.GetEnvironmentVariable("EKO_INITIATOR_ID") ?? "") + "|" + (Environment.GetEnvironmentVariable("EKO_USER_CODE") ?? ""),
    };
    // Log and user repositories are left null: the adapter's logging swallows its own failures
    // (as it must), and user 0 needs no lookup.
    var bbps = new FintechApp.Providers.Coded.EkoBbpsCodedProvider(eko, null, null, null);
    var route = new ProviderConfiguration { OpCode = "96|8" };
    var bill = await bbps.FetchBill(liveRow, route, new FintechApp.Responses.ProviderGateway.BillFetchContext
    {
        OperatorID = 1, ServiceID = 1, ConsumerNumber = "1234567890", UserID = 0, IPAddress = "127.0.0.1"
    });
    Check("FetchBill reached Eko and was read", bill?.Data != null, bill?.Data == null ? bill?.FailureMessage ?? "null" :
        $"{bill.Data.Status} '{bill.Data.Message}' amount={bill.Data.BillAmount}");

    var status = await bbps.CheckStatus(liveRow, new FintechApp.Interfaces.Providers.ProviderStatusContext
    {
        ProviderRequestID = ("BBP" + Guid.NewGuid().ToString("N"))[..30], UserID = 0
    });
    Check("unknown transaction enquiry stays PENDING (never refunds)", status?.Status == P, $"{status?.Status} {status?.Message}");

    var bad = await bbps.Dispatch(liveRow, new ProviderConfiguration { OpCode = "not-a-code" }, new FintechApp.Interfaces.Providers.RechargeDispatchContext
    {
        ConsumerNumber = "1", Amount = 10, ProviderRequestID = "X"
    });
    Check("bad OpCode is refused before sending (IsConfigured=false)", bad != null && !bad.IsConfigured && bad.Status == F, bad?.Message ?? "");
}

Console.WriteLine($"\n{pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;
