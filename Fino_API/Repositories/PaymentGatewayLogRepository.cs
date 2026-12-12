using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;

namespace FintechApp.Repositories
{
    public class PaymentGatewayLogRepository : IPaymentGatewayLogRepository
    {
        private readonly ApplicationDbContext _context;
        public PaymentGatewayLogRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<PaymentGatewayLog> Query() => _context.PaymentGatewayLogs.AsNoTracking().Where(x => !x.IsDeleted);
        public async Task<List<PaymentGatewayLog>> GetAll() => await Query().ToListAsync();
        public async Task<PaymentGatewayLog?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.ID == id); }
        public async Task<List<PaymentGatewayLog>> GetByUserID(int userid) { return await Query().Where(x => x.UserID == userid).ToListAsync(); }
        public async Task<int> Insert(PaymentGatewayLog entity) { await _context.PaymentGatewayLogs.AddAsync(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Update(PaymentGatewayLog entity) { _context.PaymentGatewayLogs.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Delete(int id) { var entity = await _context.PaymentGatewayLogs.FindAsync(id); if (entity == null) return 0; entity.IsDeleted = true; entity.UpdatedateTime = DateTime.UtcNow; int result = await _context.SaveChangesAsync(); return result; }
    }
}
