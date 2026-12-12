using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;
namespace FintechApp.Repositories
{
    public class DeviceWiseFailLoginHistoryRepository : IDeviceWiseFailLoginHistoryRepository
    {
        private readonly ApplicationDbContext _context;
        public DeviceWiseFailLoginHistoryRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<DeviceWiseFailLoginHistory> Query() => _context.DeviceWiseFailLoginHistorys.AsNoTracking();
        public async Task<List<DeviceWiseFailLoginHistory>> GetAll() => await Query().ToListAsync();
        public async Task<DeviceWiseFailLoginHistory?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.DeviceWiseFailLoginHistoryID == id); }

        public async Task<int> Insert(DeviceWiseFailLoginHistory entity) { await _context.DeviceWiseFailLoginHistorys.AddAsync(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Update(DeviceWiseFailLoginHistory entity) { _context.DeviceWiseFailLoginHistorys.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Delete(int id) { var entity = await _context.DeviceWiseFailLoginHistorys.FindAsync(id); if (entity == null) return 0; _context.DeviceWiseFailLoginHistorys.Remove(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> GetTodayFailCount(string userName, string deviceId)
        {
            return await Query().CountAsync(x => x.UserName == userName && x.DeviceID == deviceId);
        }
    }
}
