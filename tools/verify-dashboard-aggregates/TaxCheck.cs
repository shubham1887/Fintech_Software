using FintechApp.Interfaces.Services;
using FintechApp.Requests;
using FintechApp.Requests.Tax;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;

/// <summary>Admin GST report through the real controller: admin / support get data, every other role is refused.</summary>
static class TaxCheck
{
    public static async Task<int> Run(IServiceProvider sp)
    {
        const string key = "0123456789abcdef0123456789abcdef", iv = "abcdef9876543210";
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["Encryption:Key"] = key, ["Encryption:IV"] = iv }).Build();
        var ed = new FintechApp.Helpers.EncryptDecrypt(key, iv);
        int bad = 0;

        foreach (var (role, name, allowed) in new[] { (1, "Admin", true), (6, "Support", true), (2, "SuperDistributor", false),
                                                      (3, "Distributor", false), (4, "Retailer", false), (5, "ApiUser", false), (7, "Client", false) })
        foreach (int target in new[] { 0, 3 })
        {
            using var scope = sp.CreateScope();
            var ctl = new FintechApp.Controllers.TaxController(config,
                scope.ServiceProvider.GetRequiredService<ITransactionMasterService>(),
                scope.ServiceProvider.GetRequiredService<IReportAnalyticsService>());
            var api = new APIRequest
            {
                KeyData = ed.Encrypt(JsonConvert.SerializeObject(new KeyDataModel { UserID = 3, UserTypeID = role, SessionToken = "t" })),
                Request = ed.Encrypt(JsonConvert.SerializeObject(new TaxGstAdminRequest { UserID = target, Month = 11, Year = 2026 })),
            };
            var r = await ctl.SelectGSTDetailReportForAdmin(api);
            bool gotData = !string.IsNullOrEmpty(r.Data) && r.Data.Contains("\"List\"");
            bool pass = gotData == allowed;
            if (!pass) bad++;
            string detail = gotData ? "data: " + r.Data.Substring(0, Math.Min(90, r.Data.Length)) : $"{r.Status}: {r.Message}";
            Console.WriteLine($"{(pass ? "pass" : "FAIL")}  {name,-16} target user {target}: {detail}");
        }
        Console.WriteLine($"taxcheck: {bad} failed");
        return bad;
    }
}
