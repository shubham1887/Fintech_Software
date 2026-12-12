// Read-only probe of an Eko account. Nothing here moves money.
//
//   $env:EKO_DEVELOPER_KEY = "..."; $env:EKO_ACCESS_KEY = "..."; $env:EKO_INITIATOR_ID = "..."
//   $env:EKO_USER_CODE = "..."          # optional
//   $env:EKO_BASE_URL  = "..."          # optional, default = UAT (staging.eko.in)
//   dotnet run --project tools/probe-eko-uat
//
// Keys are read from the environment only, so none ends up in the repository.
using Fino.EkoApi.Configuration;
using Fino.EkoApi.Endpoints;
using Fino.EkoApi.Extensions;
using Fino.EkoApi.Security;
using Fino.EkoApi.Services;
using Microsoft.Extensions.DependencyInjection;

int failures = 0;
void Check(string name, bool ok, string detail = "")
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "  -> " + detail : "")}");
    if (!ok) failures++;
}

// 1. Signature against Eko's published test vector (no network).
Check("secret-key test vector",
    EkoSigner.SecretKey("test-access-key-123", "1700000000000") == "88lqTf9ew69XbVbeczjxVL8/B4vibfp1MvTi1mIj2Xo=");

var creds = new EkoCredentials
{
    BaseUrl = Environment.GetEnvironmentVariable("EKO_BASE_URL") ?? EkoCredentials.SandboxUrl,
    DeveloperKey = Environment.GetEnvironmentVariable("EKO_DEVELOPER_KEY") ?? "",
    AccessKey = Environment.GetEnvironmentVariable("EKO_ACCESS_KEY") ?? "",
    InitiatorId = Environment.GetEnvironmentVariable("EKO_INITIATOR_ID") ?? "",
    DefaultUserCode = Environment.GetEnvironmentVariable("EKO_USER_CODE") ?? "",
};
if (!creds.IsComplete)
{
    Console.WriteLine("No EKO_* keys in the environment - live checks skipped.");
    return failures;
}

var sp = new ServiceCollection().AddEkoApi().BuildServiceProvider();
var eko = sp.GetRequiredService<IEkoApiService>();

async Task Probe(string slug, Dictionary<string, object> args, Func<Fino.EkoApi.Responses.EkoResponse, bool> ok)
{
    var r = await eko.Call(slug, args.ToDictionary(k => k.Key, k => (object)k.Value), creds);
    string raw = r.Raw.Length > 260 ? r.Raw[..260] + "..." : r.Raw;
    Check(slug, r.Attempted && ok(r), $"http={r.HttpStatus} status={r.Status} type={r.ResponseTypeId} msg={r.Message} | {raw}");
}

await Probe(EkoEndpoints.GetBanks, new(), r => r.IsSuccess);
await Probe(EkoEndpoints.GetIfscDetails, new() { ["ifsc"] = "SBIN0007515" }, r => r.HttpStatus == 200);
await Probe(EkoEndpoints.BbpsCategories, new(), r => r.IsSuccess);
await Probe(EkoEndpoints.BbpsLocations, new(), r => r.IsSuccess);
await Probe(EkoEndpoints.BbpsOperators, new() { ["category"] = 8 }, r => r.IsSuccess);
await Probe(EkoEndpoints.BbpsOperatorParameters, new() { ["operator_id"] = 5 }, r => r.HttpStatus == 200);
await Probe(EkoEndpoints.BbpsOperatorCircle, new() { ["customer_mobile"] = "9999999999" }, r => r.HttpStatus == 200);
await Probe(EkoEndpoints.GetAllServices, new(), r => r.HttpStatus == 200);
await Probe(EkoEndpoints.GetWalletBalance, new() { ["customer_id"] = creds.InitiatorId, ["customer_id_type"] = "mobile_number" }, r => r.HttpStatus == 200);
await Probe(EkoEndpoints.TransactionInquiry, new() { ["client_ref_id"] = eko.NewClientRefId("PRB") }, r => r.HttpStatus == 200);
await Probe(EkoEndpoints.AepsShopTypes, new(), r => r.HttpStatus == 200);
await Probe(EkoEndpoints.AepsStates, new(), r => r.HttpStatus == 200);
await Probe(EkoEndpoints.DmtGetRecipients, new() { ["customer_id"] = "9999999999" }, r => r.HttpStatus == 200);
if (!string.IsNullOrWhiteSpace(creds.DefaultUserCode))
    await Probe(EkoEndpoints.GetUserServices, new(), r => r.HttpStatus == 200);

Console.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAILED");
return failures;
