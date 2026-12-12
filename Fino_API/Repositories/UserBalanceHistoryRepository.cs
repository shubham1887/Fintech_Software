using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;

namespace FintechApp.Repositories
{
    public class UserBalanceHistoryRepository : IUserBalanceHistoryRepository
    {
        private readonly ApplicationDbContext _context;

        public UserBalanceHistoryRepository(ApplicationDbContext context)
        {
            _context = context;
        }

        private IQueryable<UserBalanceHistory> Query() =>
            _context.UserBalanceHistories.AsNoTracking().Where(x => !x.IsDeleted);

        public async Task<List<UserBalanceHistory>> GetAll()
        {
            return await Query().ToListAsync();
        }

        public async Task<List<UserBalanceHistory>> GetByUserID(int userId)
        {
            return await Query().Where(x => x.UserID == userId).ToListAsync();
        }

        public async Task<UserBalanceHistory?> GetByID(int id)
        {
            return await Query().FirstOrDefaultAsync(x => x.UserBalanceHistoryID == id);
        }

        public async Task<int> Insert(UserBalanceHistory entity)
        {
            await _context.UserBalanceHistories.AddAsync(entity);
            int result = await _context.SaveChangesAsync();
            return result;
        }

        public async Task<int> Update(UserBalanceHistory entity)
        {
            _context.UserBalanceHistories.Update(entity);
            int result = await _context.SaveChangesAsync();
            return result;
        }

        public async Task<int> Delete(int id)
        {
            var entity = await _context.UserBalanceHistories.FindAsync(id);
            if (entity == null) return 0;
            entity.IsDeleted = true;
            entity.UpdatedateTime = DateTime.UtcNow;
            int result = await _context.SaveChangesAsync();
            return result;
        }
    }
}
