// verify-robotic-exchange — runs the Robotic Exchange seed's response rules and URL templates
// through the gateway's OWN rule engine (reflection on ProviderGatewayService), against the
// replies Robotic documents. No provider call, no database.
//
// The rules are read out of deploy/optional-seeds/robotic_exchange_provider_seed.sql itself, so
// this checks the file that ships, not a copy of it.
//
//   dotnet run --project tools/verify-robotic-exchange

using System.Reflection;
using System.Text.RegularExpressions;
using FintechApp.Entities;
using FintechApp.Services;

int passed = 0, failed = 0;
void Check(string what, bool ok, string detail = "")
{
    if (ok) { passed++; Console.WriteLine($"  ok    {what}"); return; }
    failed++;
    Console.WriteLine($"  FAIL  {what}{(detail.Length > 0 ? "  -> " + detail : "")}");
}

string root = AppContext.BaseDirectory;
while (root != null && !Directory.Exists(Path.Combine(root, "deploy"))) root = Path.GetDirectoryName(root)!;
string seed = File.ReadAllText(Path.Combine(root!, "deploy", "optional-seeds", "robotic_exchange_provider_seed.sql"));

var vars = Regex.Matches(seed, @"DECLARE @(\w+) nvarchar\(\d+\) =\s*N'([^']*)';")
    .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
var rules = new List<ProviderResponseMaster>();
int id = 1;
foreach (Match m in Regex.Matches(seed,
             @"\(N'([^']*)',\s*N'(TRANSACTION|STATUS|BALANCE)',\s*N'(\w+)',\s*(?:N'([^']*)'|@(\w+))\)"))
    rules.Add(new ProviderResponseMaster
    {
        ProviderResponseMasterID = id++, TextMustexits = m.Groups[1].Value, Type = m.Groups[2].Value,
        Status = m.Groups[3].Value,
        Response = m.Groups[4].Success ? m.Groups[4].Value : vars[m.Groups[5].Value], IsActive = true
    });
// Full-JSON rows: (N'match', N'KIND', N'STATUS', 'T|S|B|F', N'<ERROR>', N'<STATUS>') filled into
// @txnTpl / @stsTpl / @balTpl / @balFailTpl exactly as the seed's REPLACE does.
foreach (Match m in Regex.Matches(seed,
             @"\(N'([^']*)',\s*N'(TRANSACTION|STATUS|BALANCE)',\s*N'(\w+)',\s*'([TSBF])',\s*N'([^']*)',\s*N'([^']*)'\)"))
{
    string rowTpl = m.Groups[4].Value switch
    {
        "T" => vars["txnTpl"].Replace("#E#", m.Groups[5].Value).Replace("#S#", m.Groups[6].Value),
        "S" => vars["stsTpl"].Replace("#E#", m.Groups[5].Value).Replace("#S#", m.Groups[6].Value),
        "B" => vars["balTpl"],
        _ => vars["balFailTpl"]
    };
    rules.Add(new ProviderResponseMaster
    {
        ProviderResponseMasterID = id++, TextMustexits = m.Groups[1].Value, Type = m.Groups[2].Value,
        Status = m.Groups[3].Value, Response = rowTpl, IsActive = true
    });
}
Console.WriteLine($"{rules.Count} rules read from the seed.");

var gw = typeof(ProviderGatewayService);
var evaluate = gw.GetMethod("EvaluateRules", BindingFlags.NonPublic | BindingFlags.Static)!;
var merge = gw.GetMethod("MergeJsonFallback", BindingFlags.NonPublic | BindingFlags.Static)!;
var render = gw.GetMethod("RenderTemplate", BindingFlags.NonPublic | BindingFlags.Static)!;

(string status, Dictionary<string, string> values) Run(string kind, string reply)
{
    var ofKind = rules.Where(r => r.Type == kind).ToList();
    object outcome = evaluate.Invoke(null, new object[] { ofKind, reply })!;
    var t = outcome.GetType();
    bool matched = (bool)t.GetProperty("Matched")!.GetValue(outcome)!;
    string mapped = (string)t.GetProperty("MappedStatus")!.GetValue(outcome)!;
    var extracted = new Dictionary<string, string>(
        (Dictionary<string, string>)t.GetProperty("ExtractedValues")!.GetValue(outcome)!, StringComparer.OrdinalIgnoreCase);
    merge.Invoke(null, new object[] { reply, extracted });
    return (matched ? mapped : "UNMATCHED->PENDING", extracted);
}

string V(Dictionary<string, string> d, string k) => d.TryGetValue(k, out var v) ? v : "";
// The reference no. the gateway records: OperatorRef (JSON backfill of OPTRANSID) first, then RefID.
string Ref(Dictionary<string, string> d) => V(d, "OperatorRef").Length > 0 ? V(d, "OperatorRef") : V(d, "RefID");
// What the Response-screen template ALONE reads (no backfill) - it must match the real reply.
Dictionary<string, string> TemplateOnly(string kind, string reply)
{
    object o = evaluate.Invoke(null, new object[] { rules.Where(x => x.Type == kind).ToList(), reply })!;
    return (Dictionary<string, string>)o.GetType().GetProperty("ExtractedValues")!.GetValue(o)!;
}

// ---- documented replies -----------------------------------------------------------------
const string ok = "{\"ERROR\":\"0\", \"STATUS\":1, \"ORDERID\":\"111602444\", \"OPTRANSID\":\"MH12241930000485\", \"MEMBERREQID\":\"10103929885\", \"MESSAGE\":\"Customer Balance Recharge Successfully\", \"COMMISSION\":null, \"MOBILENO\":\"1234567890\", \"AMOUNT\":\"65\", \"LAPUNO\":\"9876543210\", \"OPNINGBAL\":\"57764.04\", \"CLOSINGBAL\":\"57699.04\"}";
const string fail = "{\"ERROR\":\"1\", \"STATUS\":3, \"ORDERID\":\"111602444\", \"OPTRANSID\":\"MH12241930000485\", \"MEMBERREQID\":\"10103929885\", \"MESSAGE\":\"Customer Recharge is Failed\", \"COMMISSION\":null, \"MOBILENO\":\"1234567890\", \"AMOUNT\":\"65\", \"LAPUNO\":\"9876543210\", \"OPNINGBAL\":\"57764.04\", \"CLOSINGBAL\":\"57699.04\"}";
const string proc = "{\"ERROR\":\"1\", \"STATUS\":2, \"ORDERID\":\"111602444\", \"OPTRANSID\":\"MH12241930000485\", \"MEMBERREQID\":\"10103929885\", \"MESSAGE\":\"Customer Recharge is Processing\", \"COMMISSION\":null, \"MOBILENO\":\"1234567890\", \"AMOUNT\":\"65\", \"LAPUNO\":\"9876543210\", \"OPNINGBAL\":\"57764.04\", \"CLOSINGBAL\":\"57699.04\"}";
// Error-shaped replies (shape assumed from the error table: code + STATUS 3 + message).
const string dup = "{\"ERROR\":\"16\", \"STATUS\":3, \"MESSAGE\":\"Duplicate Request!\"}";
const string badIp = "{\"ERROR\":\"18\", \"STATUS\":3, \"MESSAGE\":\"Invalid Request From IP....\"}";
const string noRec = "{\"ERROR\":\"26\", \"STATUS\":3, \"MESSAGE\":\"No record found\"}";
const string err6 = "{\"ERROR\":\"6\", \"STATUS\":3, \"MESSAGE\":\"Internal Server Error!\"}";
const string lowBal = "{\"ERROR\":\"9\", \"STATUS\":3, \"MESSAGE\":\"Insufficient Balance\"}";
const string balOk = "{\"Errorcode\": \"0\", \"Status\": 1, \"Message\": \"Wallet balance retrieved successfully\", \"BuyerWalletBalance\": 1893.50, \"SellerWalletBalance\": 1242884.70}";
const string balBad = "{\"Errorcode\": \"18\", \"Status\": 3, \"Message\": \"Invalid IP\"}";

Console.WriteLine("\nRecharge call (TRANSACTION):");
var r = Run("TRANSACTION", ok);
Check("success -> SUCCESS", r.status == "SUCCESS", r.status);
Check("operator ref = OPTRANSID", Ref(r.values) == "MH12241930000485", Ref(r.values));
Check("message captured", V(r.values, "Message") == "Customer Balance Recharge Successfully", V(r.values, "Message"));
Check("opening balance via backfill", V(r.values, "OpeningBalance") == "57764.04", V(r.values, "OpeningBalance"));
Check("closing balance via backfill", V(r.values, "ClosingBalance") == "57699.04", V(r.values, "ClosingBalance"));
Check("failed -> FAILED", Run("TRANSACTION", fail).status == "FAILED");
Check("processing -> PENDING", Run("TRANSACTION", proc).status == "PENDING");
Check("duplicate (16) held, not refunded", Run("TRANSACTION", dup).status == "PENDING", Run("TRANSACTION", dup).status);
Check("internal error (6) + STATUS 3 -> FAILED (client's panel)", Run("TRANSACTION", err6).status == "FAILED", Run("TRANSACTION", err6).status);

// The live reply shape from the client's panel: extra CALLBACKID / BUYERCOMMISSION, and ids
// that may come as bare numbers.
string Live(string err, string st) => "{\"ERROR\":\"" + err + "\",\"STATUS\":" + st + ",\"ORDERID\":111602444,\"OPTRANSID\":\"MH12241930000485\",\"MEMBERREQID\":\"RCH123\",\"MESSAGE\":\"Customer Recharge Done\",\"COMMISSION\":null,\"MOBILENO\":\"1234567890\",\"AMOUNT\":65,\"LAPUNO\":\"9876543210\",\"OPNINGBAL\":57764.04,\"CLOSINGBAL\":57699.04,\"CALLBACKID\":\"\",\"BUYERCOMMISSION\":0.65}";
var lv = Run("TRANSACTION", Live("0", "1"));
Check("live shape SUCCESS: operator ref, order id, message, closing balance",
    lv.status == "SUCCESS" && V(lv.values, "RefID") == "MH12241930000485" && V(lv.values, "TxnID") == "111602444"
    && V(lv.values, "Message") == "Customer Recharge Done" && V(lv.values, "ClosingBalance") == "57699.04",
    string.Join(";", lv.values.Select(kv => $"{kv.Key}={kv.Value}")));
Check("live shape PENDING (ERROR 0, STATUS 2)", Run("TRANSACTION", Live("0", "2")).status == "PENDING");
foreach (var (e, s) in new[] { ("0", "1"), ("0", "2"), ("1", "3") })
{
    var t = TemplateOnly("TRANSACTION", Live(e, s));
    Check($"screen template alone reads the live reply (ERROR {e}, STATUS {s})",
        V(t, "RefID") == "MH12241930000485" && V(t, "TxnID") == "111602444" && V(t, "Message") == "Customer Recharge Done"
        && V(t, "OpeningBalance") == "57764.04" && V(t, "ClosingBalance") == "57699.04",
        string.Join(";", t.Select(kv => $"{kv.Key}={kv.Value}")));
}
Check("live shape FAILED (ERROR 1, STATUS 3)", Run("TRANSACTION", Live("1", "3")).status == "FAILED");
Check("insufficient balance (9) -> FAILED (nothing taken)", Run("TRANSACTION", lowBal).status == "FAILED");
Check("invalid IP (18) -> FAILED (nothing taken)", Run("TRANSACTION", badIp).status == "FAILED");

Console.WriteLine("\nStatus enquiry (STATUS):");
Check("success -> SUCCESS", Run("STATUS", ok).status == "SUCCESS");
Check("failed recharge -> FAILED", Run("STATUS", fail).status == "FAILED");
Check("processing -> PENDING", Run("STATUS", proc).status == "PENDING");
Check("invalid IP on enquiry does NOT refund", !Run("STATUS", badIp).status.StartsWith("FAIL"), Run("STATUS", badIp).status);
Check("no record on enquiry does NOT refund", !Run("STATUS", noRec).status.StartsWith("FAIL"), Run("STATUS", noRec).status);
// Enquiry replies quote STATUS ("STATUS":"1") - the client's panel shapes.
var es = Run("STATUS", Live("0", "\"1\""));
Check("enquiry \"STATUS\":\"1\" -> SUCCESS with operator ref", es.status == "SUCCESS" && V(es.values, "RefID") == "MH12241930000485", es.status);
Check("enquiry ERROR 1 + \"STATUS\":\"2\" -> PENDING", Run("STATUS", Live("1", "\"2\"")).status == "PENDING");
Check("enquiry \"STATUS\":\"3\" -> FAILED", Run("STATUS", Live("1", "\"3\"")).status == "FAILED");
const string e5 = "{\"ERROR\":\"5\",\"STATUS\":\"2\",\"ORDERID\":null,\"OPTRANSID\":null,\"MEMBERREQID\":\"RCH123\",\"MESSAGE\":\"Invalid Operator!\",\"COMMISSION\":null,\"MOBILENO\":null,\"AMOUNT\":null,\"LAPUNO\":null}";
var r5 = Run("STATUS", e5);
Check("enquiry ERROR 5 + \"STATUS\":\"2\" -> FAILED (client's panel)", r5.status == "FAILED", r5.status);
const string stsLive = "{\"ERROR\":\"0\",\"STATUS\":\"1\",\"ORDERID\":111602444,\"OPTRANSID\":\"MH12241930000485\",\"MEMBERREQID\":\"RCH123\",\"MESSAGE\":\"Customer Recharge Done\",\"COMMISSION\":null,\"MOBILENO\":\"1234567890\",\"AMOUNT\":65,\"LAPUNO\":\"9876543210\"}";
var tsl = TemplateOnly("STATUS", stsLive);
Check("screen status template alone reads the panel's enquiry shape",
    V(tsl, "RefID") == "MH12241930000485" && V(tsl, "TxnID") == "111602444" && V(tsl, "Message") == "Customer Recharge Done",
    string.Join(";", tsl.Select(kv => $"{kv.Key}={kv.Value}")));
Check("panel enquiry shape -> SUCCESS", Run("STATUS", stsLive).status == "SUCCESS");

Console.WriteLine("\nWallet balance (BALANCE):");
var b = Run("BALANCE", balOk);
Check("balance -> SUCCESS", b.status == "SUCCESS", b.status);
Check("BuyerWalletBalance captured", V(b.values, "Balance") == "1893.50", V(b.values, "Balance"));
Check("invalid IP -> FAILED", Run("BALANCE", balBad).status == "FAILED");
const string balPanel = "{\"Errorcode\":\"0\",\"Status\":1,\"Message\":\"Wallet balance retrieved successfully\",\"BuyerWalletBalance\":1893.50,\"SellerWalletBalance\":0}";
var bp = Run("BALANCE", balPanel);
Check("panel balance shape -> SUCCESS, 1893.50", bp.status == "SUCCESS" && V(bp.values, "Balance") == "1893.50", V(bp.values, "Balance"));
var tb = TemplateOnly("BALANCE", balPanel);
Check("screen balance template alone reads BuyerWalletBalance + message",
    V(tb, "Balance") == "1893.50" && V(tb, "Message") == "Wallet balance retrieved successfully",
    string.Join(";", tb.Select(kv => $"{kv.Key}={kv.Value}")));

Console.WriteLine("\nURL templates:");
string tpl = Regex.Match(seed, @"N'(/GetMobileRecharge\?[^']*)'").Groups[1].Value;
var vals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
{
    ["LoginID"] = "4091", ["Token"] = "pw", ["Number"] = "8386900044", ["OperatorCode"] = "AT",
    ["Amount"] = "10", ["RequestID"] = "RCH123", ["Circle"] = "10"
};
string url = (string)render.Invoke(null, new object[] { tpl, vals })!;
Check("recharge URL with circle", url == "/GetMobileRecharge?Apimember_id=4091&Api_password=pw&Mobile_no=8386900044&Operator_code=AT&Amount=10&Member_request_txnid=RCH123&Circle=10&OfferCheck=OFF", url);
vals["Circle"] = "";
url = (string)render.Invoke(null, new object[] { tpl, vals })!;
Check("unknown circle falls back to 50", url.Contains("&Circle=50&"), url);
string legacy = (string)render.Invoke(null, new object[] { "x?a=[Token]&b=[Missing]&c={\"k\":[1,2]}", vals })!;
Check("plain tokens unchanged", legacy == "x?a=pw&b=&c={\"k\":[1,2]}", legacy);

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
