using System.Text.Json;
using FintechApp.Data;
using FintechApp.Helpers;
using FintechApp.Interfaces.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

// Records what the dashboard and Today's Summary return for a fixed set of users and dates, so the
// output of the in-memory implementation can be diffed against the SQL-aggregate one.
//
// READ-ONLY. Run it against a restored copy whose name starts with 'FinoTest', never live:
//
//   dotnet run --project tools/verify-dashboard-aggregates -- FinoTest_PerfAgg out.json
//
// Run it once on the old code and once on the new, then compare the two files.

string db = args.ElementAtOrDefault(0) ?? string.Empty;
string outFile = args.ElementAtOrDefault(1) ?? "dashboard-dump.json";
if (!db.StartsWith("FinoTest", StringComparison.OrdinalIgnoreCase))
{
    Console.WriteLine("Refusing to run: pass a throwaway database whose name starts with 'FinoTest'.");
    return 2;
}

string connection =
    $"Server=localhost\\SQLEXPRESS;Database={db};Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=true";

var services = new ServiceCollection();
services.AddLogging();
services.AddMemoryCache();
services.AddHttpClient();
services.AddHttpContextAccessor();
services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
services.AddSingleton(typeof(FintechApp.Processing.MemoryCacheProcessing<>));
services.AddDbContext<ApplicationDbContext>(o => o.UseSqlServer(connection));
services.AddDynamicDependencyInjection();
var sp = services.BuildServiceProvider();

string[] dates = { "2026-10-22", "2026-10-23", "2026-10-26", "2026-11-08", "2026-11-09", "2026-12-10", "2026-12-11", "2026-09-01" };
int admin = 1;
int[] distributors = { 4, 5, 10 };   // 4 and 5 distributors, 10 the super-distributor
int[] retailers = { 2, 3, 6 };       // 3 is the API user with almost every transaction

var results = new SortedDictionary<string, object>(StringComparer.Ordinal);
var json = new JsonSerializerOptions { WriteIndented = true };

async Task Record(string key, Func<IServiceProvider, Task<object>> call)
{
    // A fresh scope per call, like a request: nothing cached in a DbContext leaks between cases.
    using var scope = sp.CreateScope();
    try { results[key] = await call(scope.ServiceProvider); }
    catch (Exception ex) { results[key] = "EXCEPTION: " + ex.GetType().Name + ": " + ex.Message; }
}

if (args.ElementAtOrDefault(2) == "taxcheck")
    return await TaxCheck.Run(sp) == 0 ? 0 : 1;

if (args.ElementAtOrDefault(2) == "gstcheck")
    return await GstCheck.Run(sp) == 0 ? 0 : 1;

if (args.ElementAtOrDefault(2) == "usercheck")
    return await UserCheck.Run(sp) == 0 ? 0 : 1;

if (args.ElementAtOrDefault(2) == "refcheck")
    return await RefCheck.Run(sp) == 0 ? 0 : 1;

bool reportsMode = args.ElementAtOrDefault(2) == "reports";
if (reportsMode)
{
    // Report screens instead (ReportCases.cs). Invoices need a GST number on the receiver; this
    // is a throwaway copy, so give the test users one.
    using (var scope = sp.CreateScope())
    {
        var ctx = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await ctx.Database.ExecuteSqlRawAsync(
            "UPDATE UserMasters SET GSTNo = '27ABCDE1234F1Z5', IsInvoiceApplicable = 1 WHERE UserMasterID IN (2,3,4,5,6,10) AND ISNULL(GSTNo,'') = ''");
    }
    await ReportCases.Run(Record);
}
else
foreach (var d in dates)
{
    await Record($"dash.admin.{admin}.{d}", async s => (object)(await s.GetRequiredService<IDashboardService>().Select(admin, d)));
    foreach (var u in distributors)
        await Record($"dash.dist.{u}.{d}", async s => (object)(await s.GetRequiredService<IDashboardService>().SelectForDistributor(u, d)));
    foreach (var u in retailers)
        await Record($"dash.ret.{u}.{d}", async s => (object)(await s.GetRequiredService<IDashboardService>().SelectForRetailer(u, d)));

    await Record($"today.admin.{admin}.{d}", async s => (object)(await s.GetRequiredService<ITodaySummaryService>().Select(admin, d)));
    foreach (var u in distributors)
        await Record($"today.dist.{u}.{d}", async s => (object)(await s.GetRequiredService<ITodaySummaryService>().SelectForDistributor(u, d)));
    foreach (var u in retailers)
        await Record($"today.ret.{u}.{d}", async s => (object)(await s.GetRequiredService<ITodaySummaryService>().SelectForRetailer(u, d)));
}

// ── Performance screens: the old in-memory LINQ (copied verbatim from TransactionProcessingService
// before the change) over GetAll(…, int.MaxValue), against the new SQL-side repository methods.
int perfMismatches = 0;
if (!reportsMode) {
void Same(string what, object oldV, object newV)
{
    string a = JsonSerializer.Serialize(oldV), b = JsonSerializer.Serialize(newV);
    if (a != b) { perfMismatches++; Console.WriteLine($"MISMATCH {what}\n  old {a}\n  new {b}"); }
    else Console.WriteLine($"same     {what}  ({a.Length} chars)");
}
{
    using var scope = sp.CreateScope();
    var repo = scope.ServiceProvider.GetRequiredService<FintechApp.Interfaces.Repositories.ITransactionMasterRepository>();

    // HourlyPerformance (all time).
    var allSuccess = await repo.GetAll(0, "SUCCESS", string.Empty, null, null, 1, int.MaxValue);
    var oldHist = allSuccess.Where(t => t.UpdatedateTime > t.DateTime)
        .Select(t => { double secs = Math.Round((t.UpdatedateTime - t.DateTime).TotalSeconds, 0); return secs > 60 ? 60 : secs; })
        .GroupBy(s => s).Select(g => new { ProcTime = g.Key, Count = g.Count() }).OrderBy(x => x.ProcTime).ToList();
    var newHist = (await repo.SuccessProcessingTimeHistogram())
        .Select(b => new { ProcTime = (double)b.ProcTime, Count = b.Count }).OrderBy(x => x.ProcTime).ToList();
    Same("HourlyPerformance", oldHist, newHist);

    // AllProviderWisePerformance: open range, and each busy date.
    var ranges = new List<(DateTime?, DateTime?)> { (null, null), (new DateTime(2026, 10, 1), null), (null, new DateTime(2026, 10, 31, 23, 59, 59)) };
    foreach (var d in dates) { var s0 = DateTime.Parse(d).Date; ranges.Add((s0, s0.AddDays(1).AddSeconds(-1))); }
    foreach (var (from, to) in ranges)
    {
        var all = await repo.GetAll(0, string.Empty, string.Empty, from, to, 1, int.MaxValue);
        var oldP = all.GroupBy(t => t.ProviderID).Select(g =>
        {
            var total = g.Count(); var success = g.Count(t => t.Status == "SUCCESS");
            return new { ProviderID = g.Key, TotalCount = total, SuccessCount = success,
                FailureCount = g.Count(t => t.Status == "FAILED"), PendingCount = g.Count(t => t.Status == "PENDING"),
                RefundCount = g.Count(t => t.Status == "REFUND"), TotalAmount = g.Sum(t => t.Amount),
                SuccessAmount = g.Where(t => t.Status == "SUCCESS").Sum(t => t.Amount),
                SuccessRate = total > 0 ? Math.Round((double)success / total * 100, 2) : 0 };
        }).ToList();
        var newP = (await repo.AggregateByProvider(from, to)).OrderByDescending(p => p.LastDateTime).Select(p => new
        {
            p.ProviderID, p.TotalCount, p.SuccessCount, p.FailureCount, p.PendingCount, p.RefundCount, p.TotalAmount, p.SuccessAmount,
            SuccessRate = p.TotalCount > 0 ? Math.Round((double)p.SuccessCount / p.TotalCount * 100, 2) : 0
        }).ToList();
        Same($"AllProviderWise {from:yyyy-MM-dd}..{to:yyyy-MM-dd}", oldP, newP);
    }

    // Last12hr / ProviderWise: the rows fed to BuildIntervalPerformance, compared via the same calculation.
    static object Intervals(IEnumerable<FintechApp.Entities.TransactionMaster> txns, DateTime start) => txns
        .Where(t => t.UpdatedateTime > t.DateTime)
        .Select(t => new { Bucket = (int)((t.DateTime - start).TotalHours) / 2, ProcTime = Math.Round((t.UpdatedateTime - t.DateTime).TotalSeconds, 2) })
        .GroupBy(x => x.Bucket).OrderBy(g => g.Key)
        .Select(g => new { IntervalStart = start.AddHours(g.Key * 2).ToString("hh:mm tt"), AvgProcTime = Math.Round(g.Average(x => x.ProcTime), 2), Count = g.Count() })
        .ToList();
    foreach (var d in dates)
    {
        DateTime start = DateTime.Parse(d).Date, end = start.AddDays(1).AddSeconds(-1);
        var all = await repo.GetAll(0, "SUCCESS", string.Empty, start, end, 1, int.MaxValue);
        Same($"Intervals all-providers {d}", Intervals(all, start), Intervals(await repo.GetSuccessTimings(start, end), start));
        foreach (var pid in all.Select(t => t.ProviderID).Distinct())
            Same($"Intervals provider {pid} {d}", Intervals(all.Where(t => t.ProviderID == pid), start), Intervals(await repo.GetSuccessTimings(start, end, pid), start));
    }
}
Console.WriteLine($"performance checks: {perfMismatches} mismatched");
}

// Tuples serialise as {"Item1":..,"Item2":..}; IncludeFields makes that happen.
json.IncludeFields = true;
File.WriteAllText(outFile, JsonSerializer.Serialize(results, json));
int exceptions = results.Values.Count(v => v is string s && s.StartsWith("EXCEPTION"));
int failures = results.Values.Count(v => JsonSerializer.Serialize(v, json).Contains("\"Item1\": \"") && !JsonSerializer.Serialize(v, json).Contains("\"Item1\": \"OK\""));
Console.WriteLine($"{results.Count} cases written to {outFile}; {exceptions} threw, {failures} returned a failure message.");
return 0;
