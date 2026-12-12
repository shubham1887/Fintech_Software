using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;
namespace FintechApp.Repositories
{
    public class UserActionHistoryRepository : IUserActionHistoryRepository
    {
        private readonly ApplicationDbContext _context;
        public UserActionHistoryRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<UserActionHistory> Query() => _context.UserActionHistorys.AsNoTracking().Where(x => !x.IsDeleted);
        public async Task<List<UserActionHistory>> GetAll() => await Query().ToListAsync();
        public async Task<UserActionHistory?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.UserHistoryID == id); }
        public async Task<List<UserActionHistory>> GetByUserID(int userid) { return await Query().Where(x => x.UserID == userid).ToListAsync(); }
        public async Task<int> Insert(UserActionHistory entity) { await _context.UserActionHistorys.AddAsync(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Update(UserActionHistory entity) { _context.UserActionHistorys.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Delete(int id) { var entity = await _context.UserActionHistorys.FindAsync(id); if (entity == null) return 0; entity.IsDeleted = true; entity.UpdatedateTime = DateTime.UtcNow; int result = await _context.SaveChangesAsync(); return result; }
    }
}
