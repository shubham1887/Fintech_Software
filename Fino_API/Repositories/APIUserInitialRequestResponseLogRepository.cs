using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;

namespace FintechApp.Repositories
{
    public class APIUserInitialRequestResponseLogRepository : IAPIUserInitialRequestResponseLogRepository
    {
        private readonly ApplicationDbContext _context;
        public APIUserInitialRequestResponseLogRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<APIUserInitialRequestResponseLog> Query() => _context.APIUserInitialRequestResponseLogs.AsNoTracking().Where(x => !x.IsDeleted);
        public async Task<List<APIUserInitialRequestResponseLog>> GetAll() => await Query().ToListAsync();
        public async Task<APIUserInitialRequestResponseLog?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.APIUserInitialRequestResponseLogID == id); }
        public async Task<List<APIUserInitialRequestResponseLog>> GetByUserID(int userid) { return await Query().Where(x => x.UserID == userid).ToListAsync(); }
        public async Task<List<APIUserInitialRequestResponseLog>> GetByTransaction(int transactionMasterID) { return await Query().Where(x => x.TransactionMasterID == transactionMasterID).OrderBy(x => x.APIUserInitialRequestResponseLogID).ToListAsync(); }
        public async Task<int> Insert(APIUserInitialRequestResponseLog entity) { await _context.APIUserInitialRequestResponseLogs.AddAsync(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Update(APIUserInitialRequestResponseLog entity) { _context.APIUserInitialRequestResponseLogs.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Delete(int id) { var entity = await _context.APIUserInitialRequestResponseLogs.FindAsync(id); if (entity == null) return 0; entity.IsDeleted = true; entity.UpdatedateTime = DateTime.UtcNow; int result = await _context.SaveChangesAsync(); return result; }
    }
}
