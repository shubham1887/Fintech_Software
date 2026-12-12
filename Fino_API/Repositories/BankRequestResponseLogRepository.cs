using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;
namespace FintechApp.Repositories
{
    public class BankRequestResponseLogRepository : IBankRequestResponseLogRepository
    {
        private readonly ApplicationDbContext _context;
        public BankRequestResponseLogRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<BankRequestResponseLog> Query() => _context.BankRequestResponseLogs.AsNoTracking().Where(x => !x.IsDeleted);
        public async Task<List<BankRequestResponseLog>> GetAll() => await Query().ToListAsync();
        public async Task<BankRequestResponseLog?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.BankRequestResponseLogID == id); }
        public async Task<List<BankRequestResponseLog>> GetByUserID(int userid) { return await Query().Where(x => x.UserID == userid).ToListAsync(); }
        public async Task<int> Insert(BankRequestResponseLog entity) { await _context.BankRequestResponseLogs.AddAsync(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Update(BankRequestResponseLog entity) { _context.BankRequestResponseLogs.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Delete(int id) { var entity = await _context.BankRequestResponseLogs.FindAsync(id); if (entity == null) return 0; entity.IsDeleted = true; entity.UpdatedateTime = DateTime.UtcNow; int result = await _context.SaveChangesAsync(); return result; }
    }
}
