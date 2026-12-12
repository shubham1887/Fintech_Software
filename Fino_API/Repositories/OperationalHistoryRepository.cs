using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;
namespace FintechApp.Repositories
{
    public class OperationalHistoryRepository : IOperationalHistoryRepository
    {
        private readonly ApplicationDbContext _context;
        public OperationalHistoryRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<OperationalHistory> Query() => _context.OperationalHistorys.AsNoTracking().Where(x => !x.IsDeleted);
        public async Task<List<OperationalHistory>> GetAll() => await Query().ToListAsync();
        public async Task<OperationalHistory?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.OperationalHistoryID == id); }
        public async Task<List<OperationalHistory>> GetByUserID(int userid) { return await Query().Where(x => x.UserID == userid).ToListAsync(); }
        public async Task<int> Insert(OperationalHistory entity) { await _context.OperationalHistorys.AddAsync(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Update(OperationalHistory entity) { _context.OperationalHistorys.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Delete(int id) { var entity = await _context.OperationalHistorys.FindAsync(id); if (entity == null) return 0; entity.IsDeleted = true; entity.UpdatedateTime = DateTime.UtcNow; int result = await _context.SaveChangesAsync(); return result; }
    }
}
