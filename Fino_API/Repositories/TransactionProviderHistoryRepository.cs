using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;
namespace FintechApp.Repositories
{
    public class TransactionProviderHistoryRepository : ITransactionProviderHistoryRepository
    {
        private readonly ApplicationDbContext _context;
        public TransactionProviderHistoryRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<TransactionProviderHistory> Query() => _context.TransactionProviderHistorys.AsNoTracking().Where(x => !x.IsDeleted);
        public async Task<List<TransactionProviderHistory>> GetAll() => await Query().ToListAsync();
        public async Task<TransactionProviderHistory?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.RechargeProviderHistoryID == id); }

        public async Task<int> Insert(TransactionProviderHistory entity) { await _context.TransactionProviderHistorys.AddAsync(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Update(TransactionProviderHistory entity) { _context.TransactionProviderHistorys.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Delete(int id) { var entity = await _context.TransactionProviderHistorys.FindAsync(id); if (entity == null) return 0; entity.IsDeleted = true; entity.UpdatedateTime = DateTime.UtcNow; int result = await _context.SaveChangesAsync(); return result; }
    }
}
