using FintechApp.Interfaces.Services;
using FintechApp.Requests.Fund;
using FintechApp.Requests.Invoice;
using FintechApp.Requests.Ledger;
using FintechApp.Requests.TransactionReport;
using FintechApp.Requests.UserAccounting;
using Microsoft.Extensions.DependencyInjection;

// The report screens that loaded whole periods (or all time) of transactions / ledger rows.
// Every case calls the public service method exactly as a controller would, so the recorded
// output is what the screen receives.
static class ReportCases
{
    // (caller, caller's user type)
    static readonly (int id, int type)[] Callers = { (1, 1), (10, 2), (4, 3), (2, 4), (3, 5) };

    static readonly (string from, string to)[] Ranges =
    {
        ("2026-10-22", "2026-10-22"),
        ("2026-10-01", "2026-11-30"),
        ("2026-11-09", "2026-12-11"),
        ("2026-09-01", "2026-09-30"),   // nothing in it
        ("", ""),                       // no dates: all time where the screen allows it
    };

    public static async Task Run(Func<string, Func<IServiceProvider, Task<object>>, Task> record)
    {
        TxnReportRequest R(int user, string from, string to, Action<TxnReportRequest>? more = null)
        {
            var r = new TxnReportRequest
            {
                UserID = user, FromDate = from, ToDate = to, Status = "ALL", ServiceType = string.Empty,
                Search = string.Empty, Criteria = string.Empty, CriteriaText = string.Empty, Complaint = string.Empty,
                GroupBy = string.Empty, PageNumber = 1, PageSize = 20, TakeCount = 20,
            };
            more?.Invoke(r);
            return r;
        }

        foreach (var (from, to) in Ranges)
        {
            string tag = $"{(from == "" ? "all" : from)}..{(to == "" ? "all" : to)}";
            foreach (var (caller, type) in Callers)
            {
                string c = $"{caller}";
                await record($"rpt.summary.{c}.{tag}", async s => (object)await s.GetRequiredService<ITransactionReportService>().SelectSummary(R(0, from, to), caller));
                await record($"rpt.monthly.{c}.{tag}", async s => (object)await s.GetRequiredService<ITransactionReportService>().MonthlySummary(R(0, from, to), caller));
                await record($"rpt.userwise.{c}.{tag}", async s => (object)await s.GetRequiredService<ITransactionReportService>().SelectByUserWise(R(0, from, to), caller));
                await record($"rpt.gst.{c}.{tag}", async s => (object)await s.GetRequiredService<ITransactionReportService>().GSTsummary(R(0, from, to), caller));
                await record($"rpt.amount.{c}.{tag}", async s => (object)await s.GetRequiredService<ITransactionReportService>().AmountWiseInsightsSelect(R(0, from, to), caller));
                await record($"rpt.state.{c}.{tag}", async s => (object)await s.GetRequiredService<ITransactionReportService>().StateWiseSummary(R(0, from, to), caller));
                await record($"rpt.manual.{c}.{tag}", async s => (object)await s.GetRequiredService<ITransactionReportService>().ManualSuccessFail(R(0, from, to), caller));
                await record($"rpt.pastsf.{c}.{tag}", async s => (object)await s.GetRequiredService<ITransactionReportService>().SelectPastSuccessFail(R(0, from, to, r => r.Status = "SUCCESS"), caller, type));
                await record($"rpt.pendq.{c}.{tag}", async s => (object)await s.GetRequiredService<ITransactionReportService>().SelectPendingQueues(R(0, from, to), caller, type));
                foreach (var term in new[] { "98", "TXN", "1001", "zz" })
                    await record($"rpt.search.{c}.{term}.{tag}", async s => (object)await s.GetRequiredService<ITransactionReportService>().Search(R(0, from, to, r => { r.Search = term; r.SkipCount = 0; }), caller, type));
                await record($"rpt.search.p2.{c}.{tag}", async s => (object)await s.GetRequiredService<ITransactionReportService>().Search(R(0, from, to, r => { r.Search = "98"; r.SkipCount = 20; }), caller, type));

                await record($"pl.date.{c}.{tag}", async s => (object)await s.GetRequiredService<IReportAnalyticsService>().ProfitLoss(R(0, from, to, r => r.GroupBy = "Date"), caller, type));
                await record($"pl.user.{c}.{tag}", async s => (object)await s.GetRequiredService<IReportAnalyticsService>().ProfitLoss(R(0, from, to, r => r.GroupBy = "User"), caller, type));

                foreach (int wallet in new[] { 0, 1, 2 })
                {
                    await record($"ledger.{c}.w{wallet}.{tag}", async s => (object)await s.GetRequiredService<ILedgerService>().Select(new SelectLedgerRequest
                    { UserID = 0, FromDate = from, ToDate = to, WalletID = wallet, TakeCount = 25, SkipCount = 0, Criteria = "", CriteriaText = "", Search = "", SearchText = "", ExportType = "" }, caller));
                    await record($"ledger.p2.{c}.w{wallet}.{tag}", async s => (object)await s.GetRequiredService<ILedgerService>().Select(new SelectLedgerRequest
                    { UserID = 0, FromDate = from, ToDate = to, WalletID = wallet, TakeCount = 25, SkipCount = 25, Criteria = "", CriteriaText = "", Search = "", SearchText = "", ExportType = "" }, caller));
                    await record($"ledger.xl.{c}.w{wallet}.{tag}", async s => (object)await s.GetRequiredService<ILedgerService>().Select(new SelectLedgerRequest
                    { UserID = 0, FromDate = from, ToDate = to, WalletID = wallet, IsExcelDownload = true, Criteria = "", CriteriaText = "", Search = "", SearchText = "", ExportType = "" }, caller));
                    await record($"ledger.search.{c}.w{wallet}.{tag}", async s => (object)await s.GetRequiredService<ILedgerService>().Select(new SelectLedgerRequest
                    { UserID = 0, FromDate = from, ToDate = to, WalletID = wallet, TakeCount = 25, Criteria = "", CriteriaText = "", Search = "", SearchText = "fund", ExportType = "" }, caller));
                    await record($"recon.{c}.w{wallet}.{tag}", async s => (object)await s.GetRequiredService<ILedgerService>().AdminReconciliation(new AdminLedgerRequest
                    { FromDate = from, ToDate = to, WalletID = wallet, Type = "" }, caller, type));
                    await record($"payout.{c}.w{wallet}.{tag}", async s => (object)await s.GetRequiredService<IFundService>().SelectWalletTransferReport(new FundTransferReportRequest
                    { FromDate = from, ToDate = to, WalletID = wallet, Status = "", Type = "", ReportFor = "", PayMode = "", Search = "", ExportType = "", SortColumnName = "", SortDirection = "", CriteriaText = "", TakeCount = 50 }, caller));
                }
            }
            // Ledger criteria filters (admin).
            foreach (var (crit, text) in new[] { ("ConsumerNumber", "9876543210"), ("ReferenceID", "1500"), ("TransactionID", "TXN"), ("TransactionID", "") })
                await record($"ledger.crit.{crit}.{text}.{tag}", async s => (object)await s.GetRequiredService<ILedgerService>().Select(new SelectLedgerRequest
                { UserID = 0, FromDate = from, ToDate = to, TakeCount = 25, Criteria = crit, CriteriaText = text, Search = "", SearchText = "", ExportType = "" }, 1));
        }

        // Single transaction's siblings, several ids and services.
        foreach (int id in new[] { 1, 50, 500, 1500, 2200 })
            foreach (int svc in new[] { 0, 1, 2 })
                await record($"rpt.siblings.{id}.{svc}", async s => (object)await s.GetRequiredService<ITransactionReportService>().SelectByUserWiseByTransactionMasterID(
                    new TxnReportByServiceRequest { TransactionMasterID = id, ServiceID = svc, FromDate = "", ToDate = "" }, 1));

        // User accounting: per wallet, per day.
        foreach (var day in new[] { "2026-10-22", "2026-10-26", "2026-11-09", "2026-12-10" })
            foreach (int wallet in new[] { 1, 2, 3 })
                foreach (int user in new[] { 0, 2, 3, 4 })
                {
                    await record($"ua.userwise.{day}.w{wallet}.u{user}", async s => (object)await s.GetRequiredService<IUserAccountingService>().UserwiseAccounting(new UserwiseAccountingRequest
                    { Date = day, ToDate = day, WalletID = wallet, UserID = user, TakeCount = 50 }, 1));
                    await record($"ua.oldadj.{day}.w{wallet}.u{user}", async s => (object)await s.GetRequiredService<IUserAccountingService>().SelectForFilterByOldAmountAdjustment(new UserAccountingCompRequest
                    { Date = day, WalletID = wallet, UserID = user }, 1));
                    await record($"ua.newadj.{day}.w{wallet}.u{user}", async s => (object)await s.GetRequiredService<IUserAccountingService>().SelectForFilterByNewAmountAdjustment(new UserAccountingCompRequest
                    { Date = day, WalletID = wallet, UserID = user }, 1));
                    await record($"ua.manual.{day}.w{wallet}.u{user}", async s => (object)await s.GetRequiredService<IUserAccountingService>().ManualSuccessFail(new UserAccountingCompRequest
                    { Date = day, WalletID = wallet, UserID = user }, 1));
                }

        // Monthly invoices.
        foreach (var (y, m) in new[] { (2026, 10), (2026, 11) })
            foreach (int user in new[] { 2, 3, 4, 5, 6, 10 })
                foreach (var t in new[] { "ServiceWiseSale", "OperatorWiseSale" })
                    await record($"invoice.{t}.{y}-{m}.u{user}", async s => (object)await s.GetRequiredService<IInvoiceService>().SelectByType(new SelectByTypeRequest
                    { Type = t, UserID = user, Year = y, Month = m }));
    }
}
