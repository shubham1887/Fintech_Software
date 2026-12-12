using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;
namespace FintechApp.Repositories
{
    public class LapuTransactionDetailRepository : ILapuTransactionDetailRepository
    {
        private readonly ApplicationDbContext _context;
        public LapuTransactionDetailRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<LapuTransactionDetail> Query() => _context.LapuTransactionDetails.AsNoTracking().Where(x => !x.IsDeleted);
        public async Task<List<LapuTransactionDetail>> GetAll() => await Query().ToListAsync();
        public async Task<LapuTransactionDetail?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.LapuTransactionDetailID == id); }
        public async Task<List<LapuTransactionDetail>> GetByUserID(int userid) { return await Query().Where(x => x.UserID == userid).ToListAsync(); }
        public async Task<int> Insert(LapuTransactionDetail entity) { await _context.LapuTransactionDetails.AddAsync(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Update(LapuTransactionDetail entity) { _context.LapuTransactionDetails.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Delete(int id) { var entity = await _context.LapuTransactionDetails.FindAsync(id); if (entity == null) return 0; entity.IsDeleted = true; entity.UpdatedateTime = DateTime.UtcNow; int result = await _context.SaveChangesAsync(); return result; }
    }
}
