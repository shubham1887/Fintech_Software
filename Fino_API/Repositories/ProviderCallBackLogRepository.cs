using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;

namespace FintechApp.Repositories
{
    public class ProviderCallBackLogRepository : IProviderCallBackLogRepository
    {
        private readonly ApplicationDbContext _context;
        public ProviderCallBackLogRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<ProviderCallBackLog> Query() => _context.ProviderCallBackLogs.AsNoTracking().Where(x => !x.IsDeleted);
        public async Task<List<ProviderCallBackLog>> GetAll() => await Query().ToListAsync();
        public async Task<List<ProviderCallBackLog>> GetByTransaction(int transactionMasterId) { return await Query().Where(x => x.TransactionMasterID == transactionMasterId).OrderBy(x => x.ProviderCallBackID).ToListAsync(); }
        public async Task<ProviderCallBackLog?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.ProviderCallBackID == id); }

        public async Task<int> Insert(ProviderCallBackLog entity) { await _context.ProviderCallBackLogs.AddAsync(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Update(ProviderCallBackLog entity) { _context.ProviderCallBackLogs.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Delete(int id) { var entity = await _context.ProviderCallBackLogs.FindAsync(id); if (entity == null) return 0; entity.IsDeleted = true; entity.UpdatedateTime = DateTime.UtcNow; int result = await _context.SaveChangesAsync(); return result; }
    }
}
