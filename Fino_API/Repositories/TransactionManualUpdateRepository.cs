using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;
namespace FintechApp.Repositories
{
    public class TransactionManualUpdateRepository : ITransactionManualUpdateRepository
    {
        private readonly ApplicationDbContext _context;
        public TransactionManualUpdateRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<TransactionManualUpdate> Query() => _context.TransactionManualUpdates.AsNoTracking().Where(x => !x.IsDeleted);
        public async Task<List<TransactionManualUpdate>> GetAll() => await Query().ToListAsync();
        public async Task<TransactionManualUpdate?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.TransactionManualUpdateID == id); }

        public async Task<int> Insert(TransactionManualUpdate entity) { await _context.TransactionManualUpdates.AddAsync(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Update(TransactionManualUpdate entity) { _context.TransactionManualUpdates.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Delete(int id) { var entity = await _context.TransactionManualUpdates.FindAsync(id); if (entity == null) return 0; entity.IsDeleted = true; entity.UpdatedateTime = DateTime.UtcNow; int result = await _context.SaveChangesAsync(); return result; }
    }
}
