using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;

namespace FintechApp.Repositories
{
    public class ProviderRequestResponseLogRepository : IProviderRequestResponseLogRepository
    {
        private readonly ApplicationDbContext _context;
        public ProviderRequestResponseLogRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<ProviderRequestResponseLog> Query() => _context.ProviderRequestResponseLogs.AsNoTracking().Where(x => !x.IsDeleted);
        public async Task<List<ProviderRequestResponseLog>> GetAll() => await Query().ToListAsync();
        public async Task<ProviderRequestResponseLog?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.ProviderRequestResponseLogID == id); }
        public async Task<List<ProviderRequestResponseLog>> GetByUserID(int userid) { return await Query().Where(x => x.UserID == userid).ToListAsync(); }
        // Credentials (passwords, tokens, auth keys, PINs, OTPs) and identity numbers are masked
        // before a row is stored - a provider URL carries its auth key in the query string, and this
        // table is read by support staff and kept indefinitely. What is masked is Security:Masking:ProviderLogs.
        private static void MaskForStorage(ProviderRequestResponseLog entity)
        {
            entity.Request = FintechApp.Security.ProviderLogMasking.ForStorage(entity.Request);
            entity.Response = FintechApp.Security.ProviderLogMasking.ForStorage(entity.Response);
        }

        public async Task<int> Insert(ProviderRequestResponseLog entity)
        {
            MaskForStorage(entity);
            await _context.ProviderRequestResponseLogs.AddAsync(entity);
            try
            {
                int result = await _context.SaveChangesAsync();
                return result;
            }
            catch
            {
                // A failed log row must not stay tracked — the scoped context is shared and a
                // poisoned entry would break every later SaveChanges in the same request.
                _context.Entry(entity).State = EntityState.Detached;
                throw;
            }
        }
        public async Task<int> Update(ProviderRequestResponseLog entity) { MaskForStorage(entity); _context.ProviderRequestResponseLogs.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        // Read straight from the table, not the cached list: it decides which providers a re-route
        // may still use, and a stale cache would offer one that has already declined.
        public async Task<HashSet<int>> GetProviderIDsForTransaction(int transactionID)
        {
            if (transactionID <= 0) return new HashSet<int>();
            var ids = await _context.ProviderRequestResponseLogs.AsNoTracking()
                .Where(x => x.TransactionID == transactionID && x.ProviderID > 0)
                .Select(x => x.ProviderID).Distinct().ToListAsync();
            return ids.ToHashSet();
        }
        public async Task<int> Delete(int id) { var entity = await _context.ProviderRequestResponseLogs.FindAsync(id); if (entity == null) return 0; entity.IsDeleted = true; entity.UpdatedateTime = DateTime.UtcNow; int result = await _context.SaveChangesAsync(); return result; }
    }
}
