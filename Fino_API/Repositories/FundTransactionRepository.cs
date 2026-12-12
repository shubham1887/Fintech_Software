using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.Requests.FundTransaction;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;

namespace FintechApp.Repositories
{
    public class FundTransactionRepository : IFundTransactionRepository
    {
        private readonly ApplicationDbContext _context;

        public FundTransactionRepository(ApplicationDbContext context)
        {
            _context = context;
        }

        // Read from the table on every call. This table grows with every fund request, so it is not
        // held in memory: a whole-table cache was reloaded after every insert and kept growing.
        private IQueryable<FundTransaction> Query() =>
            _context.FundTransactions
                .Include(f => f.Sender)
                .Include(f => f.Receiver)
                .Include(f => f.WalletMaster)
                .Include(f => f.RequestTo)
                .Include(f => f.Mode)
                .Include(f => f.SubMode)
                .Where(f => f.IsDelete == false)
                .AsNoTracking();

        public async Task<List<FundTransaction>> GetAllFundTransactions()
        {
            return await Query().ToListAsync();
        }

        // Same query (and so the same joins) as GetAllFundTransactions, only the date is applied in
        // SQL: the dashboard and Today's Summary need one day, not the table.
        public async Task<List<FundTransaction>> GetByDocRange(DateTime from, DateTime toExclusive)
        {
            return await Query()
                .Where(f => f.TransactionDOC >= from && f.TransactionDOC < toExclusive)
                .ToListAsync();
        }

        public async Task<List<FundTransaction>> GetByIds(IReadOnlyCollection<int> ids)
        {
            if (ids.Count == 0) return new List<FundTransaction>();
            var list = ids.ToList();
            return await Query().Where(f => list.Contains(f.FundTransactionID)).ToListAsync();
        }

        public async Task<List<FundTransaction>> GetSelfLegsFrom(DateTime from)
        {
            return await Query()
                .Where(f => f.SenderID == f.ReceiverID && f.SenderID > 0 && f.TransactionDOC >= from)
                .ToListAsync();
        }

        public async Task<FundTransaction?> GetFundTransactionById(int fundTransactionId)
        {
            return await Query().FirstOrDefaultAsync(f => f.FundTransactionID == fundTransactionId);
        }

        public async Task<List<FundTransaction>> GetFundTransactions(GetFundTransactionRequest request)
        {
            var query = Query();

            if (request.FundTransactionID > 0)
                query = query.Where(f => f.FundTransactionID == request.FundTransactionID);

            if (request.SenderID > 0)
                query = query.Where(f => f.SenderID == request.SenderID);

            if (request.ReceiverID > 0)
                query = query.Where(f => f.ReceiverID == request.ReceiverID);

            if (request.WalletID > 0)
                query = query.Where(f => f.WalletID == request.WalletID);

            // Plain == runs in SQL; Status/Type use a case-insensitive collation (CI_AS), so this
            // matches the same rows the old in-memory OrdinalIgnoreCase comparison did.
            if (!string.IsNullOrEmpty(request.Status))
                query = query.Where(f => f.Status == request.Status);

            if (!string.IsNullOrEmpty(request.Type))
                query = query.Where(f => f.Type == request.Type);

            if (request.FromDate.HasValue)
                query = query.Where(f => f.TransactionDOC >= request.FromDate.Value);

            if (request.ToDate.HasValue)
                query = query.Where(f => f.TransactionDOC <= request.ToDate.Value);

            return await query.ToListAsync();
        }

        public async Task<int> Insert(FundTransaction fundTransaction)
        {
            await _context.FundTransactions.AddAsync(fundTransaction);
            var result = await _context.SaveChangesAsync();
            return result;
        }

        public async Task<int> Update(FundTransaction fundTransaction)
        {
            // Copy the changed COLUMNS onto a freshly tracked row rather than DbSet.Update on the
            // entity the caller read. Those rows are loaded with Sender / Receiver / RequestTo included,
            // and Update paints that whole graph Modified — so approving a fund request also issued
            // UPDATEs against three UserMasters rows it had no business touching, and with several
            // of them in one save EF refused with "circular dependency ... Index { 'MobileNumber' }"
            // AFTER the money had already moved (seen on live, Fund/AcceptReject, 10 Nov 2026).
            var tracked = await _context.FundTransactions
                .FirstOrDefaultAsync(f => f.FundTransactionID == fundTransaction.FundTransactionID);
            int result;
            if (tracked == null)
            {
                _context.FundTransactions.Update(fundTransaction);
                result = await _context.SaveChangesAsync();
            }
            else
            {
                _context.Entry(tracked).CurrentValues.SetValues(fundTransaction);
                result = await _context.SaveChangesAsync();
                _context.Entry(tracked).State = EntityState.Detached;
            }
            return result;
        }

        public async Task<int> Delete(FundTransaction fundTransaction)
        {
            _context.FundTransactions.Update(fundTransaction);  // Soft delete
            var result = await _context.SaveChangesAsync();
            return result;
        }

        public async Task<int> GetPendingRequestCount(int requestToId)
        {
            return await _context.FundTransactions.AsNoTracking().CountAsync(f => f.IsDelete == false && f.RequestToID == requestToId && f.Status == "PROCESS" && f.Type == "TRANSFER_REQUEST");
        }

        public async Task<int> GetPendingReverseRequestCount(int requestToId)
        {
            return await _context.FundTransactions.AsNoTracking().CountAsync(f => f.IsDelete == false && f.RequestToID == requestToId && f.Status == "PROCESS" && f.Type == "REVERSE_REQUEST");
        }

        public async Task<int> GetPendingRaisedCount(int receiverId, string status, params string[] types)
        {
            return await _context.FundTransactions.AsNoTracking()
                .CountAsync(f => f.IsDelete == false && f.ReceiverID == receiverId
                    && f.Status == status && types.Contains(f.Type));
        }
    }
}