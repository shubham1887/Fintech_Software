using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;
namespace FintechApp.Repositories
{
    public class TransactionAPIUserRequestMasterRepository : ITransactionAPIUserRequestMasterRepository
    {
        private readonly ApplicationDbContext _context;
        public TransactionAPIUserRequestMasterRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<TransactionAPIUserRequestMaster> Query() => _context.TransactionAPIUserRequestMasters.AsNoTracking();
        public async Task<List<TransactionAPIUserRequestMaster>> GetAll() => await Query().ToListAsync();
        public async Task<TransactionAPIUserRequestMaster?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.TransactionAPIUserRequestMasterID == id); }
        public async Task<List<TransactionAPIUserRequestMaster>> GetByUserID(int userid) { return await Query().Where(x => x.UserID == userid).ToListAsync(); }
        public async Task<int> Insert(TransactionAPIUserRequestMaster entity) { await _context.TransactionAPIUserRequestMasters.AddAsync(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Update(TransactionAPIUserRequestMaster entity) { _context.TransactionAPIUserRequestMasters.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Delete(int id) { var entity = await _context.TransactionAPIUserRequestMasters.FindAsync(id); if (entity == null) return 0; _context.TransactionAPIUserRequestMasters.Remove(entity); int result = await _context.SaveChangesAsync(); return result; }
    }
}
