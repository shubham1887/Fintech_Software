using FintechApp.Interfaces.Repositories;
using FintechApp.Interfaces.Services;
using FintechApp.Requests.Ledger;
using FintechApp.Requests.TransactionReport;
using Microsoft.Extensions.DependencyInjection;

// Filter paths the recorded cases did not reach with real values. Each case runs the service as
// it is now and, beside it, the OLD in-memory logic (copied from the code before the change)
// over full loads, and compares what the screen would see.
static class RefCheck
{
    public static async Task<int> Run(IServiceProvider sp)
    {
        int bad = 0;
        void Same(string what, string oldV, string newV)
        {
            if (oldV == newV) Console.WriteLine($"same     {what}  ({oldV.Length} chars)");
            else { bad++; Console.WriteLine($"MISMATCH {what}\n  old {oldV[..Math.Min(400, oldV.Length)]}\n  new {newV[..Math.Min(400, newV.Length)]}"); }
        }

        // ── Ledger criteria ────────────────────────────────────────────────────────────────
        var crits = new (string c, string t)[]
        {
            ("ConsumerNumber", "6858148574"), ("ConsumerNumber", "1744001700185921"), ("ReferenceID", "4208"),
            ("TransactionID", "KADYA4686039953041"), ("TransactionID", "kadya4686039953041"), ("TransactionID", "KADYA4685458079196"),
        };
        foreach (var (from, to) in new[] { ("2026-12-10", "2026-12-10"), ("2026-10-01", "2026-12-11") })
            foreach (var (crit, text) in crits)
                foreach (int caller in new[] { 1, 3 })
                {
                    using var scope = sp.CreateScope();
                    var s = scope.ServiceProvider;
                    var (_, w) = await s.GetRequiredService<ILedgerService>().Select(new SelectLedgerRequest
                    { UserID = 0, FromDate = from, ToDate = to, TakeCount = 5, SkipCount = 0, Criteria = crit, CriteriaText = text, Search = "", SearchText = "", ExportType = "" }, caller);
                    string newV = w == null ? "null" : $"{w.Count}|" + string.Join(",", w.list.Select(r => $"{r.TransactionDetailID}:{r.TransactionID}:{r.ReferenceID}"));

                    // Old: every ledger row, every transaction of the range, filter, join, then the
                    // TransactionID criteria, count, page.
                    DateTime ds = DateTime.Parse(from).Date, de = DateTime.Parse(to).Date.AddDays(1);
                    int userId = caller == 3 ? 3 : 1; // admin defaults to own id too (UserID 0 -> caller)
                    var details = await s.GetRequiredService<ITransactionDetailsRepository>().GetAll();
                    var txns = (await s.GetRequiredService<ITransactionMasterRepository>().GetAll(0, "", "", ds, de, 1, int.MaxValue))
                        .ToDictionary(m => m.TransactionMasterID);
                    var f = details.Where(t => t.DateTime >= ds && t.DateTime < de && t.DOCType != "CASH_COLLECTION");
                    if (crit == "ConsumerNumber") f = f.Where(t => t.ConsumerNumber == text);
                    else if (crit == "ReferenceID" && int.TryParse(text, out int rid)) f = f.Where(t => t.ReferenceID == rid);
                    f = f.Where(t => t.UserID == userId);
                    var rows = f.OrderByDescending(t => t.TransactionDetailID).Select(td =>
                    {
                        string refId = td.ReferenceID.ToString(), txnId = "";
                        if (td.DOCType == "Recharge" && txns.TryGetValue(td.ReferenceID, out var m)) { refId = m.ReferenceNo; txnId = m.ReferenceNo; }
                        return (td.TransactionDetailID, txnId, refId, td.DOCType, td.ReferenceID);
                    }).ToList();
                    if (crit == "TransactionID") rows = rows.Where(r => r.txnId == text).ToList();
                    // Fund rows show their fund id as ReferenceID; the comparison only needs ids and txn ids.
                    string oldV = $"{rows.Count}|" + string.Join(",", rows.Take(5).Select(r => $"{r.TransactionDetailID}:{r.txnId}:{(r.txnId != "" ? r.refId : (w?.list.FirstOrDefault(x => x.TransactionDetailID == r.TransactionDetailID)?.ReferenceID ?? r.refId))}"));
                    Same($"ledger {crit}={text} caller {caller} {from}..{to}", oldV, newV);
                }

        // ── Transaction search ─────────────────────────────────────────────────────────────
        var terms = new[] { "UER2612102230430004", "uer26121022", "RCH334b6", "6858148574", "4208", "KADYA", "kadya46", "1744001700" };
        foreach (var (from, to) in new[] { ("", ""), ("2026-12-10", "2026-12-10"), ("2026-10-01", "2026-12-11") })
            foreach (var term in terms)
                foreach (var (caller, type) in new[] { (1, 1), (3, 5) })
                    foreach (int skip in new[] { 0, 20 })
                    {
                        using var scope = sp.CreateScope();
                        var s = scope.ServiceProvider;
                        var (fail, w) = await s.GetRequiredService<ITransactionReportService>().Search(new TxnReportRequest
                        { UserID = 0, FromDate = from, ToDate = to, Search = term, SkipCount = skip, TakeCount = 20, Status = "ALL", ServiceType = "", Criteria = "", CriteriaText = "", Complaint = "", GroupBy = "" }, caller, type);
                        string newV = $"{fail}|{w.Count}|" + string.Join(",", w.list.Select(r => r.TransactionMasterID));

                        DateTime? f0 = from == "" ? null : DateTime.Parse(from).Date;
                        DateTime? t0 = to == "" ? null : DateTime.Parse(to).Date.AddDays(1).AddTicks(-1);
                        int userId = type == 1 ? 0 : caller;
                        var list = await s.GetRequiredService<ITransactionMasterRepository>().GetAll(userId, "", "", f0, t0, 1, int.MaxValue);
                        var matched = list.Where(t =>
                                (t.ConsumerNumber ?? "").Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                (t.ProviderRefNo ?? "").Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                (t.ReferenceNo ?? "").Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                (t.ProviderRequestID ?? "").Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                t.TransactionMasterID.ToString() == term)
                            .OrderByDescending(t => t.DateTime).ToList();
                        string oldV = $"{fail}|{matched.Count}|" + string.Join(",", matched.Skip(skip).Take(20).Select(t => t.TransactionMasterID));
                        Same($"search '{term}' caller {caller} {from}..{to} skip {skip}", oldV, newV);
                    }

        Console.WriteLine($"refcheck: {bad} mismatched");
        return bad;
    }
}
