using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;
namespace FintechApp.Repositories
{
    public class TransactionStatusChangeRepository : ITransactionStatusChangeRepository
    {
        private readonly ApplicationDbContext _context;
        public TransactionStatusChangeRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<TransactionStatusChange> Query() => _context.TransactionStatusChanges.AsNoTracking().Where(x => !x.IsDeleted);
        public async Task<List<TransactionStatusChange>> GetAll() => await Query().ToListAsync();
        public async Task<TransactionStatusChange?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.TransactionStatusChangeID == id); }
        public async Task<List<TransactionStatusChange>> GetByUserID(int userid) { return await Query().Where(x => x.UserID == userid).ToListAsync(); }
        public async Task<int> Insert(TransactionStatusChange entity) { await _context.TransactionStatusChanges.AddAsync(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Update(TransactionStatusChange entity) { _context.TransactionStatusChanges.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Delete(int id) { var entity = await _context.TransactionStatusChanges.FindAsync(id); if (entity == null) return 0; entity.IsDeleted = true; entity.UpdatedateTime = DateTime.UtcNow; int result = await _context.SaveChangesAsync(); return result; }
    }
}
