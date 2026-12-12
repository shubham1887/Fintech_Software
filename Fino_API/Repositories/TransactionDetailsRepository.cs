using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;
namespace FintechApp.Repositories
{
    public class TransactionDetailsRepository : ITransactionDetailsRepository
    {
        private readonly ApplicationDbContext _context;
        public TransactionDetailsRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<TransactionDetails> Query() => _context.TransactionDetailss.AsNoTracking().Where(x => !x.IsDeleted);
        public async Task<List<TransactionDetails>> GetAll() => await Query().ToListAsync();
        public async Task<List<TransactionDetails>> GetFromDate(DateTime from)
            => await _context.TransactionDetailss.AsNoTracking()
                .Where(x => !x.IsDeleted && x.DateTime >= from.Date)
                .ToListAsync();
        public async Task<List<LedgerWalletMovementRow>> AggregateWalletMovementFrom(DateTime day, IReadOnlyCollection<int> excludeUserIds)
        {
            DateTime start = day.Date, next = day.Date.AddDays(1);
            var exclude = excludeUserIds.ToList();
            // "Internal" = a user's own wallet-to-wallet move (TodaySummaryService.IsInternalMove).
            // The columns are case-insensitive, so LIKE matches what OrdinalIgnoreCase matched.
            return await _context.TransactionDetailss.AsNoTracking()
                .Where(e => !e.IsDeleted && e.DateTime >= start && !exclude.Contains(e.UserID))
                .GroupBy(e => e.WalletID)
                .Select(g => new LedgerWalletMovementRow
                {
                    WalletID = g.Key,
                    OnDayNet = g.Sum(e => e.DateTime < next ? e.ClosingBalance - e.OpeningBalance : 0m),
                    OnDayCredit = g.Sum(e => e.DateTime < next
                        && !((e.DOCType ?? "").Contains("Wallet Transfer")
                             || (e.TransactionDescription ?? "").Contains("Wallet Transfer")
                             || (e.TransactionDescription ?? "").Contains("Wallet to Wallet"))
                        && e.ClosingBalance - e.OpeningBalance >= 0m
                        ? e.ClosingBalance - e.OpeningBalance : 0m),
                    OnDayDebit = g.Sum(e => e.DateTime < next
                        && !((e.DOCType ?? "").Contains("Wallet Transfer")
                             || (e.TransactionDescription ?? "").Contains("Wallet Transfer")
                             || (e.TransactionDescription ?? "").Contains("Wallet to Wallet"))
                        && e.ClosingBalance - e.OpeningBalance < 0m
                        ? e.OpeningBalance - e.ClosingBalance : 0m),
                    AfterDayNet = g.Sum(e => e.DateTime >= next ? e.ClosingBalance - e.OpeningBalance : 0m),
                })
                .ToListAsync();
        }

        public async Task<List<TransactionDetails>> GetRowsAroundDay(int userId, DateTime day)
        {
            DateTime start = day.Date, next = day.Date.AddDays(1);
            var mine = Query().Where(x => x.UserID == userId);

            var rows = await mine.Where(x => x.DateTime >= start && x.DateTime < next).ToListAsync();
            rows.AddRange(await mine.Where(x => x.DateTime < start)
                .GroupBy(x => x.WalletID)
                .Select(g => g.OrderByDescending(x => x.DateTime).ThenByDescending(x => x.TransactionDetailID).First())
                .ToListAsync());
            rows.AddRange(await mine.Where(x => x.DateTime >= next)
                .GroupBy(x => x.WalletID)
                .Select(g => g.OrderBy(x => x.DateTime).ThenBy(x => x.TransactionDetailID).First())
                .ToListAsync());
            return rows;
        }

        public async Task<List<TransactionDetails>> GetRowsAroundDayForWallet(int walletId, IReadOnlyCollection<int> userIds, DateTime day)
        {
            if (userIds.Count == 0) return new List<TransactionDetails>();
            DateTime start = day.Date, next = day.Date.AddDays(1);
            var ids = userIds.ToList();
            var mine = Query().Where(x => x.WalletID == walletId && ids.Contains(x.UserID));

            var rows = await mine.Where(x => x.DateTime >= start && x.DateTime < next).ToListAsync();
            rows.AddRange(await mine.Where(x => x.DateTime < start)
                .GroupBy(x => x.UserID)
                .Select(g => g.OrderByDescending(x => x.DateTime).ThenByDescending(x => x.TransactionDetailID).First())
                .ToListAsync());
            rows.AddRange(await mine.Where(x => x.DateTime >= next)
                .GroupBy(x => x.UserID)
                .Select(g => g.OrderBy(x => x.DateTime).ThenBy(x => x.TransactionDetailID).First())
                .ToListAsync());
            return rows;
        }

        public async Task<List<TransactionDetails>> GetForUserInRange(int userId, DateTime from, DateTime toExclusive)
            => await Query().Where(x => x.UserID == userId && x.DateTime >= from && x.DateTime < toExclusive).ToListAsync();

        public IQueryable<TransactionDetails> Queryable() => Query();

        public async Task<Dictionary<int, decimal>> LastClosingPerUser(DateTime? before, DateTime? upTo = null)
        {
            var q = Query();
            if (before.HasValue) q = q.Where(x => x.DateTime < before.Value);
            if (upTo.HasValue) q = q.Where(x => x.DateTime <= upTo.Value);
            // One row per user comes back. (Projecting after First() is not translatable by EF, so
            // the row is taken whole and the balance read here.)
            var last = await q
                .GroupBy(x => x.UserID)
                .Select(g => g.OrderByDescending(x => x.DateTime).ThenByDescending(x => x.TransactionDetailID).First())
                .ToListAsync();
            return last.ToDictionary(x => x.UserID, x => x.ClosingBalance);
        }

        public async Task<Dictionary<(int userId, DateTime day), decimal>> LastClosingPerUserPerDay(DateTime from, DateTime toExclusive)
        {
            var last = await Query()
                .Where(x => x.DateTime >= from && x.DateTime < toExclusive)
                .GroupBy(x => new { x.UserID, x.DateTime.Date })
                .Select(g => g.OrderByDescending(x => x.DateTime).ThenByDescending(x => x.TransactionDetailID).First())
                .ToListAsync();
            return last.ToDictionary(x => (x.UserID, x.DateTime.Date), x => x.ClosingBalance);
        }

        public async Task<HashSet<int>> UserIdsWithLedger()
            => (await Query().Select(x => x.UserID).Distinct().ToListAsync()).ToHashSet();

        public async Task<List<TransactionDetails>> GetByReference(int referenceID)
            => await _context.TransactionDetailss.AsNoTracking()
                .Where(x => !x.IsDeleted && x.ReferenceID == referenceID)
                .ToListAsync();
        public async Task<TransactionDetails?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.TransactionDetailID == id); }
        public async Task<List<TransactionDetails>> GetByUserID(int userid) { return await Query().Where(x => x.UserID == userid).ToListAsync(); }
        public async Task<int> Insert(TransactionDetails entity) { await _context.TransactionDetailss.AddAsync(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Update(TransactionDetails entity) { _context.TransactionDetailss.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Delete(int id) { var entity = await _context.TransactionDetailss.FindAsync(id); if (entity == null) return 0; entity.IsDeleted = true; entity.UpdatedateTime = DateTime.UtcNow; int result = await _context.SaveChangesAsync(); return result; }
    }
}
