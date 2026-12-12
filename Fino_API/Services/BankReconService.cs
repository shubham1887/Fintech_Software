using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Helpers;
using FintechApp.Interfaces.Services;
using FintechApp.Requests.Phase5;
using FintechApp.Responses.Phase5;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;

namespace FintechApp.Services
{
    /// <inheritdoc cref="IBankReconService" />
    public class BankReconService : IBankReconService
    {
        private readonly ApplicationDbContext _context;
        private readonly Logger _logger = new();

        public BankReconService(ApplicationDbContext context) => _context = context;

        /// <summary>One side of the comparison, reduced to what matching actually needs. Both the
        /// statement and the ledger are projected into this so the two passes below read the same
        /// for either side.</summary>
        private sealed class Movement
        {
            public int Id;                 // BankStatementLineID or AcctVoucherLineID
            public DateTime Date;
            /// <summary>The statement's own reference, normalised. Empty on the ledger side.</summary>
            public string RefKey = string.Empty;
            /// <summary>The identifier-shaped tokens found in a voucher narration. Empty on the
            /// bank side, which has a reference column of its own.</summary>
            public List<string> RefTokens = new();
            /// <summary>Signed, and + is ALWAYS money arriving. This is the single convention that
            /// keeps a receipt from pairing with a payment of the same size.</summary>
            public decimal Signed;
            public string Text = string.Empty;
            public int VoucherId;
            public string VoucherNo = string.Empty;
            public decimal Debit, Credit;
            /// <summary>What the line IS, who it is about, and whether it looks like the same money
            /// twice. Carried through so the register reads as "a purchase from JaiJui" rather than
            /// as an unexplained debit - matching says it happened, this says what it was.</summary>
            public string Category = string.Empty;
            public string Counterparty = string.Empty;
            public string DuplicateReason = string.Empty;
            public string UserNote = string.Empty;
            /// <summary>A person unmatched this statement line, so the engine no longer pairs it.</summary>
            public bool HandsOff;
        }

        /// <summary>Prefix of the note left on a pairing the engine removed itself, as against one
        /// a person broke. Only the second kind takes a line out of automatic matching.</summary>
        private const string AutoRemovedNote = "Removed automatically";

        public async Task<(BankReconResult? Result, string Failure)> Reconcile(BankReconRequest request, bool commit)
        {
            if (request.BankAccountID <= 0) return (null, "A bank account is required.");
            if (request.PeriodFrom == default || request.PeriodTo == default)
                return (null, "A period is required.");
            if (request.PeriodTo.Date < request.PeriodFrom.Date)
                return (null, "The period ends before it starts.");

            var account = await _context.BankAccounts.AsNoTracking()
                .FirstOrDefaultAsync(a => a.BankAccountID == request.BankAccountID && !a.IsDeleted);
            if (account == null) return (null, "That bank account does not exist.");

            decimal tol = request.Tolerance > 0 ? request.Tolerance : BankReconTolerance.AmountRupees;
            int window = request.DateWindowDays > 0 ? request.DateWindowDays : BankReconTolerance.DateWindowDays;
            DateTime periodFrom = request.PeriodFrom.Date, periodTo = request.PeriodTo.Date;
            // The books are read a few days either side of the period: a payment made on the 31st
            // clears the bank on the 2nd, and a period that stops dead at its own edges shows both
            // halves of that one movement as unmatched.
            DateTime ledgerFrom = periodFrom.AddDays(-window), ledgerTo = periodTo.AddDays(window);

            var result = new BankReconResult
            {
                BankAccountID = account.BankAccountID,
                BankAccountName = account.AccountName,
                LedgerAccountCode = account.LedgerAccountCode,
                PeriodFrom = periodFrom,
                PeriodTo = periodTo,
                Tolerance = tol,
                DateWindowDays = window,
                Committed = commit,
            };

            // ── The bank's side ───────────────────────────────────────────────────────────
            // Tracked only when this run is going to write, so a preview costs no change tracking.
            var lineSet = commit ? _context.BankStatementLines : _context.BankStatementLines.AsNoTracking();
            var bankLines = await lineSet
                .Where(l => !l.IsDeleted && l.BankAccountID == account.BankAccountID
                         && l.TxnDate >= periodFrom && l.TxnDate <= periodTo)
                .Join(_context.BankStatementImports.Where(i => !i.IsDeleted && i.Status == BankStatementStatus.Active),
                      l => l.BankStatementImportID, i => i.BankStatementImportID, (l, i) => l)
                .ToListAsync();

            result.NoStatementImported = bankLines.Count == 0;

            // ── The ledger's side: every posted voucher line on this account's ledger code ──
            var ledgerRows = await (
                from vl in _context.AcctVoucherLines.AsNoTracking()
                join v in _context.AcctVouchers.AsNoTracking() on vl.AcctVoucherID equals v.AcctVoucherID
                where !vl.IsDeleted && !v.IsDeleted
                   && vl.AccountCode == account.LedgerAccountCode
                   && v.VoucherDate >= ledgerFrom && v.VoucherDate <= ledgerTo
                select new LedgerRow
                {
                    AcctVoucherLineID = vl.AcctVoucherLineID, AcctVoucherID = vl.AcctVoucherID,
                    VoucherNo = v.VoucherNo, VoucherDate = v.VoucherDate,
                    Debit = vl.Debit, Credit = vl.Credit,
                    Narration = string.IsNullOrEmpty(vl.Narration) ? v.Narration : vl.Narration,
                }).ToListAsync();

            // Every live pairing that touches this ledger account around the period: the ones on
            // this period's statement lines (kept, so a re-run is stable) and the ones that belong
            // to another period or to another bank account posting to the same ledger code (whose
            // book entries are spoken for and must not be offered a second time).
            var pairings = await (
                from m in _context.BankReconMatches.AsNoTracking()
                join l in _context.BankStatementLines.AsNoTracking() on m.BankStatementLineID equals l.BankStatementLineID
                join i in _context.BankStatementImports.AsNoTracking() on l.BankStatementImportID equals i.BankStatementImportID
                where !m.IsDeleted && !l.IsDeleted && !i.IsDeleted && i.Status == BankStatementStatus.Active
                   && (m.BankAccountID == account.BankAccountID
                       || _context.BankAccounts.Any(a => a.BankAccountID == m.BankAccountID
                                                      && a.LedgerAccountCode == account.LedgerAccountCode))
                select m).ToListAsync();

            var bankIdSet = bankLines.Select(l => l.BankStatementLineID).ToHashSet();
            var existing = pairings.Where(m => bankIdSet.Contains(m.BankStatementLineID)).ToList();
            var existingByBankId = existing
                .GroupBy(m => m.BankStatementLineID)
                .ToDictionary(g => g.Key, g => g.OrderBy(m => m.BankReconMatchID).First());
            var takenElsewhere = pairings.Where(m => !bankIdSet.Contains(m.BankStatementLineID))
                                         .Select(m => m.AcctVoucherLineID).ToHashSet();

            // A saved pairing keeps its book entry however far outside the period it is dated.
            // Without this the bank line dropped back to "unmatched" on screen while the pairing
            // still sat in the table, and the next commit paired it with something else.
            var loadedLedgerIds = ledgerRows.Select(r => r.AcctVoucherLineID).ToHashSet();
            var farIds = existing.Select(m => m.AcctVoucherLineID).Where(id => !loadedLedgerIds.Contains(id)).Distinct().ToList();
            if (farIds.Count > 0)
            {
                ledgerRows.AddRange(await (
                    from vl in _context.AcctVoucherLines.AsNoTracking()
                    join v in _context.AcctVouchers.AsNoTracking() on vl.AcctVoucherID equals v.AcctVoucherID
                    where farIds.Contains(vl.AcctVoucherLineID) && !vl.IsDeleted && !v.IsDeleted
                    select new LedgerRow
                    {
                        AcctVoucherLineID = vl.AcctVoucherLineID, AcctVoucherID = vl.AcctVoucherID,
                        VoucherNo = v.VoucherNo, VoucherDate = v.VoucherDate,
                        Debit = vl.Debit, Credit = vl.Credit,
                        Narration = string.IsNullOrEmpty(vl.Narration) ? v.Narration : vl.Narration,
                    }).ToListAsync());
            }

            var bank = bankLines.Select(l => new Movement
            {
                Id = l.BankStatementLineID,
                Date = l.TxnDate,
                RefKey = l.ReferenceKey ?? string.Empty,
                // Credit on a statement is money IN.
                Signed = Math.Round(l.Credit - l.Debit, 2),
                Text = l.Description,
                Category = l.Category ?? string.Empty,
                Counterparty = l.CounterpartyName ?? string.Empty,
                DuplicateReason = l.DuplicateReason ?? string.Empty,
                UserNote = l.UserNote ?? string.Empty,
                Debit = l.Debit,
                Credit = l.Credit,
            }).OrderBy(m => m.Date).ThenBy(m => m.Id).ToList();

            var ledger = ledgerRows.Select(r => new Movement
            {
                Id = r.AcctVoucherLineID,
                Date = r.VoucherDate.Date,
                // A DEBIT to Bank is money IN — the mirror of the statement's credit.
                Signed = Math.Round(r.Debit - r.Credit, 2),
                // Not the whole narration normalised — the identifier-shaped tokens INSIDE it. A
                // narration reads "UPI vendor payment UTR 778899001122" while the bank's reference
                // column holds the bare number, so comparing the two as whole strings never matches.
                RefTokens = BankStatementImportService.ReferenceTokens(r.Narration).ToList(),
                Text = r.Narration ?? string.Empty,
                VoucherId = r.AcctVoucherID,
                VoucherNo = r.VoucherNo,
                Debit = r.Debit,
                Credit = r.Credit,
            }).OrderBy(m => m.Date).ThenBy(m => m.Id).ToList();

            var bankById = bank.ToDictionary(m => m.Id);
            var ledgerById = ledger.ToDictionary(m => m.Id);

            var pairs = new List<(Movement Bank, Movement Ledger, string Method)>();
            var usedBank = new HashSet<int>();
            var usedLedger = new HashSet<int>(takenElsewhere);
            // Saved pairings whose book entry has since been deleted or reversed. They are dropped
            // from the result, and removed for good when this run commits.
            var stale = new List<BankReconMatch>();

            // Rows paired on a previous committed run stay paired, so a re-run is stable.
            foreach (var m in existingByBankId.Values)
            {
                if (!bankById.TryGetValue(m.BankStatementLineID, out var b)) continue;
                if (!ledgerById.TryGetValue(m.AcctVoucherLineID, out var l) || usedLedger.Contains(l.Id))
                {
                    stale.Add(m);
                    continue;
                }
                pairs.Add((b, l, m.Method));
                usedBank.Add(b.Id);
                usedLedger.Add(l.Id);
            }

            // A statement line somebody unmatched by hand is left to people from then on. Without
            // this the engine paired the very same two lines again on the next load — it found
            // them the first time for a reason — and an unmatch lasted until the page refreshed.
            var handsOff = (await (
                from m in _context.BankReconMatches.AsNoTracking()
                join l in _context.BankStatementLines.AsNoTracking() on m.BankStatementLineID equals l.BankStatementLineID
                where m.IsDeleted && !l.IsDeleted && l.BankAccountID == account.BankAccountID
                   && l.TxnDate >= periodFrom && l.TxnDate <= periodTo
                   && !m.Note.StartsWith(AutoRemovedNote)
                select m.BankStatementLineID).ToListAsync()).ToHashSet();
            foreach (var b in bank) b.HandsOff = handsOff.Contains(b.Id);

            bool Free(Movement l) => !usedLedger.Contains(l.Id);
            void Pair(Movement b, Movement l, string method)
            {
                pairs.Add((b, l, method));
                usedBank.Add(b.Id);
                usedLedger.Add(l.Id);
            }

            // ── Pass 1: the bank's reference, found on the voucher ────────────────────────
            // The only pairing safe without a human looking at it. The ledger side's "reference" is
            // whatever digits its narration carries, so a narration that quotes the UTR matches.
            // Same direction only: a reference shared by a payment and its own reversal is two
            // movements, not one.
            var ledgerByRef = new Dictionary<string, List<Movement>>(StringComparer.Ordinal);
            foreach (var l in ledger.Where(Free))
            {
                foreach (string token in l.RefTokens)
                {
                    if (!ledgerByRef.TryGetValue(token, out var list)) ledgerByRef[token] = list = new();
                    list.Add(l);
                }
            }

            foreach (var b in bank)
            {
                if (usedBank.Contains(b.Id) || b.HandsOff || b.RefKey.Length < 6) continue;
                if (!ledgerByRef.TryGetValue(b.RefKey, out var candidates)) continue;

                var pick = candidates
                    .Where(c => Free(c) && Math.Sign(c.Signed) == Math.Sign(b.Signed))
                    .OrderBy(c => Math.Abs(c.Signed - b.Signed))
                    .ThenBy(c => Math.Abs((c.Date - b.Date).TotalDays))
                    .FirstOrDefault();
                if (pick != null) Pair(b, pick, BankMatchMethod.Reference);
            }

            // ── Pass 2: same signed amount on the SAME day ────────────────────────────────
            // Three ₹60,000 payments to a provider on one day, three ₹60,000 debits on the
            // statement: nothing tells them apart, and nothing needs to — whichever way they are
            // paired the day reconciles to the same figures. Leaving them for a person to pair by
            // hand (which is what happened: most of the saved pairings were exactly this) is work
            // with no decision in it. Only as many as BOTH sides have are paired; a fourth debit
            // with no fourth voucher stays open.
            var ledgerByDayAmount = ledger.Where(Free)
                .GroupBy(l => (l.Date, l.Signed))
                .ToDictionary(g => g.Key, g => new Queue<Movement>(g));
            foreach (var b in bank)
            {
                if (usedBank.Contains(b.Id) || b.HandsOff || b.Signed == 0m) continue;
                if (!ledgerByDayAmount.TryGetValue((b.Date.Date, b.Signed), out var queue)) continue;
                while (queue.Count > 0 && !Free(queue.Peek())) queue.Dequeue();
                if (queue.Count > 0) Pair(b, queue.Dequeue(), BankMatchMethod.AmountAndDate);
            }

            // ── Pass 3: same signed amount, dates within the window, and UNAMBIGUOUS ──────
            // Only when exactly one unmatched movement of that amount is left on each side. Two
            // ₹5,000 payments a day apart are indistinguishable without a reference, and pairing
            // them arbitrarily could put a payment against the wrong day's voucher.
            var ledgerByAmount = ledger.Where(Free)
                                       .GroupBy(l => l.Signed)
                                       .ToDictionary(g => g.Key, g => g.ToList());

            foreach (var b in bank.Where(x => !usedBank.Contains(x.Id) && !x.HandsOff))
            {
                if (b.Signed == 0m || !ledgerByAmount.TryGetValue(b.Signed, out var candidates)) continue;

                var inWindow = candidates
                    .Where(c => Free(c) && Math.Abs((c.Date - b.Date).TotalDays) <= window)
                    .ToList();
                if (inWindow.Count != 1) continue;

                // And the other way round: this ledger line must not also fit another bank line.
                var ledgerPick = inWindow[0];
                int competing = bank.Count(x => !usedBank.Contains(x.Id) && !x.HandsOff && x.Id != b.Id
                                             && x.Signed == b.Signed
                                             && Math.Abs((ledgerPick.Date - x.Date).TotalDays) <= window);
                if (competing > 0) continue;

                Pair(b, ledgerPick, BankMatchMethod.AmountAndDate);
            }

            // ── Build the buckets ─────────────────────────────────────────────────────────
            var matcherNames = await NamesOf(existing.Select(m => m.MatchedByUserID));
            bool InPeriod(DateTime d) => d.Date >= periodFrom && d.Date <= periodTo;
            var rows = new List<BankReconRow>();

            foreach (var (b, l, method) in pairs)
            {
                decimal variance = Math.Round(b.Signed - l.Signed, 2);
                bool within = Math.Abs(variance) <= tol;
                existingByBankId.TryGetValue(b.Id, out var saved);
                bool isSaved = saved != null && saved.AcctVoucherLineID == l.Id;
                rows.Add(new BankReconRow
                {
                    Bucket = within ? BankReconBucket.Matched : BankReconBucket.Mismatch,
                    IsSaved = isSaved,
                    BankStatementLineID = b.Id,
                    BankDate = b.Date,
                    Description = b.Text,
                    ReferenceNo = b.RefKey,
                    Category = b.Category,
                    Counterparty = b.Counterparty,
                    DuplicateReason = b.DuplicateReason,
                    BankDebit = b.Debit,
                    BankCredit = b.Credit,
                    AcctVoucherLineID = l.Id,
                    AcctVoucherID = l.VoucherId,
                    VoucherNo = l.VoucherNo,
                    VoucherDate = l.Date,
                    Narration = l.Text,
                    LedgerDebit = l.Debit,
                    LedgerCredit = l.Credit,
                    Variance = variance,
                    Method = method,
                    DateGapDays = (int)Math.Abs((l.Date - b.Date).TotalDays),
                    Note = isSaved && !string.IsNullOrWhiteSpace(saved!.Note) ? saved.Note : b.UserNote,
                    MatchedBy = isSaved && matcherNames.TryGetValue(saved!.MatchedByUserID, out var who) ? who : string.Empty,
                    MatchedOn = isSaved ? saved!.DateTime : null,
                });
            }

            foreach (var b in bank.Where(x => !usedBank.Contains(x.Id)))
            {
                rows.Add(new BankReconRow
                {
                    Bucket = BankReconBucket.MissingInBooks,
                    BankStatementLineID = b.Id,
                    BankDate = b.Date,
                    Description = b.Text,
                    ReferenceNo = b.RefKey,
                    Category = b.Category,
                    Counterparty = b.Counterparty,
                    DuplicateReason = b.DuplicateReason,
                    BankDebit = b.Debit,
                    BankCredit = b.Credit,
                    Variance = b.Signed,
                    Note = b.UserNote,
                });
            }

            // Only the period's own book entries are reported as missing from the bank. The few
            // days read either side exist to be matched against, not to be listed.
            foreach (var l in ledger.Where(x => Free(x) && InPeriod(x.Date)))
            {
                rows.Add(new BankReconRow
                {
                    Bucket = BankReconBucket.MissingInBank,
                    AcctVoucherLineID = l.Id,
                    AcctVoucherID = l.VoucherId,
                    VoucherNo = l.VoucherNo,
                    VoucherDate = l.Date,
                    Narration = l.Text,
                    LedgerDebit = l.Debit,
                    LedgerCredit = l.Credit,
                    Variance = -l.Signed,
                });
            }

            // The ledger only knows a movement once a voucher is posted, and on an install where
            // the Bank account carries few vouchers every line lands in "in bank, not in books".
            // The operator's OWN records still explain most of them — a retailer's deposit is an
            // approved fund request, a debit to a provider is a Provider Purchase entry — so each
            // unmatched bank line is read against those before it is called unresolved.
            try { await ExplainFromOperations(rows, window); }
            catch (Exception ex) { _logger.Write(ex); }

            result.Rows = rows
                .OrderBy(r => r.BankDate ?? r.VoucherDate ?? DateTime.MinValue)
                .ThenBy(r => r.BankStatementLineID ?? int.MaxValue)
                .ThenBy(r => r.AcctVoucherLineID ?? 0)
                .ToList();

            result.Summary = rows
                .GroupBy(r => r.Bucket)
                .Select(g => new BankReconBucketSummary
                {
                    Bucket = g.Key,
                    Count = g.Count(),
                    BankAmount = Math.Round(g.Sum(x => x.BankCredit - x.BankDebit), 2),
                    LedgerAmount = Math.Round(g.Sum(x => x.LedgerDebit - x.LedgerCredit), 2),
                })
                .OrderBy(s => BucketOrder(s.Bucket)).ToList();

            // ── The closing summary ───────────────────────────────────────────────────────
            var st = result.Statement;
            var chrono = Chronological(bankLines);
            var firstBal = chrono.FirstOrDefault(l => l.RunningBalance.HasValue);
            var lastBal = chrono.LastOrDefault(l => l.RunningBalance.HasValue);
            bool everyLineHasBalance = chrono.Count > 0 && chrono.All(l => l.RunningBalance.HasValue);

            st.TotalCredit = Math.Round(bankLines.Sum(l => l.Credit), 2);
            st.TotalDebit = Math.Round(bankLines.Sum(l => l.Debit), 2);
            st.CreditCount = bankLines.Count(l => l.Credit > 0m);
            st.DebitCount = bankLines.Count(l => l.Debit > 0m);
            st.BankNetMovement = Math.Round(st.TotalCredit - st.TotalDebit, 2);
            if (everyLineHasBalance && firstBal != null && lastBal != null)
            {
                // The balance BEFORE the first line: the bank prints the balance after each one.
                st.OpeningBalance = Math.Round(firstBal.RunningBalance!.Value - (firstBal.Credit - firstBal.Debit), 2);
                st.ClosingBalance = lastBal.RunningBalance;
                st.BalanceTies = Math.Abs(st.OpeningBalance.Value + st.BankNetMovement - st.ClosingBalance!.Value) <= tol;
            }
            else if (lastBal != null)
            {
                st.ClosingBalance = lastBal.RunningBalance;
            }

            var notInBooks = rows.Where(r => r.Bucket == BankReconBucket.MissingInBooks).ToList();
            var notInBank = rows.Where(r => r.Bucket == BankReconBucket.MissingInBank).ToList();
            st.NotInBooksIn = Math.Round(notInBooks.Sum(r => r.BankCredit), 2);
            st.NotInBooksOut = Math.Round(notInBooks.Sum(r => r.BankDebit), 2);
            st.NotInBankIn = Math.Round(notInBank.Sum(r => r.LedgerDebit), 2);
            st.NotInBankOut = Math.Round(notInBank.Sum(r => r.LedgerCredit), 2);
            st.AmountDifferences = Math.Round(pairs.Sum(p => p.Bank.Signed - p.Ledger.Signed), 2);
            // Two things move the books' figure for the period without being a difference: a pair
            // whose book entry is dated just outside it, and a book entry inside it that belongs
            // to another period's statement line (or another bank account on the same ledger).
            st.MatchedOutsidePeriod = Math.Round(
                ledger.Where(l => takenElsewhere.Contains(l.Id) && InPeriod(l.Date)).Sum(l => l.Signed)
                - pairs.Where(p => !InPeriod(p.Ledger.Date)).Sum(p => p.Ledger.Signed), 2);
            st.BooksNetMovementComputed = Math.Round(
                st.BankNetMovement
                - (st.NotInBooksIn - st.NotInBooksOut)
                + (st.NotInBankIn - st.NotInBankOut)
                - st.AmountDifferences
                + st.MatchedOutsidePeriod, 2);
            st.BooksNetMovement = Math.Round(ledger.Where(l => InPeriod(l.Date)).Sum(l => l.Signed), 2);
            st.Unexplained = Math.Round(st.BooksNetMovement - st.BooksNetMovementComputed, 2);

            foreach (var r in rows)
            {
                bool settled = r.Bucket == BankReconBucket.Matched
                            || (r.Bucket == BankReconBucket.MissingInBooks && r.Resolution == "Resolved");
                decimal moneyIn = r.BankStatementLineID.HasValue ? r.BankCredit : r.LedgerDebit;
                decimal moneyOut = r.BankStatementLineID.HasValue ? r.BankDebit : r.LedgerCredit;
                if (settled) { st.SettledCount++; st.SettledIn += moneyIn; st.SettledOut += moneyOut; }
                else { st.PendingCount++; st.PendingIn += moneyIn; st.PendingOut += moneyOut; }
            }

            st.AccountsOnLedger = Math.Max(1, await _context.BankAccounts.AsNoTracking()
                .CountAsync(a => !a.IsDeleted && a.LedgerAccountCode == account.LedgerAccountCode));

            // The bank's closing balance from the statement itself when it carried one; otherwise
            // the movement total, which is all we can honestly claim.
            result.BankClosingBalance = st.ClosingBalance ?? st.BankNetMovement;

            // The ledger's Bank balance to the same date — from the beginning, not just this
            // period, or it is not a balance.
            result.LedgerClosingBalance = await LedgerBalanceTo(account.LedgerAccountCode, periodTo);
            result.Difference = Math.Round(result.BankClosingBalance - result.LedgerClosingBalance, 2);
            result.Explained = Math.Abs(st.Unexplained) <= tol;

            if (commit)
            {
                try
                {
                    await Persist(account, pairs, bankLines, stale, tol, request.CreatedByUserID, existingByBankId);
                }
                catch (Exception ex)
                {
                    _logger.Write(ex);
                    return (null, "The match could not be saved. Nothing was changed.");
                }
            }

            return (result, string.Empty);
        }

        /// <summary>A ledger voucher line as the matcher reads it.</summary>
        private sealed class LedgerRow
        {
            public int AcctVoucherLineID { get; set; }
            public int AcctVoucherID { get; set; }
            public string VoucherNo { get; set; } = string.Empty;
            public DateTime VoucherDate { get; set; }
            public decimal Debit { get; set; }
            public decimal Credit { get; set; }
            public string? Narration { get; set; }
        }

        /// <summary>
        /// Statement lines in the order the money actually moved. Banks disagree about which way
        /// up a statement is printed — HDFC oldest first, several others newest first — and the
        /// opening and closing balance are the first and last line in TIME, not in the file. Each
        /// upload's direction is read from its own first and last row.
        /// </summary>
        private static List<BankStatementLine> Chronological(List<BankStatementLine> lines)
        {
            var newestFirst = lines
                .GroupBy(l => l.BankStatementImportID)
                .ToDictionary(g => g.Key, g =>
                {
                    var byRow = g.OrderBy(l => l.RowNo).ToList();
                    return byRow.Count > 1 && byRow[0].TxnDate > byRow[^1].TxnDate;
                });
            return lines
                .OrderBy(l => l.TxnDate)
                .ThenBy(l => l.BankStatementImportID)
                .ThenBy(l => newestFirst[l.BankStatementImportID] ? -l.RowNo : l.RowNo)
                .ToList();
        }

        /// <summary>User ids to a name a person would recognise.</summary>
        private async Task<Dictionary<int, string>> NamesOf(IEnumerable<int> userIds)
        {
            var ids = userIds.Where(id => id > 0).Distinct().ToList();
            if (ids.Count == 0) return new Dictionary<int, string>();
            var users = await _context.UserMasters.AsNoTracking()
                .Where(u => ids.Contains(u.UserMasterID))
                .Select(u => new { u.UserMasterID, u.PersonName, u.FirmName })
                .ToListAsync();
            return users.ToDictionary(
                u => u.UserMasterID,
                u => !string.IsNullOrWhiteSpace(u.PersonName) ? u.PersonName! : (u.FirmName ?? string.Empty));
        }

        /// <summary>
        /// Resolution for the "in bank, not in books" rows, from the operational tables:
        ///  • a CREDIT pairs with an approved fund request (same UTR, else the one request of that
        ///    amount within the date window) → Resolved, "Fund request from <firm>";
        ///  • a DEBIT pairs with a Provider Purchase entry of that amount within the window (and of
        ///    that provider, when the line names one) → Resolved, "Provider purchase — <provider>";
        ///  • a line a person categorised as an expense / bank charge / transfer / interest /
        ///    settlement / refund is Resolved by that decision;
        ///  • a line marked PURCHASE with no purchase entry stays Pending until the entry is made —
        ///    the entry is what moves the provider stock, so the category alone is not enough;
        ///  • anything else is Pending with what it needs.
        /// Each fund request / purchase explains one line only, so two deposits of ₹5,000 are
        /// never both cleared by one request. Nothing here names a record by its internal id: the
        /// note is read on screen and in the export, by people who know a firm and a date.
        /// </summary>
        private async Task ExplainFromOperations(List<BankReconRow> rows, int window)
        {
            var open = rows.Where(r => r.Bucket == BankReconBucket.MissingInBooks && r.BankStatementLineID.HasValue && r.BankDate.HasValue).ToList();
            if (open.Count == 0) return;

            DateTime winFrom = open.Min(r => r.BankDate!.Value).AddDays(-window);
            DateTime winTo = open.Max(r => r.BankDate!.Value).AddDays(window + 1);

            var requests = await (
                from f in _context.FundTransactions.AsNoTracking()
                join u in _context.UserMasters.AsNoTracking() on f.ReceiverID equals u.UserMasterID into ru
                from u in ru.DefaultIfEmpty()
                where !f.IsDelete && f.SenderID != f.ReceiverID
                   && f.TransactionDOC >= winFrom && f.TransactionDOC < winTo
                   && (f.Status == "SUCCESS" || f.Status == "APPROVED" || f.Status == "COMPLETED")
                   && (f.Through == "REQUEST_TRANSFER" || f.Through == "PG-TRANSFER" || f.Through == "E-COLLECTION")
                select new { f.FundTransactionID, f.Amount, f.UTRNumber, f.TransactionDOC, Firm = u != null ? u.FirmName : string.Empty })
                .ToListAsync();
            var purchases = await (
                from p in _context.ProviderPurchases.AsNoTracking()
                join pm in _context.ProviderMasters.AsNoTracking() on p.ProviderID equals pm.ProviderID into pp
                from pm in pp.DefaultIfEmpty()
                where !p.IsDelete && p.PurchaseDate >= winFrom && p.PurchaseDate < winTo
                select new { p.ProviderPurchaseID, p.Amount, p.PurchaseDate, Provider = pm != null ? pm.ProviderName : string.Empty })
                .ToListAsync();

            var usedRequests = new HashSet<int>();
            var usedPurchases = new HashSet<int>();
            string Key(string? s) => new string((s ?? string.Empty).Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

            foreach (var r in open.OrderBy(r => r.BankDate).ThenBy(r => r.BankStatementLineID))
            {
                DateTime day = r.BankDate!.Value.Date;
                bool inWindow(DateTime d) => Math.Abs((d.Date - day).TotalDays) <= window;
                string cat = (r.Category ?? string.Empty).ToUpperInvariant();

                if (r.BankCredit > 0m)
                {
                    var candidates = requests.Where(q => !usedRequests.Contains(q.FundTransactionID)
                                                         && Math.Abs(q.Amount - r.BankCredit) <= BankReconTolerance.AmountRupees).ToList();
                    var byRef = r.ReferenceNo.Length >= 6 ? candidates.FirstOrDefault(q => Key(q.UTRNumber) == Key(r.ReferenceNo)) : null;
                    var pick = byRef ?? (candidates.Count(q => inWindow(q.TransactionDOC)) == 1 ? candidates.First(q => inWindow(q.TransactionDOC)) : null);
                    if (pick != null)
                    {
                        usedRequests.Add(pick.FundTransactionID);
                        string firm = string.IsNullOrWhiteSpace(pick.Firm) ? "a user" : pick.Firm!.Trim();
                        r.Resolution = "Resolved";
                        r.ResolutionNote = byRef != null
                            ? $"Approved fund request from {firm} with the same UTR"
                            : $"Approved fund request from {firm} for the same amount";
                        r.Method = byRef != null ? "FundRequest" : "FundRequestAmount";
                        r.VoucherNo = "Fund request";
                        r.VoucherDate = pick.TransactionDOC;
                        r.Narration = $"Fund request from {firm}";
                        r.DateGapDays = (int)Math.Abs((pick.TransactionDOC.Date - day).TotalDays);
                        if (string.IsNullOrWhiteSpace(r.Counterparty)) r.Counterparty = string.IsNullOrWhiteSpace(pick.Firm) ? string.Empty : firm;
                        continue;
                    }
                }
                else if (r.BankDebit > 0m && (cat == BankLineCategory.Purchase || cat == BankLineCategory.Uncategorised || cat.Length == 0))
                {
                    var candidates = purchases.Where(p => !usedPurchases.Contains(p.ProviderPurchaseID)
                                                          && Math.Abs(p.Amount - r.BankDebit) <= BankReconTolerance.AmountRupees
                                                          && inWindow(p.PurchaseDate)).ToList();
                    if (cat == BankLineCategory.Purchase && !string.IsNullOrWhiteSpace(r.Counterparty))
                        candidates = candidates.Where(p => string.Equals(p.Provider, r.Counterparty, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (candidates.Count == 1)
                    {
                        var pick = candidates[0];
                        usedPurchases.Add(pick.ProviderPurchaseID);
                        string provider = string.IsNullOrWhiteSpace(pick.Provider) ? "a provider" : pick.Provider!.Trim();
                        r.Resolution = "Resolved";
                        r.ResolutionNote = $"Provider purchase entry for {provider}";
                        r.Method = "ProviderPurchase";
                        r.VoucherNo = "Provider purchase";
                        r.VoucherDate = pick.PurchaseDate;
                        r.Narration = $"Stock purchased from {provider}";
                        r.DateGapDays = (int)Math.Abs((pick.PurchaseDate.Date - day).TotalDays);
                        if (string.IsNullOrWhiteSpace(r.Counterparty)) r.Counterparty = string.IsNullOrWhiteSpace(pick.Provider) ? string.Empty : provider;
                        if (cat != BankLineCategory.Purchase) r.Category = BankLineCategory.Purchase;
                        continue;
                    }
                }

                switch (cat)
                {
                    case BankLineCategory.Purchase:
                        r.Resolution = "Pending";
                        r.ResolutionNote = string.IsNullOrWhiteSpace(r.Counterparty)
                            ? "Provider purchase entry not recorded yet — pick the provider and add it on Provider Purchases"
                            : $"Provider purchase entry for {r.Counterparty} not recorded yet";
                        break;
                    case BankLineCategory.UserFund:
                        r.Resolution = "Pending";
                        r.ResolutionNote = string.IsNullOrWhiteSpace(r.Counterparty)
                            ? "No approved fund request of this amount — approve the request or pick the user"
                            : $"No approved fund request from {r.Counterparty} for this amount";
                        break;
                    case BankLineCategory.Expense:
                    case BankLineCategory.BankCharges:
                    case BankLineCategory.Transfer:
                    case BankLineCategory.Interest:
                    case BankLineCategory.Settlement:
                    case BankLineCategory.Refund:
                        r.Resolution = "Resolved";
                        r.ResolutionNote = $"Categorised as {cat.Replace('_', ' ').ToLowerInvariant()}";
                        break;
                    default:
                        r.Resolution = "Pending";
                        r.ResolutionNote = r.BankDebit > 0m
                            ? "Needs a category — provider purchase, expense, bank charge or transfer"
                            : "Needs a category — user fund, settlement, interest or refund";
                        break;
                }
            }
        }

        /// <summary>Write the pairings, and stamp the statement lines so the register can filter.</summary>
        private async Task Persist(
            BankAccount account,
            List<(Movement Bank, Movement Ledger, string Method)> pairs,
            List<BankStatementLine> trackedLines,
            List<BankReconMatch> stale,
            decimal tol,
            int userId,
            Dictionary<int, BankReconMatch> existingByBankId)
        {
            var lineById = trackedLines.ToDictionary(l => l.BankStatementLineID);
            DateTime now = DateTime.UtcNow;

            // A pairing whose book entry no longer exists is removed rather than left behind: left
            // behind, it blocks the statement line from ever being matched to anything else.
            if (stale.Count > 0)
            {
                var staleIds = stale.Select(m => m.BankReconMatchID).ToList();
                var tracked = await _context.BankReconMatches.Where(m => staleIds.Contains(m.BankReconMatchID)).ToListAsync();
                foreach (var m in tracked)
                {
                    m.IsDeleted = true;
                    m.UpdatedateTime = now;
                    if (string.IsNullOrWhiteSpace(m.Note)) m.Note = AutoRemovedNote + ": the book entry no longer exists.";
                }
            }
            var staleBankIds = stale.Select(m => m.BankStatementLineID).ToHashSet();
            // Saved on its own first: a statement line may hold one live pairing only, and the
            // replacement below must not be inserted while the stale one still counts as live.
            if (stale.Count > 0) await _context.SaveChangesAsync();

            foreach (var (b, l, method) in pairs)
            {
                decimal variance = Math.Round(b.Signed - l.Signed, 2);
                string status = Math.Abs(variance) <= tol ? BankReconBucket.Matched : BankReconBucket.Mismatch;

                bool alreadySaved = existingByBankId.TryGetValue(b.Id, out var already)
                                 && already.AcctVoucherLineID == l.Id && !staleBankIds.Contains(b.Id);
                if (!alreadySaved)
                {
                    _context.BankReconMatches.Add(new BankReconMatch
                    {
                        BankStatementLineID = b.Id,
                        AcctVoucherLineID = l.Id,
                        BankAccountID = account.BankAccountID,
                        Method = method,
                        Variance = variance,
                        MatchedByUserID = userId,
                        Note = string.Empty,
                        DateTime = now,
                        UpdatedateTime = now,
                        IsDeleted = false,
                    });
                }

                if (lineById.TryGetValue(b.Id, out var line) && (line.MatchStatus != status || line.Variance != variance))
                {
                    line.MatchStatus = status;
                    line.Variance = variance;
                    line.UpdatedateTime = now;
                }
            }

            // Anything this run did NOT pair goes back to Unmatched, so a line that was matched by
            // an earlier run against a voucher since reversed does not stay green on the register.
            var pairedIds = pairs.Select(p => p.Bank.Id).ToHashSet();
            foreach (var line in trackedLines.Where(x => !pairedIds.Contains(x.BankStatementLineID)))
            {
                if (line.MatchStatus == "Unmatched") continue;
                line.MatchStatus = "Unmatched";
                line.Variance = 0m;
                line.UpdatedateTime = now;
            }

            await _context.SaveChangesAsync();
        }

        /// <summary>The ledger balance on an account up to and including a date: debits − credits,
        /// over every posted voucher since the books began.</summary>
        private async Task<decimal> LedgerBalanceTo(string accountCode, DateTime upTo)
        {
            var sums = await (
                from vl in _context.AcctVoucherLines.AsNoTracking()
                join v in _context.AcctVouchers.AsNoTracking() on vl.AcctVoucherID equals v.AcctVoucherID
                where !vl.IsDeleted && !v.IsDeleted && vl.AccountCode == accountCode && v.VoucherDate <= upTo
                select new { vl.Debit, vl.Credit }).ToListAsync();
            return Math.Round(sums.Sum(x => x.Debit - x.Credit), 2);
        }

        public async Task<string> ManualMatch(BankManualMatchRequest request)
        {
            if (request.BankStatementLineID <= 0 || request.AcctVoucherLineID <= 0)
                return "Both a statement line and a ledger line are required.";

            var line = await _context.BankStatementLines
                .FirstOrDefaultAsync(l => l.BankStatementLineID == request.BankStatementLineID && !l.IsDeleted);
            if (line == null) return "That statement line does not exist.";

            bool live = await _context.BankStatementImports.AsNoTracking()
                .AnyAsync(i => i.BankStatementImportID == line.BankStatementImportID && !i.IsDeleted
                            && i.Status == BankStatementStatus.Active);
            if (!live) return "That statement has been replaced by a newer upload. Reload the page and match the line on the current statement.";

            var account = await _context.BankAccounts.AsNoTracking()
                .FirstOrDefaultAsync(a => a.BankAccountID == line.BankAccountID && !a.IsDeleted);
            if (account == null) return "The bank account of that statement line does not exist.";

            var ledger = await (
                from vl in _context.AcctVoucherLines.AsNoTracking()
                join v in _context.AcctVouchers.AsNoTracking() on vl.AcctVoucherID equals v.AcctVoucherID
                where vl.AcctVoucherLineID == request.AcctVoucherLineID && !vl.IsDeleted && !v.IsDeleted
                select new { vl.Debit, vl.Credit, vl.AccountCode }).FirstOrDefaultAsync();
            if (ledger == null) return "That ledger line does not exist.";

            // A pairing is only a reconciliation when the book entry is on THIS bank's ledger
            // account. Nothing stopped a statement line being paired with, say, a commission
            // expense line, which reconciles the bank against a figure that was never in it.
            if (!string.Equals(ledger.AccountCode, account.LedgerAccountCode, StringComparison.OrdinalIgnoreCase))
                return "That book entry is not on this bank's ledger account, so it cannot be matched to its statement.";

            decimal bankSigned = line.Credit - line.Debit, ledgerSigned = ledger.Debit - ledger.Credit;
            if (bankSigned != 0m && ledgerSigned != 0m && Math.Sign(bankSigned) != Math.Sign(ledgerSigned))
                return bankSigned > 0m
                    ? "The statement line is money received and the book entry is a payment. They cannot be the same movement."
                    : "The statement line is a payment and the book entry is money received. They cannot be the same movement.";

            // The uniqueness is enforced in the database too; checking here turns a 500 into a
            // sentence the person can act on.
            bool bankTaken = await _context.BankReconMatches
                .AnyAsync(m => m.BankStatementLineID == line.BankStatementLineID && !m.IsDeleted);
            if (bankTaken) return "That statement line is already matched. Unmatch it first.";

            bool ledgerTaken = await _context.BankReconMatches
                .AnyAsync(m => m.AcctVoucherLineID == request.AcctVoucherLineID && !m.IsDeleted);
            if (ledgerTaken) return "That ledger line is already matched to another statement line.";

            decimal variance = Math.Round(bankSigned - ledgerSigned, 2);

            _context.BankReconMatches.Add(new BankReconMatch
            {
                BankStatementLineID = line.BankStatementLineID,
                AcctVoucherLineID = request.AcctVoucherLineID,
                BankAccountID = line.BankAccountID,
                Method = BankMatchMethod.Manual,
                Variance = variance,
                MatchedByUserID = request.CreatedByUserID,
                Note = Clip(request.Note),
                DateTime = DateTime.UtcNow,
                UpdatedateTime = DateTime.UtcNow,
                IsDeleted = false,
            });

            line.MatchStatus = Math.Abs(variance) <= BankReconTolerance.AmountRupees
                ? BankReconBucket.Matched : BankReconBucket.Mismatch;
            line.Variance = variance;
            line.UpdatedateTime = DateTime.UtcNow;

            await _context.SaveChangesAsync();
            return StatusType.Ok;
        }

        public async Task<string> Unmatch(BankUnmatchRequest request)
        {
            if (request.BankStatementLineID <= 0) return "A statement line is required.";

            var matches = await _context.BankReconMatches
                .Where(m => m.BankStatementLineID == request.BankStatementLineID && !m.IsDeleted)
                .ToListAsync();
            if (matches.Count == 0) return "That statement line is not matched.";

            string why = Clip(request.Note);
            foreach (var m in matches)
            {
                m.IsDeleted = true;
                m.UpdatedateTime = DateTime.UtcNow;
                // The pairing is kept (soft-deleted), so the reason it was broken stays with it.
                if (why.Length > 0)
                    m.Note = Clip(string.IsNullOrWhiteSpace(m.Note) ? $"Unmatched: {why}" : $"{m.Note} | Unmatched: {why}");
            }

            var line = await _context.BankStatementLines
                .FirstOrDefaultAsync(l => l.BankStatementLineID == request.BankStatementLineID);
            if (line != null)
            {
                line.MatchStatus = "Unmatched";
                line.Variance = 0m;
                line.UpdatedateTime = DateTime.UtcNow;
            }

            await _context.SaveChangesAsync();
            return StatusType.Ok;
        }

        private static string Clip(string? text)
        {
            string t = (text ?? string.Empty).Trim();
            return t.Length <= 300 ? t : t[..300];
        }

        /// <summary>Matched first, then the two gaps, then the disagreements — the order an
        /// accountant works them in.</summary>
        private static int BucketOrder(string bucket) => bucket switch
        {
            BankReconBucket.Matched => 0,
            BankReconBucket.MissingInBooks => 1,
            BankReconBucket.MissingInBank => 2,
            BankReconBucket.Mismatch => 3,
            _ => 9,
        };
    }

    /// <summary>The bank accounts we reconcile.</summary>
    public class BankAccountService : IBankAccountService
    {
        private readonly ApplicationDbContext _context;
        public BankAccountService(ApplicationDbContext context) => _context = context;

        public Task<List<BankAccount>> GetAll() =>
            _context.BankAccounts.AsNoTracking().Where(a => !a.IsDeleted)
                .OrderBy(a => a.BankAccountID).ToListAsync();

        public async Task<(int BankAccountID, string Failure)> Save(SaveBankAccountRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.AccountName)) return (0, "The account needs a name.");
            string code = (request.LedgerAccountCode ?? string.Empty).Trim();
            if (code.Length == 0) return (0, "The ledger account code is required.");

            // The code must exist in the chart, or every reconciliation on this account would
            // compare the statement against an empty ledger and report the whole balance missing.
            bool codeExists = await _context.AcctAccounts
                .AnyAsync(a => a.Code == code && !a.IsDeleted);
            if (!codeExists) return (0, $"There is no account '{code}' in the chart of accounts.");

            BankAccount entity;
            if (request.BankAccountID > 0)
            {
                var found = await _context.BankAccounts
                    .FirstOrDefaultAsync(a => a.BankAccountID == request.BankAccountID && !a.IsDeleted);
                if (found == null) return (0, "That bank account does not exist.");
                entity = found;
            }
            else
            {
                entity = new BankAccount { DateTime = DateTime.UtcNow, IsDeleted = false };
                _context.BankAccounts.Add(entity);
            }

            entity.AccountName = request.AccountName.Trim();
            entity.BankName = (request.BankName ?? string.Empty).Trim();
            entity.AccountNumber = (request.AccountNumber ?? string.Empty).Trim();
            entity.IFSC = (request.IFSC ?? string.Empty).Trim().ToUpperInvariant();
            entity.LedgerAccountCode = code;
            entity.IsActive = request.IsActive;
            entity.UpdatedateTime = DateTime.UtcNow;

            await _context.SaveChangesAsync();
            return (entity.BankAccountID, string.Empty);
        }
    }
}
