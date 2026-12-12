using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;
namespace FintechApp.Repositories
{
    public class BeneficiaryOTPRepository : IBeneficiaryOTPRepository
    {
        private readonly ApplicationDbContext _context;
        public BeneficiaryOTPRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<BeneficiaryOTP> Query() => _context.BeneficiaryOTPs.AsNoTracking().Where(x => !x.IsDeleted);
        public async Task<List<BeneficiaryOTP>> GetAll() => await Query().ToListAsync();
        public async Task<BeneficiaryOTP?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.BeneficiaryOTPID == id); }
        public async Task<List<BeneficiaryOTP>> GetByUserID(int userid) { return await Query().Where(x => x.UserID == userid).ToListAsync(); }
        public async Task<int> Insert(BeneficiaryOTP entity) { await _context.BeneficiaryOTPs.AddAsync(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Update(BeneficiaryOTP entity) { _context.BeneficiaryOTPs.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Delete(int id) { var entity = await _context.BeneficiaryOTPs.FindAsync(id); if (entity == null) return 0; entity.IsDeleted = true; entity.UpdatedateTime = DateTime.UtcNow; int result = await _context.SaveChangesAsync(); return result; }
    }
}
