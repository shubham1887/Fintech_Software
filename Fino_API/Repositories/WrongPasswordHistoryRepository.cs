using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;
namespace FintechApp.Repositories
{
    public class WrongPasswordHistoryRepository : IWrongPasswordHistoryRepository
    {
        private readonly ApplicationDbContext _context;
        public WrongPasswordHistoryRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<WrongPasswordHistory> Query() => _context.WrongPasswordHistorys.AsNoTracking().Where(x => !x.IsDeleted);
        public async Task<List<WrongPasswordHistory>> GetAll() => await Query().ToListAsync();
        public async Task<WrongPasswordHistory?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.WrongPasswordHistoryID == id); }
        public async Task<List<WrongPasswordHistory>> GetByUserID(int userid) { return await Query().Where(x => x.UserID == userid).ToListAsync(); }
        public async Task<int> Insert(WrongPasswordHistory entity) { await _context.WrongPasswordHistorys.AddAsync(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Update(WrongPasswordHistory entity) { _context.WrongPasswordHistorys.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Delete(int id) { var entity = await _context.WrongPasswordHistorys.FindAsync(id); if (entity == null) return 0; entity.IsDeleted = true; entity.UpdatedateTime = DateTime.UtcNow; int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> GetCountByUserID(int userId) { return await Query().CountAsync(x => x.UserID == userId); }
        public async Task<int> DeleteByUserID(int userId)
        {
            var items = _context.WrongPasswordHistorys.Where(x => x.UserID == userId && !x.IsDeleted);
            foreach (var e in items) { e.IsDeleted = true; e.UpdatedateTime = DateTime.UtcNow; }
            int result = await _context.SaveChangesAsync();
            return result;
        }
    }
}
