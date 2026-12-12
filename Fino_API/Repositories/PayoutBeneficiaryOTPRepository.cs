using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;

namespace FintechApp.Repositories
{
    public class PayoutBeneficiaryOTPRepository : IPayoutBeneficiaryOTPRepository
    {
        private readonly ApplicationDbContext _context;
        public PayoutBeneficiaryOTPRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<PayoutBeneficiaryOTP> Query() => _context.PayoutBeneficiaryOTPs.AsNoTracking().Where(x => !x.IsDeleted);
        public async Task<List<PayoutBeneficiaryOTP>> GetAll() => await Query().ToListAsync();
        public async Task<PayoutBeneficiaryOTP?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.PayoutBeneficiaryOTPID == id); }
        public async Task<List<PayoutBeneficiaryOTP>> GetByUserID(int userid) { return await Query().Where(x => x.UserID == userid).ToListAsync(); }
        public async Task<int> Insert(PayoutBeneficiaryOTP entity) { await _context.PayoutBeneficiaryOTPs.AddAsync(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Update(PayoutBeneficiaryOTP entity) { _context.PayoutBeneficiaryOTPs.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Delete(int id) { var entity = await _context.PayoutBeneficiaryOTPs.FindAsync(id); if (entity == null) return 0; entity.IsDeleted = true; entity.UpdatedateTime = DateTime.UtcNow; int result = await _context.SaveChangesAsync(); return result; }
    }
}
