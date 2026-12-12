using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;

namespace FintechApp.Repositories
{
    public class APIUserCallbackRequestResponseLogRepository : IAPIUserCallbackRequestResponseLogRepository
    {
        private readonly ApplicationDbContext _context;
        public APIUserCallbackRequestResponseLogRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<APIUserCallbackRequestResponseLog> Query() => _context.APIUserCallbackRequestResponseLogs.AsNoTracking().Where(x => !x.IsDeleted);
        public async Task<List<APIUserCallbackRequestResponseLog>> GetAll() => await Query().ToListAsync();
        public async Task<APIUserCallbackRequestResponseLog?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.APIUserCallbackRequestResponseLogID == id); }
        public async Task<List<APIUserCallbackRequestResponseLog>> GetByUserID(int userid) { return await Query().Where(x => x.UserID == userid).ToListAsync(); }
        public async Task<List<APIUserCallbackRequestResponseLog>> GetByTransaction(int transactionMasterID) { return await Query().Where(x => x.TransactionMasterID == transactionMasterID).OrderBy(x => x.APIUserCallbackRequestResponseLogID).ToListAsync(); }
        public async Task<int> Insert(APIUserCallbackRequestResponseLog entity) { await _context.APIUserCallbackRequestResponseLogs.AddAsync(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Update(APIUserCallbackRequestResponseLog entity) { _context.APIUserCallbackRequestResponseLogs.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Delete(int id) { var entity = await _context.APIUserCallbackRequestResponseLogs.FindAsync(id); if (entity == null) return 0; entity.IsDeleted = true; entity.UpdatedateTime = DateTime.UtcNow; int result = await _context.SaveChangesAsync(); return result; }
    }
}
