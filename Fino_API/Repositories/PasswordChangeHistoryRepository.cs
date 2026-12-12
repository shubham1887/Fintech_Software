using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;

namespace FintechApp.Repositories
{
    public class PasswordChangeHistoryRepository : IPasswordChangeHistoryRepository
    {
        private readonly ApplicationDbContext _context;

        public PasswordChangeHistoryRepository(ApplicationDbContext context)
        {
            _context = context;
        }

        private IQueryable<PasswordChangeHistory> Query() =>
            _context.PasswordChangeHistories.AsNoTracking()
                .Where(x => !x.IsDeleted)
                .Include(x => x.UserMaster);

        public async Task<List<PasswordChangeHistory>> GetAll()
        {
            return await Query().ToListAsync();
        }

        public async Task<List<PasswordChangeHistory>> GetByUserID(int userId)
        {
            return await Query().Where(x => x.UserID == userId).ToListAsync();
        }

        public async Task<PasswordChangeHistory?> GetByID(int id)
        {
            return await Query().FirstOrDefaultAsync(x => x.PasswordChangeHistoryID == id);
        }

        public async Task<int> Insert(PasswordChangeHistory entity)
        {
            await _context.PasswordChangeHistories.AddAsync(entity);
            int result = await _context.SaveChangesAsync();
            return result;
        }

        public async Task<int> Update(PasswordChangeHistory entity)
        {
            _context.PasswordChangeHistories.Update(entity);
            int result = await _context.SaveChangesAsync();
            return result;
        }

        public async Task<int> Delete(int id)
        {
            var entity = await _context.PasswordChangeHistories.FindAsync(id);
            if (entity == null) return 0;
            entity.IsDeleted = true;
            entity.UpdatedateTime = DateTime.UtcNow;
            int result = await _context.SaveChangesAsync();
            return result;
        }

        public async Task<int> GetCountByUserIDAndType(int userId, string type)
        {
            return await _context.PasswordChangeHistories.AsNoTracking()
                .CountAsync(x => !x.IsDeleted && x.UserID == userId && x.Type == type);
        }
    }
}
