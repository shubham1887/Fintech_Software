using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;
namespace FintechApp.Repositories
{
    public class eKYCLogRepository : IeKYCLogRepository
    {
        private readonly ApplicationDbContext _context;
        public eKYCLogRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<eKYCLog> Query() => _context.eKYCLogs.AsNoTracking().Where(x => !x.IsDeleted);
        public async Task<List<eKYCLog>> GetAll() => await Query().ToListAsync();
        public async Task<eKYCLog?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.eKYCLogID == id); }
        public async Task<List<eKYCLog>> GetByUserID(int userid) { return await Query().Where(x => x.UserID == userid).ToListAsync(); }
        public async Task<int> Insert(eKYCLog entity) { await _context.eKYCLogs.AddAsync(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Update(eKYCLog entity) { _context.eKYCLogs.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Delete(int id) { var entity = await _context.eKYCLogs.FindAsync(id); if (entity == null) return 0; entity.IsDeleted = true; entity.UpdatedateTime = DateTime.UtcNow; int result = await _context.SaveChangesAsync(); return result; }
    }
}
