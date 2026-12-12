using Fino.RabiPayApi.Configuration;
using Fino.RabiPayApi.Repositories;
using Fino.RabiPayApi.Requests;
using Fino.RabiPayApi.Responses;
using Fino.RabiPayApi.Services;
using Microsoft.Extensions.Configuration;

// Live check of the RabiPay credentials against RabiPay's SANDBOX — no real money can move.
//
// Runs the real Fino.RabiPayApi code (the same signing, payload and parsing the API uses) against
// https://api.rabipay.in/api/v1/gateway/sandbox with RabiPay's four fixed test accounts:
//   balance -> payout x4 -> status of each (by their transaction_id, and by our order_id).
//
// Keys come from the environment (RABIPAY_CLIENT_ID / RABIPAY_CLIENT_SECRET) or are typed at the
// prompt with the secret hidden. They are never written anywhere and never printed.
//
//   dotnet run --project tools/probe-rabipay-sandbox

const string SandboxBase = "https://api.rabipay.in/api/v1/gateway/sandbox";

string clientId = Environment.GetEnvironmentVariable("RABIPAY_CLIENT_ID");
string clientSecret = Environment.GetEnvironmentVariable("RABIPAY_CLIENT_SECRET");

if (string.IsNullOrWhiteSpace(clientId))
{
    Console.Write("RabiPay client_id: ");
    clientId = Console.ReadLine();
}
if (string.IsNullOrWhiteSpace(clientSecret))
{
    Console.Write("RabiPay client_secret (hidden): ");
    clientSecret = ReadHidden();
}
clientId = (clientId ?? string.Empty).Trim();
clientSecret = (clientSecret ?? string.Empty).Trim();
if (clientId.Length == 0 || clientSecret.Length == 0)
{
    Console.WriteLine("No credentials given - nothing sent.");
    return 2;
}

// Sandbox is forced twice over: the config switch AND a base URL that already ends in /sandbox.
var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
{
    ["RabiPayApi:BaseUrl"] = SandboxBase,
    ["RabiPayApi:UseSandbox"] = "true",
    ["RabiPayApi:TimeoutSeconds"] = "60"
}).Build();
var creds = new RabiPayCredentials { BaseUrl = SandboxBase, ClientID = clientId, ClientSecret = clientSecret, UseSandbox = true };
var service = new RabiPayApiService(new RabiPayApiClient(new SimpleFactory()), config);

int problems = 0;
string run = DateTime.Now.ToString("yyMMddHHmmss");

Console.WriteLine();
Console.WriteLine($"RabiPay SANDBOX probe  ({SandboxBase})   client_id {Mask(clientId)}");
Console.WriteLine($"Clock check: this server's UTC is {DateTime.UtcNow:HH:mm:ss} - tokens die after 5 s, so it must be NTP-synced.");
Console.WriteLine(new string('=', 100));

// 1. Balance: the cheapest proof that client_id, client_secret, the clock and the IP whitelist are right.
Console.WriteLine("\n1) Wallet balance  GET /sandbox/fund-transfer/balance");
var bal = await service.GetBalance(creds);
Show(bal);
if (!bal.Success || !bal.ApiSuccess)
{
    problems++;
    Console.WriteLine("   -> " + Diagnose(bal));
    if (bal.HttpStatus is 401 or 403)
    {
        Console.WriteLine("\nAuth/IP is refused, so payouts would be refused too - stopping here.");
        return 1;
    }
}
else Console.WriteLine($"   OK  balance {bal.Balance:0.00}  hold {bal.HoldBalance:0.00}");

// 2. Payouts against the four fixed test accounts, then a status check of each.
var cases = new[]
{
    ("2222222222", "HDFC0000002", "SUCCESS",  "HDFC Bank"),
    ("1111111111", "SBIN0000001", "PENDING",  "State Bank of India"),
    ("3333333333", "ICIC0000003", "FAILED",   "ICICI Bank"),
    ("4444444444", "AXIS0000004", "FAILED",   "Axis Bank"),
};

foreach (var (account, ifsc, expected, bank) in cases)
{
    string orderId = $"FINOTEST{run}{account[0]}";
    Console.WriteLine($"\n2) Payout to {account}/{ifsc}  (expect final {expected})  order_id {orderId}");
    var pay = await service.SendPayout(new PayoutRequest
    {
        OrderID = orderId, PaymentMethod = "IMPS", AccountHolderName = "Test User", BankName = bank,
        AccountNumber = account, IFSC = ifsc, Mobile = "9876543210", Amount = 10,
        AccountType = "saving", Remark = "Fino sandbox test"
    }, creds);
    Show(pay);
    if (!pay.Success || !pay.ApiSuccess) { problems++; Console.WriteLine("   -> " + Diagnose(pay)); continue; }
    Console.WriteLine($"   accepted: status {pay.Status}, transaction_id {pay.TransactionID}");

    // Sandbox documents its fixed transaction_ids as the valid status keys; production asks by our
    // order_id. Both are tried so we learn whether the sandbox also answers by order_id.
    var byTxn = await service.GetPayoutStatus(new PayoutStatusRequest { TransactionID = pay.TransactionID }, creds);
    Console.Write("   status by transaction_id: ");
    Line(byTxn);
    if (byTxn.ApiSuccess && byTxn.Status != expected) { problems++; Console.WriteLine($"   -> expected {expected}"); }

    var byOrder = await service.GetPayoutStatus(new PayoutStatusRequest { OrderID = orderId }, creds);
    Console.Write("   status by order_id:       ");
    Line(byOrder);
}

Console.WriteLine();
Console.WriteLine(new string('=', 100));
Console.WriteLine(problems == 0 ? "All sandbox calls answered as documented." : $"{problems} problem(s) - see the -> lines above.");
return problems == 0 ? 0 : 1;

static void Show(RabiPayApiResponse r)
{
    string raw = (r.Data ?? string.Empty).Replace("\r", " ").Replace("\n", " ");
    if (raw.Length > 400) raw = raw[..400] + "...";
    Console.WriteLine($"   HTTP {(r.HttpStatus == 0 ? "-" : r.HttpStatus.ToString())}  {raw}");
}

static void Line(RabiPayApiResponse r)
{
    if (!r.Success || !r.ApiSuccess) Console.WriteLine($"HTTP {r.HttpStatus} {r.Message}");
    else Console.WriteLine($"{r.Status}  utr {Or(r.UtrNumber)}  refund {Or(r.RefundStatus)}  \"{r.Message}\"");
}

static string Or(string s) => string.IsNullOrWhiteSpace(s) ? "-" : s;

static string Diagnose(RabiPayApiResponse r)
{
    string m = r.Message ?? string.Empty;
    if (r.Retryable) return "no answer (network/timeout/5xx) - check outbound HTTPS from this server.";
    if (m.Contains("IP not whitelisted", StringComparison.OrdinalIgnoreCase)) return "this server's public IP is not whitelisted at RabiPay - ask them to add it.";
    if (m.Contains("too old", StringComparison.OrdinalIgnoreCase)) return "token too old - this server's clock is off; sync it (w32tm /resync).";
    if (m.Contains("signature", StringComparison.OrdinalIgnoreCase)) return "wrong client_secret for this client_id.";
    if (m.Contains("Invalid client_id", StringComparison.OrdinalIgnoreCase)) return "client_id not recognised.";
    if (m.Contains("inactive", StringComparison.OrdinalIgnoreCase)) return "RabiPay has the credentials marked inactive - contact them.";
    return $"refused: {m}";
}

static string Mask(string v) => v.Length <= 6 ? "***" : v[..4] + new string('*', v.Length - 6) + v[^2..];

static string ReadHidden()
{
    if (Console.IsInputRedirected) return Console.ReadLine();
    var sb = new System.Text.StringBuilder();
    while (true)
    {
        var k = Console.ReadKey(intercept: true);
        if (k.Key == ConsoleKey.Enter) break;
        if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; continue; }
        sb.Append(k.KeyChar);
    }
    Console.WriteLine();
    return sb.ToString();
}

sealed class SimpleFactory : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new HttpClient();
}
