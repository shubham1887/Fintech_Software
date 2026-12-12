using FintechApp.Entities;
namespace FintechApp.Interfaces.Repositories
{
    public interface ITransactionDetailsRepository
    {
        Task<List<TransactionDetails>> GetAll();

        // Ledger rows from a date onwards, straight from the DB. Panel-wide balance maths needs
        // every user's postings, and GetAll() hands back the whole (cached) table to do it — this
        // keeps that work bounded to the period actually being reported on.
        Task<List<TransactionDetails>> GetFromDate(DateTime from);

        /// <summary>
        /// Ledger movement per wallet from <paramref name="day"/> onwards, summed in SQL, leaving out
        /// <paramref name="excludeUserIds"/>: the day's net, its credits and debits that were not a
        /// user's own wallet-to-wallet move, and the net of every later day.
        /// </summary>
        Task<List<LedgerWalletMovementRow>> AggregateWalletMovementFrom(DateTime day, IReadOnlyCollection<int> excludeUserIds);

        /// <summary>
        /// The only ledger rows LedgerBalances.ForDate needs for one user and day: every row ON the
        /// day, plus per wallet the last row before it and the first row after it.
        /// </summary>
        Task<List<TransactionDetails>> GetRowsAroundDay(int userId, DateTime day);

        /// <summary>
        /// GetRowsAroundDay for one wallet and a set of users: each user's rows of that wallet ON
        /// the day, plus their last row before it and first row after it.
        /// </summary>
        Task<List<TransactionDetails>> GetRowsAroundDayForWallet(int walletId, IReadOnlyCollection<int> userIds, DateTime day);

        /// <summary>One user's (not deleted) rows with DateTime in [from, toExclusive).</summary>
        Task<List<TransactionDetails>> GetForUserInRange(int userId, DateTime from, DateTime toExclusive);

        /// <summary>Not-deleted ledger rows as a query, for screens that filter and page in SQL.</summary>
        IQueryable<TransactionDetails> Queryable();

        /// <summary>
        /// Each user's LAST ledger row (by DateTime, then id) with DateTime before
        /// <paramref name="before"/> (exclusive), or at/before <paramref name="upTo"/> (inclusive),
        /// or of all time when neither is given: user id → that row's ClosingBalance.
        /// </summary>
        Task<Dictionary<int, decimal>> LastClosingPerUser(DateTime? before, DateTime? upTo = null);

        /// <summary>Each user's last row on each day of [from, toExclusive): (user, day) → ClosingBalance.</summary>
        Task<Dictionary<(int userId, DateTime day), decimal>> LastClosingPerUserPerDay(DateTime from, DateTime toExclusive);

        /// <summary>Every user id that has at least one ledger row.</summary>
        Task<HashSet<int>> UserIdsWithLedger();

        // Every ledger row posted against one transaction, straight from the DB — deliberately NOT
        // through the cached GetAll(). The refund path calls this to see which legs actually landed,
        // moments after they were written, and a stale cache there would answer "that leg was never
        // posted" about a leg that was.
        Task<List<TransactionDetails>> GetByReference(int referenceID);

        Task<TransactionDetails?> GetByID(int id);
        Task<List<TransactionDetails>> GetByUserID(int userid);
        Task<int> Insert(TransactionDetails entity);
        Task<int> Update(TransactionDetails entity);
        Task<int> Delete(int id);
    }
}
