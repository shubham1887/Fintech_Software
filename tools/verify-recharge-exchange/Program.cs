// verify-recharge-exchange — runs the Recharge Exchange seed's response rules through the
// gateway's OWN rule engine and JSON backfill (reflection on ProviderGatewayService), against
// their documented replies AND a real reply they sent, plus their callback through the generic
// callback parser. It derives what is written on the transaction the same way the gateway does:
// reference no., message, closing balance and provider commission (margin). No provider call,
// no database. The rules are read out of deploy/optional-seeds/recharge_exchange_provider_seed.sql.
//
//   dotnet run --project tools/verify-recharge-exchange

using System.Reflection;
using System.Text.RegularExpressions;
using FintechApp.Entities;
using FintechApp.Services;
using FintechApp.Services.Callbacks;

int passed = 0, failed = 0;
void Check(string what, bool ok, string detail = "")
{
    if (ok) { passed++; Console.WriteLine($"  ok    {what}"); return; }
    failed++;
    Console.WriteLine($"  FAIL  {what}{(detail.Length > 0 ? "  -> " + detail : "")}");
}

string root = AppContext.BaseDirectory;
while (root != null && !Directory.Exists(Path.Combine(root, "deploy"))) root = Path.GetDirectoryName(root)!;
string seed = File.ReadAllText(Path.Combine(root!, "deploy", "optional-seeds", "recharge_exchange_provider_seed.sql"));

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
Console.WriteLine($"{rules.Count} rules read from the seed.");

const BindingFlags PS = BindingFlags.NonPublic | BindingFlags.Static;
var gw = typeof(ProviderGatewayService);
var evaluate = gw.GetMethod("EvaluateRules", PS)!;
var merge = gw.GetMethod("MergeJsonFallback", PS)!;
var render = gw.GetMethod("RenderTemplate", PS)!;
var firstValue = gw.GetMethod("FirstValue", PS)!;
var tryReadDecimal = gw.GetMethod("TryReadDecimal", PS)!;

string First(Dictionary<string, string> d, params string[] keys) => (string)firstValue.Invoke(null, new object[] { d, keys })!;
decimal? Dec(Dictionary<string, string> d, params string[] keys)
{
    var args = new object[] { d, 0m, keys };
    return (bool)tryReadDecimal.Invoke(null, args)! ? (decimal)args[1] : null;
}

// What lands on the transaction - the same key lists BuildDispatchResult / CheckTransactionStatus use.
Outcome Run(string kind, string reply)
{
    var ofKind = rules.Where(r => r.Type == kind).ToList();
    object outcome = evaluate.Invoke(null, new object[] { ofKind, reply })!;
    var t = outcome.GetType();
    bool matched = (bool)t.GetProperty("Matched")!.GetValue(outcome)!;
    string mapped = (string)t.GetProperty("MappedStatus")!.GetValue(outcome)!;
    var v = new Dictionary<string, string>(
        (Dictionary<string, string>)t.GetProperty("ExtractedValues")!.GetValue(outcome)!, StringComparer.OrdinalIgnoreCase);
    merge.Invoke(null, new object[] { reply, v });
    return new Outcome(matched ? mapped : "UNMATCHED->PENDING",
        First(v, "OperatorRef", "RefID", "TxnID", "TransactionID", "OrderID", "ReferenceNo"),
        First(v, "Message", "Description"),
        Dec(v, "ClosingBalance", "ClBal", "Balance"),
        Dec(v, "Commission", "Comm", "CommissionAmount"), v);
}
string V(Dictionary<string, string> d, string k) => d.TryGetValue(k, out var v) ? v : "";
string Show(Outcome o) => $"status={o.Status} ref={o.RefNo} msg={o.Message} bal={o.ClosingBalance} comm={o.Commission}";

// ---- the REAL reply they sent (bare numbers, extra "margin"), in all three statuses ------
string Real(string s, string msg) => "{\"status\":\"" + s + "\",\"message\":\"" + msg + "\",\"transid\":\"26112671220260802\",\"optransid\":\"234986722\",\"referenceid\":965135551,\"number\":\"9003525026\",\"amount\":219,\"balance\":0,\"margin\":2.00}";
// ---- the documented shape (everything quoted, pretty-printed, no margin) ----------------
string Doc(string s) => "{\n  \"status\":\"" + s + "\",\n  \"message\":\"Recharge " + s + "\",\n  \"transid\":\"34669\",\n  \"optransid\":\"MH02565853234\",\n  \"referenceid\":\"1565464\",\n  \"number\":\"7990607312\",\n  \"amount\":\"30\",\n  \"balance\":\"1516.30\"\n}";
string Sts(string s) => "{\n  \"status\":\"" + s + "\",\n  \"optransid\":\"MH02565853234\",\n  \"referenceid\":\"1565464\",\n  \"amount\":\"30\",\n  \"number\":\"7990607312\",\n  \"message\":\"Recharge " + s + "\"\n}";
const string authErr = "{\"status\":\"FAIL\",\"message\":\"Invalid Token\"}";
const string balOk = "{\n\"status\":\"SUCCESS\",\n\"message\":\"Balance Found.\",\n\"balance\":\"1516.30\",\n\"sellbalance\":\"116.30\"\n}";
const string balBare = "{\"status\":\"SUCCESS\",\"message\":\"Balance Found.\",\"balance\":1516.30,\"sellbalance\":116.30}";

Console.WriteLine("\nRecharge call - the real reply (bare numbers + margin):");
foreach (var (st, msg, want) in new[] { ("SUCCESS", "Transaction Success", "SUCCESS"), ("FAIL", "Transaction Failed", "FAILED"), ("PENDING", "Transaction Pending", "PENDING") })
{
    var o = Run("TRANSACTION", Real(st, msg));
    Check($"{st} -> {want}", o.Status == want, Show(o));
    Check($"{st}: reference no. = operator id 234986722 (not their 965135551)", o.RefNo == "234986722", Show(o));
    Check($"{st}: message", o.Message == msg, Show(o));
    Check($"{st}: closing balance 0", o.ClosingBalance == 0m, Show(o));
    Check($"{st}: margin Rs 2.00 -> provider commission", o.Commission == 2.00m, Show(o));
}
// The template on the Response screen must itself read the real reply, not lean on the backfill.
Dictionary<string, string> TemplateOnly(string kind, string reply)
{
    object o = evaluate.Invoke(null, new object[] { rules.Where(r => r.Type == kind).ToList(), reply })!;
    return (Dictionary<string, string>)o.GetType().GetProperty("ExtractedValues")!.GetValue(o)!;
}
var tt = TemplateOnly("TRANSACTION", Real("SUCCESS", "Transaction Success"));
Check("screen template alone reads optransid, referenceid, message, balance, margin",
    V(tt, "RefID") == "234986722" && V(tt, "TxnID") == "965135551" && V(tt, "Message") == "Transaction Success"
    && V(tt, "Balance") == "0" && V(tt, "Commission") == "2.00",
    string.Join(";", tt.Select(kv => $"{kv.Key}={kv.Value}")));
var ts = TemplateOnly("STATUS", "{\"status\":\"SUCCESS\",\"message\":\"Transaction Success\",\"optransid\":\"234986722\",\"referenceid\":\"965135551\",\"number\":\"9003525026\",\"amount\":\"219\",\"margin\":2.00}");
Check("screen status template alone reads optransid, referenceid, margin",
    V(ts, "RefID") == "234986722" && V(ts, "TxnID") == "965135551" && V(ts, "Commission") == "2.00",
    string.Join(";", ts.Select(kv => $"{kv.Key}={kv.Value}")));
var pe = Run("TRANSACTION", Real("PENDING", "Transaction Pending").Replace("\"234986722\"", "\"\""));
Check("PENDING before the operator answers (optransid empty) -> their id kept", pe.Status == "PENDING" && pe.RefNo == "965135551", Show(pe));

Console.WriteLine("\nRecharge call - the documented reply (all quoted, no margin):");
var d = Run("TRANSACTION", Doc("SUCCESS"));
Check("SUCCESS -> SUCCESS, operator id, balance 1516.30, no commission",
    d.Status == "SUCCESS" && d.RefNo == "MH02565853234" && d.ClosingBalance == 1516.30m && d.Commission == null, Show(d));
Check("FAIL -> FAILED", Run("TRANSACTION", Doc("FAIL")).Status == "FAILED");
Check("PENDING -> PENDING", Run("TRANSACTION", Doc("PENDING")).Status == "PENDING");
var ae = Run("TRANSACTION", authErr);
Check("bad token on dispatch -> FAILED with its message (nothing taken)", ae.Status == "FAILED" && ae.Message == "Invalid Token", Show(ae));

Console.WriteLine("\nStatus enquiry (STATUS):");
var s1 = Run("STATUS", Sts("SUCCESS"));
Check("SUCCESS -> SUCCESS with operator id + message", s1.Status == "SUCCESS" && s1.RefNo == "MH02565853234" && s1.Message == "Recharge SUCCESS", Show(s1));
var sr = Run("STATUS", Real("SUCCESS", "Transaction Success"));
Check("SUCCESS (real shape, bare amount) -> SUCCESS", sr.Status == "SUCCESS" && sr.RefNo == "234986722", Show(sr));
Check("FAIL -> FAILED", Run("STATUS", Sts("FAIL")).Status == "FAILED");
Check("REFUND -> FAILED", Run("STATUS", Sts("REFUND")).Status == "FAILED");
Check("PENDING -> PENDING", Run("STATUS", Sts("PENDING")).Status == "PENDING");
Check("bad token on enquiry does NOT refund", !Run("STATUS", authErr).Status.StartsWith("FAIL"), Run("STATUS", authErr).Status);

// The shapes from the client's own (older) panel rules for this provider.
const string panelSts = "{\"status\":\"SUCCESS\",\"message\":\"Transaction Success\",\"optransid\":\"234986722\",\"referenceid\":\"965135551\",\"number\":\"9003525026\",\"amount\":\"219\",\"margin\":2.00}";
var ps = Run("STATUS", panelSts);
Check("panel shape: enquiry SUCCESS, operator id, margin read", ps.Status == "SUCCESS" && ps.RefNo == "234986722" && ps.Commission == 2.00m, Show(ps));
var pf = Run("STATUS", panelSts.Replace("SUCCESS", "FAIL").Replace("Transaction Success", "Transaction Failed"));
Check("panel shape: enquiry FAIL -> FAILED", pf.Status == "FAILED" && pf.Message == "Transaction Failed", Show(pf));
const string unknow = "{\"status\":\"UNKNOW\",\"message\":\"Transaction Not Found\",\"optransid\":\"\",\"referenceid\":\"\",\"number\":\"\",\"amount\":\"0\",\"margin\":0}";
var pu = Run("STATUS", unknow);
Check("panel shape: UNKNOW (no such transid) -> FAILED", pu.Status == "FAILED" && pu.Message == "Transaction Not Found", Show(pu));

Console.WriteLine("\nWallet balance (BALANCE) - CheckBalance reads Balance/ClBal/MainBalance/RechargeBalance/ClosingBalance:");
foreach (var (name, reply) in new[] { ("quoted", balOk), ("bare number", balBare) })
{
    var b = Run("BALANCE", reply);
    decimal? bal = Dec(b.Values, "Balance", "ClBal", "MainBalance", "RechargeBalance", "ClosingBalance");
    Check($"{name}: SUCCESS and balance 1516.30 (not sellbalance)", b.Status == "SUCCESS" && bal == 1516.30m, $"{b.Status} {bal}");
}
Check("FAIL -> FAILED", Run("BALANCE", authErr).Status == "FAILED");

Console.WriteLine("\nURL template:");
string tpl = Regex.Match(seed, @"N'(/Transaction\?[^']*)'").Groups[1].Value;
var vals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
{
    ["LoginID"] = "u1", ["Token"] = "tk", ["Number"] = "7990607312", ["OperatorCode"] = "14",
    ["Amount"] = "30", ["RequestID"] = "RCH123"
};
string url = (string)render.Invoke(null, new object[] { tpl, vals })!;
Check("recharge URL", url == "/Transaction?userid=u1&token=tk&opcode=14&number=7990607312&amount=30&transid=RCH123", url);

Console.WriteLine("\nCallback (their documented GET push):");
var q = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
{
    ["status"] = "SUCCESS", ["opid"] = "MH02565853234", ["yourtransid"] = "RCH123",
    ["txnid"] = "80358989", ["number"] = "7990607312", ["amount"] = "30", ["message"] = "Recharge Success"
};
var parsed = new GenericProviderCallbackParser().Parse(new ProviderMaster(), q, string.Empty, new Dictionary<string, string>());
Check("callback accepted, matched on yourtransid, operator id = opid",
    parsed.Verified && parsed.Callback.RequestID == "RCH123" && parsed.Callback.ReferenceNo == "MH02565853234" && parsed.Callback.Status == "SUCCESS",
    $"{parsed.Message} {parsed.Callback.RequestID} {parsed.Callback.ReferenceNo} {parsed.Callback.Status}");
// Panel shape of a failure push: status=FAIL&opid=&txnid=51889491&yourtransid=..
var qf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
{
    ["status"] = "FAIL", ["opid"] = "", ["txnid"] = "51889491", ["yourtransid"] = "RCH123",
    ["number"] = "7990607312", ["amount"] = "30", ["message"] = "Operator down"
};
var pfc = new GenericProviderCallbackParser().Parse(new ProviderMaster(), qf, "", new Dictionary<string, string>()).Callback;
Check("FAIL push (empty opid) -> FAILURE on our transid, with its reason",
    pfc.Status == "FAILURE" && pfc.RequestID == "RCH123" && pfc.Description == "Operator down", $"{pfc.Status} {pfc.RequestID} {pfc.Description}");

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

record Outcome(string Status, string RefNo, string Message, decimal? ClosingBalance, decimal? Commission, Dictionary<string, string> Values);
