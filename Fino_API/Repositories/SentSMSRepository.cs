using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;

namespace FintechApp.Repositories
{
    public class SentSMSRepository : ISentSMSRepository
    {
        private readonly ApplicationDbContext _context;
        public SentSMSRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<SentSMS> Query() => _context.SentSMS.AsNoTracking().Where(x => !x.IsDeleted);
        public async Task<List<SentSMS>> GetAll() => await Query().ToListAsync();
        public async Task<SentSMS?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.SentSMSID == id); }
        public async Task<List<SentSMS>> GetByUserID(int userid) { return await Query().Where(x => x.UserID == userid).ToListAsync(); }
        public async Task<int> Insert(SentSMS entity) { await _context.SentSMS.AddAsync(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Update(SentSMS entity) { _context.SentSMS.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Delete(int id) { var entity = await _context.SentSMS.FindAsync(id); if (entity == null) return 0; entity.IsDeleted = true; entity.UpdatedateTime = DateTime.UtcNow; int result = await _context.SaveChangesAsync(); return result; }
    }
}
