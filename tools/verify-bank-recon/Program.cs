using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Services;
using FintechApp.Requests.Phase5;
using FintechApp.Responses.Phase5;
using FintechApp.Services;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

// Drives the REAL bank reconciliation engine against a restored copy of a real database and checks
// the figures it reports against the tables themselves: the closing summary's arithmetic, that a
// saved pairing survives a period that cuts its book entry off, that a second commit changes
// nothing, and the refusals and notes on a hand-made pairing.
//
// It WRITES pairings, so it refuses anything but a throwaway copy:
//
//   dotnet run --project tools/verify-bank-recon -- FinoTest_BankRecon

string db = args.FirstOrDefault() ?? string.Empty;
if (!db.StartsWith("FinoTest", StringComparison.OrdinalIgnoreCase))
{
    Console.WriteLine("Refusing to run: pass a throwaway database whose name starts with FinoTest.");
    return 2;
}

var services = new ServiceCollection();
services.AddMemoryCache();
services.AddDbContext<ApplicationDbContext>(o => o.UseSqlServer(
    @$"Server=localhost\SQLEXPRESS;Database={db};Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=true"));
services.AddScoped<IBankReconService, BankReconService>();
var provider = services.BuildServiceProvider();

int pass = 0, fail = 0;
void Check(string what, decimal actual, decimal expected)
{
    bool ok = actual == expected;
    if (ok) pass++; else fail++;
    Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {what,-66} {actual,14:0.00}   expected {expected,14:0.00}");
}
void CheckTrue(string what, bool ok)
{
    if (ok) pass++; else fail++;
    Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {what}");
}
void Section(string t)
{
    Console.WriteLine();
    Console.WriteLine($"-- {t} " + new string('-', Math.Max(0, 84 - t.Length)));
}
bool IsOk(string r) => string.Equals(r, StatusType.Ok, StringComparison.OrdinalIgnoreCase);

async Task<T> With<T>(Func<IBankReconService, ApplicationDbContext, Task<T>> work)
{
    using var scope = provider.CreateScope();
    return await work(scope.ServiceProvider.GetRequiredService<IBankReconService>(),
                      scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
}

Console.WriteLine($"verify-bank-recon - {db}");
Console.WriteLine(new string('=', 100));

// The account and period under test: the newest active statement in the copy.
var import = await With(async (_, ctx) => await ctx.BankStatementImports.AsNoTracking()
    .Where(i => !i.IsDeleted && i.Status == BankStatementStatus.Active)
    .OrderByDescending(i => i.BankStatementImportID).FirstOrDefaultAsync());
if (import == null) { Console.WriteLine("No active statement in this copy - nothing to verify."); return 2; }

int accountId = import.BankAccountID;
DateTime pFrom = import.PeriodFrom, pTo = import.PeriodTo;
Console.WriteLine($"account {accountId}, {pFrom:dd MMM yyyy} to {pTo:dd MMM yyyy}, {import.LineCount} line(s)");

BankReconRequest Req(DateTime f, DateTime t) => new() { BankAccountID = accountId, PeriodFrom = f, PeriodTo = t, CreatedByUserID = 1 };
void Print(BankReconResult r)
{
    foreach (var s in r.Summary) Console.WriteLine($"        {s.Bucket,-16} {s.Count,4}   bank {s.BankAmount,14:0.00}   books {s.LedgerAmount,14:0.00}");
    var st = r.Statement;
    Console.WriteLine($"        settled {st.SettledCount}, pending {st.PendingCount}; opening {st.OpeningBalance:0.00}, closing {st.ClosingBalance:0.00}, ties {st.BalanceTies}");
    foreach (var g in r.Rows.Where(x => x.Method.Length > 0).GroupBy(x => x.Method)) Console.WriteLine($"        by {g.Key,-18} {g.Count(),4}");
}

// -- 1. The preview against the tables ---------------------------------------------------------
Section("Preview: the figures against the tables");
var before = await With((svc, _) => svc.Reconcile(Req(pFrom, pTo), commit: false));
CheckTrue("preview ran", before.Result != null && before.Failure.Length == 0);
var p = before.Result;
Print(p);

var truth = await With(async (_, ctx) =>
{
    var lines = await ctx.BankStatementLines.AsNoTracking()
        .Where(l => !l.IsDeleted && l.BankStatementImportID == import.BankStatementImportID && l.TxnDate >= pFrom && l.TxnDate <= pTo).ToListAsync();
    var ledger = await (from vl in ctx.AcctVoucherLines.AsNoTracking()
                        join v in ctx.AcctVouchers.AsNoTracking() on vl.AcctVoucherID equals v.AcctVoucherID
                        where !vl.IsDeleted && !v.IsDeleted && vl.AccountCode == p.LedgerAccountCode
                           && v.VoucherDate >= pFrom && v.VoucherDate <= pTo
                        select new { vl.Debit, vl.Credit }).ToListAsync();
    return (Lines: lines.Count, Credit: lines.Sum(l => l.Credit), Debit: lines.Sum(l => l.Debit),
            Books: ledger.Sum(x => x.Debit - x.Credit), BooksCount: ledger.Count);
});

Check("every statement line appears", p.Rows.Count(r => r.BankStatementLineID.HasValue), truth.Lines);
Check("no statement line appears twice", p.Rows.Where(r => r.BankStatementLineID.HasValue).Select(r => r.BankStatementLineID).Distinct().Count(), truth.Lines);
Check("no book entry appears twice", p.Rows.Where(r => r.AcctVoucherLineID.HasValue).GroupBy(r => r.AcctVoucherLineID).Count(g => g.Count() > 1), 0);
Check("statement credits", p.Statement.TotalCredit, truth.Credit);
Check("statement debits", p.Statement.TotalDebit, truth.Debit);
Check("statement credits (sum of rows)", p.Rows.Sum(r => r.BankCredit), truth.Credit);
Check("statement debits (sum of rows)", p.Rows.Sum(r => r.BankDebit), truth.Debit);
Check("books net movement for the period", p.Statement.BooksNetMovement, truth.Books);
Check("closing summary leaves nothing unexplained", p.Statement.Unexplained, 0m);
CheckTrue("opening + credits - debits lands on the closing balance", p.Statement.BalanceTies);
if (import.ClosingBalance.HasValue) Check("closing balance is the upload's own", p.Statement.ClosingBalance ?? 0m, import.ClosingBalance.Value);
Check("settled + pending = every row", p.Statement.SettledCount + p.Statement.PendingCount, p.Rows.Count);
CheckTrue("a matched pair always moves money the same way",
    p.Rows.Where(r => r.Bucket == BankReconBucket.Matched).All(r => (r.BankCredit > 0) == (r.LedgerDebit > 0)));
CheckTrue("a matched pair agrees to the paisa",
    p.Rows.Where(r => r.Bucket == BankReconBucket.Matched).All(r => Math.Abs((r.BankCredit - r.BankDebit) - (r.LedgerDebit - r.LedgerCredit)) <= 0.05m));
CheckTrue("no note names a record by its internal id",
    p.Rows.All(r => !System.Text.RegularExpressions.Regex.IsMatch($"{r.ResolutionNote} {r.VoucherNo} {r.Narration}", @"#\d+|\b(FR|PP)-\d+")));

// -- 2. Commit, and commit again ---------------------------------------------------------------
Section("Commit is stable");
int savedBefore = await With((_, ctx) => ctx.BankReconMatches.CountAsync(m => !m.IsDeleted));
var c1 = await With((svc, _) => svc.Reconcile(Req(pFrom, pTo), commit: true));
int savedAfter1 = await With((_, ctx) => ctx.BankReconMatches.CountAsync(m => !m.IsDeleted));
var c2 = await With((svc, _) => svc.Reconcile(Req(pFrom, pTo), commit: true));
int savedAfter2 = await With((_, ctx) => ctx.BankReconMatches.CountAsync(m => !m.IsDeleted));
int paired = c1.Result.Rows.Count(r => r.BankStatementLineID.HasValue && r.AcctVoucherLineID.HasValue);
Console.WriteLine($"        pairings saved: {savedBefore} before, {savedAfter1} after the first commit, {savedAfter2} after the second");
Check("every pair on screen is saved", savedAfter1, paired);
Check("a second commit adds nothing", savedAfter2, savedAfter1);
CheckTrue("after a commit every pair reads as saved", c2.Result.Rows.Where(r => r.AcctVoucherLineID.HasValue && r.BankStatementLineID.HasValue).All(r => r.IsSaved));
Check("no statement line holds two live pairings",
    await With((_, ctx) => ctx.BankReconMatches.Where(m => !m.IsDeleted).GroupBy(m => m.BankStatementLineID).CountAsync(g => g.Count() > 1)), 0);
Check("no book entry holds two live pairings",
    await With((_, ctx) => ctx.BankReconMatches.Where(m => !m.IsDeleted).GroupBy(m => m.AcctVoucherLineID).CountAsync(g => g.Count() > 1)), 0);
Check("lines stamped Matched = pairs within tolerance",
    await With((_, ctx) => ctx.BankStatementLines.CountAsync(l => !l.IsDeleted && l.BankStatementImportID == import.BankStatementImportID && l.MatchStatus == "Matched")),
    c2.Result.Rows.Count(r => r.Bucket == BankReconBucket.Matched));

// -- 3. A period that cuts a pair's book entry off ---------------------------------------------
Section("A saved pairing survives a period that stops before its book entry");
var cross = c2.Result.Rows.FirstOrDefault(r => r.Bucket == BankReconBucket.Matched && r.VoucherDate.HasValue && r.BankDate.HasValue && r.VoucherDate.Value.Date != r.BankDate.Value.Date);
if (cross == null) Console.WriteLine("        (no pair with differing dates in this copy - skipped)");
else
{
    // A one-day period on the bank line's own date: its book entry is then outside it.
    DateTime day = cross.BankDate.Value.Date;
    var narrow = await With((svc, _) => svc.Reconcile(Req(day, day), commit: true));
    var row = narrow.Result.Rows.FirstOrDefault(r => r.BankStatementLineID == cross.BankStatementLineID);
    CheckTrue($"line of {cross.BankDate:dd MMM} still paired with its entry of {cross.VoucherDate:dd MMM}",
        row != null && row.AcctVoucherLineID == cross.AcctVoucherLineID && row.Bucket == BankReconBucket.Matched);
    Check("that one-day period leaves nothing unexplained", narrow.Result.Statement.Unexplained, 0m);
    Check("and committing it removed no pairing", await With((_, ctx) => ctx.BankReconMatches.CountAsync(m => !m.IsDeleted)), savedAfter2);

    // The day of the book entry: the entry is spoken for, so it is not reported as missing.
    DateTime vday = cross.VoucherDate.Value.Date;
    var other = await With((svc, _) => svc.Reconcile(Req(vday, vday), commit: false));
    CheckTrue("its book entry is not offered again on the entry's own day",
        other.Result.Rows.All(r => r.AcctVoucherLineID != cross.AcctVoucherLineID || r.BankStatementLineID.HasValue));
    Check("and that day leaves nothing unexplained", other.Result.Statement.Unexplained, 0m);
}
var mid = await With((svc, _) => svc.Reconcile(Req(pFrom.AddDays(9), pFrom.AddDays(15)), commit: false));
Check("a mid-month week leaves nothing unexplained", mid.Result.Statement.Unexplained, 0m);
CheckTrue("a mid-month week's balance ties", mid.Result.Statement.BalanceTies);

// -- 4. By hand: refusals, the note, unmatch ---------------------------------------------------
Section("Manual pairing");
var now = (await With((svc, _) => svc.Reconcile(Req(pFrom, pTo), commit: false))).Result;
var openBankOut = now.Rows.Where(r => r.Bucket == BankReconBucket.MissingInBooks && r.BankDebit > 0).OrderByDescending(r => r.BankDebit).FirstOrDefault();
var openBankIn = now.Rows.FirstOrDefault(r => r.Bucket == BankReconBucket.MissingInBooks && r.BankCredit > 0);
var matched = now.Rows.First(r => r.Bucket == BankReconBucket.Matched && r.LedgerCredit > 0);

string r1 = await With((svc, _) => svc.ManualMatch(new BankManualMatchRequest { BankStatementLineID = openBankOut.BankStatementLineID.Value, AcctVoucherLineID = matched.AcctVoucherLineID.Value, CreatedByUserID = 1 }));
CheckTrue($"a book entry already matched is refused  ->  \"{r1}\"", !IsOk(r1));

await With((svc, _) => svc.Unmatch(new BankUnmatchRequest { BankStatementLineID = matched.BankStatementLineID.Value, Note = "verify: freeing an entry", CreatedByUserID = 1 }));
if (openBankIn != null)
{
    string r2 = await With((svc, _) => svc.ManualMatch(new BankManualMatchRequest { BankStatementLineID = openBankIn.BankStatementLineID.Value, AcctVoucherLineID = matched.AcctVoucherLineID.Value, CreatedByUserID = 1 }));
    CheckTrue($"money in against a payment is refused  ->  \"{r2}\"", !IsOk(r2));
}

int otherLine = await With((_, ctx) => ctx.AcctVoucherLines.AsNoTracking().Where(l => !l.IsDeleted && l.AccountCode != now.LedgerAccountCode && l.Credit > 0).Select(l => l.AcctVoucherLineID).FirstOrDefaultAsync());
if (otherLine > 0)
{
    string r3 = await With((svc, _) => svc.ManualMatch(new BankManualMatchRequest { BankStatementLineID = openBankOut.BankStatementLineID.Value, AcctVoucherLineID = otherLine, CreatedByUserID = 1 }));
    CheckTrue($"an entry on another ledger account is refused  ->  \"{r3}\"", !IsOk(r3));
}

var unmatchNote = await With((_, ctx) => ctx.BankReconMatches.AsNoTracking().Where(m => m.BankStatementLineID == matched.BankStatementLineID && m.IsDeleted).OrderByDescending(m => m.BankReconMatchID).Select(m => m.Note).FirstOrDefaultAsync());
CheckTrue("the reason for an unmatch is kept on the broken pairing", (unmatchNote ?? "").Contains("verify: freeing an entry"));

var opened = (await With((svc, _) => svc.Reconcile(Req(pFrom, pTo), commit: false))).Result;
Check("unmatched: the summary still ties out", opened.Statement.Unexplained, 0m);
CheckTrue("a line a person unmatched is not paired again by the engine",
    opened.Rows.First(r => r.BankStatementLineID == matched.BankStatementLineID).AcctVoucherLineID == null);

string r4 = await With((svc, _) => svc.ManualMatch(new BankManualMatchRequest { BankStatementLineID = matched.BankStatementLineID.Value, AcctVoucherLineID = matched.AcctVoucherLineID.Value, Note = "verify: same payment, confirmed on the bank portal", CreatedByUserID = 1 }));
CheckTrue("pairing it back by hand succeeds", IsOk(r4));
var after = (await With((svc, _) => svc.Reconcile(Req(pFrom, pTo), commit: false))).Result;
var again = after.Rows.First(r => r.BankStatementLineID == matched.BankStatementLineID);
CheckTrue("the register shows it matched by hand", again.Bucket == BankReconBucket.Matched && again.Method == BankMatchMethod.Manual && again.IsSaved);
CheckTrue("with the note and who made it", again.Note.Contains("confirmed on the bank portal") && again.MatchedBy.Length > 0);
Check("and the summary still ties out", after.Statement.Unexplained, 0m);

Console.WriteLine();
Console.WriteLine(new string('=', 100));
Console.WriteLine($"{pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;
