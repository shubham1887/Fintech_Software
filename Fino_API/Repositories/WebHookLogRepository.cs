using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;

namespace FintechApp.Repositories
{
    public class WebHookLogRepository : IWebHookLogRepository
    {
        private readonly ApplicationDbContext _context;

        public WebHookLogRepository(ApplicationDbContext context)
        {
            _context = context;
        }

        private IQueryable<WebHookLog> Query() =>
            _context.WebHookLogs.AsNoTracking().Where(x => !x.IsDeleted);

        public async Task<List<WebHookLog>> GetAll()
        {
            return await Query().ToListAsync();
        }

        public async Task<WebHookLog?> GetByID(int id)
        {
            return await Query().FirstOrDefaultAsync(x => x.WebHookLogID == id);
        }

        public async Task<int> Insert(WebHookLog entity)
        {
            await _context.WebHookLogs.AddAsync(entity);
            int result = await _context.SaveChangesAsync();
            return result;
        }

        public async Task<int> Update(WebHookLog entity)
        {
            _context.WebHookLogs.Update(entity);
            int result = await _context.SaveChangesAsync();
            return result;
        }

        public async Task<int> Delete(int id)
        {
            var entity = await _context.WebHookLogs.FindAsync(id);
            if (entity == null) return 0;
            entity.IsDeleted = true;
            entity.UpdatedateTime = DateTime.UtcNow;
            int result = await _context.SaveChangesAsync();
            return result;
        }
    }
}
