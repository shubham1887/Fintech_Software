using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;
namespace FintechApp.Repositories
{
    public class MPinHistoryRepository : IMPinHistoryRepository
    {
        private readonly ApplicationDbContext _context;
        public MPinHistoryRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<MPinHistory> Query() => _context.MPinHistorys.AsNoTracking().Where(x => !x.IsDeleted);
        public async Task<List<MPinHistory>> GetAll() => await Query().ToListAsync();
        public async Task<MPinHistory?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.MPinHistoryID == id); }
        public async Task<List<MPinHistory>> GetByUserID(int userid) { return await Query().Where(x => x.UserID == userid).ToListAsync(); }
        public async Task<int> Insert(MPinHistory entity) { await _context.MPinHistorys.AddAsync(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Update(MPinHistory entity) { _context.MPinHistorys.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Delete(int id) { var entity = await _context.MPinHistorys.FindAsync(id); if (entity == null) return 0; entity.IsDeleted = true; entity.UpdatedateTime = DateTime.UtcNow; int result = await _context.SaveChangesAsync(); return result; }
    }
}
