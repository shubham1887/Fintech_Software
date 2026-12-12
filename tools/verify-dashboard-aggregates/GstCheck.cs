using FintechApp.Interfaces.Repositories;
using FintechApp.Interfaces.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;

/// <summary>
/// Admin GST report: the new SQL sums against the old in-memory grouping run over the WHOLE month
/// (must be identical), and against what the old code returned (old range, 10,000 cap) to show
/// what the fix changes.
/// </summary>
static class GstCheck
{
    static string OldGrouping(List<FintechApp.Entities.TransactionMaster> txns) =>
        JsonConvert.SerializeObject(txns.GroupBy(t => t.UserID).Select(g => new
        {
            UserID = g.Key,
            DistributerUserID = g.First().DistributerUserID,
            SuperDistributerUserID = g.First().SuperDistributerUserID,
            SuccessCount = g.Count(),
            SuccessAmt = g.Sum(t => t.Amount),
            GST = g.Sum(t => t.AdminGST + t.RetailerGST + t.DistributerGST + t.SuperDistributerGST),
            Commission = g.Sum(t => t.RetailerCommission + t.DistributerCommission + t.SuperDistributerCommission + t.AdminCommission)
        }).ToList());

    public static async Task<int> Run(IServiceProvider sp)
    {
        int bad = 0, changed = 0, cases = 0;
        foreach (int userId in new[] { 0, 2, 3, 4, 10, 12, 13, 99999 })
        foreach (var (y, m) in new[] { (2026, 8), (2026, 9), (2026, 10), (2026, 11), (2026, 12) })
        {
            using var scope = sp.CreateScope();
            var svc = scope.ServiceProvider.GetRequiredService<ITransactionMasterService>();
            var repo = scope.ServiceProvider.GetRequiredService<ITransactionMasterRepository>();
            cases++;

            string fresh = JsonConvert.SerializeObject(await svc.GstAdminByUser(userId, y, m));

            var from = new DateTime(y, m, 1);
            var whole = await repo.Query(userId, "SUCCESS", from, from.AddMonths(1).AddTicks(-1))
                .OrderByDescending(t => t.DateTime).ToListAsync();
            string reference = OldGrouping(whole);

            var oldRows = await repo.GetAll(userId, "SUCCESS", "", from,
                new DateTime(y, m, DateTime.DaysInMonth(y, m)), 1, 10000);
            string old = OldGrouping(oldRows);

            bool same = fresh == reference;
            if (!same) bad++;
            if (fresh != old) changed++;
            Console.WriteLine($"{(same ? "same    " : "MISMATCH")} user {userId,5} {y}-{m:00}: rows {whole.Count,4} (old code saw {oldRows.Count,4})"
                + (fresh != old ? "  <- report changes" : ""));
            if (!same) { Console.WriteLine("   new: " + fresh); Console.WriteLine("   ref: " + reference); }
        }

        // The cap: the old code stopped at 10,000 newest rows. Same grouping capped at 500 here,
        // to show what a capped month looked like against the full sum.
        using (var scope = sp.CreateScope())
        {
            var svc = scope.ServiceProvider.GetRequiredService<ITransactionMasterService>();
            var repo = scope.ServiceProvider.GetRequiredService<ITransactionMasterRepository>();
            var full = await svc.GstAdminByUser(0, 2026, 11);
            var capped = await repo.GetAll(0, "SUCCESS", "", new DateTime(2026, 11, 1), new DateTime(2026, 12, 1).AddTicks(-1), 1, 500);
            Console.WriteLine($"cap demo 2026-11 all users: full {full.Sum(r => r.SuccessCount)} txns / {full.Sum(r => r.SuccessAmt):0.00}; capped at 500: {capped.Count} txns / {capped.Sum(t => t.Amount):0.00}");
        }

        Console.WriteLine($"gstcheck: {cases} cases, {bad} mismatched, {changed} differ from the old output");
        return bad;
    }
}
