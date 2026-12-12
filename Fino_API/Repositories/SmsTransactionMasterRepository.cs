using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;
namespace FintechApp.Repositories
{
    public class SmsTransactionMasterRepository : ISmsTransactionMasterRepository
    {
        private readonly ApplicationDbContext _context;
        public SmsTransactionMasterRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<SmsTransactionMaster> Query() => _context.SmsTransactionMasters.AsNoTracking().Where(x => !x.IsDeleted);
        public async Task<List<SmsTransactionMaster>> GetAll() => await Query().ToListAsync();
        public async Task<SmsTransactionMaster?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.SmsTransactionMasterID == id); }

        public async Task<int> Insert(SmsTransactionMaster entity) { await _context.SmsTransactionMasters.AddAsync(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Update(SmsTransactionMaster entity) { _context.SmsTransactionMasters.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Delete(int id) { var entity = await _context.SmsTransactionMasters.FindAsync(id); if (entity == null) return 0; entity.IsDeleted = true; entity.UpdatedateTime = DateTime.UtcNow; int result = await _context.SaveChangesAsync(); return result; }
    }
}
