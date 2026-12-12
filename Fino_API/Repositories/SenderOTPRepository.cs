using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;
namespace FintechApp.Repositories
{
    public class SenderOTPRepository : ISenderOTPRepository
    {
        private readonly ApplicationDbContext _context;
        public SenderOTPRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<SenderOTP> Query() => _context.SenderOTPs.AsNoTracking().Where(x => !x.IsDeleted);
        public async Task<List<SenderOTP>> GetAll() => await Query().ToListAsync();
        public async Task<SenderOTP?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.SenderOTPID == id); }
        public async Task<List<SenderOTP>> GetByUserID(int userid) { return await Query().Where(x => x.UserID == userid).ToListAsync(); }
        public async Task<int> Insert(SenderOTP entity) { await _context.SenderOTPs.AddAsync(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Update(SenderOTP entity) { _context.SenderOTPs.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Delete(int id) { var entity = await _context.SenderOTPs.FindAsync(id); if (entity == null) return 0; entity.IsDeleted = true; entity.UpdatedateTime = DateTime.UtcNow; int result = await _context.SaveChangesAsync(); return result; }
    }
}
