using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;

namespace FintechApp.Repositories
{
    public class InvoiceNumberHistoryRepository : IInvoiceNumberHistoryRepository
    {
        private readonly ApplicationDbContext _context;
        public InvoiceNumberHistoryRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<InvoiceNumberHistory> Query() => _context.InvoiceNumberHistories.AsNoTracking();
        public async Task<List<InvoiceNumberHistory>> GetAll() => await Query().ToListAsync();
        public async Task<InvoiceNumberHistory?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.InvoiceNumberHistoryID == id); }
        public async Task<List<InvoiceNumberHistory>> GetByUserID(int userid) { return await Query().Where(x => x.UserID == userid).ToListAsync(); }
        public async Task<int> Insert(InvoiceNumberHistory entity) { await _context.InvoiceNumberHistories.AddAsync(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Update(InvoiceNumberHistory entity) { _context.InvoiceNumberHistories.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Delete(int id) { var entity = await _context.InvoiceNumberHistories.FindAsync(id); if (entity == null) return 0; _context.InvoiceNumberHistories.Remove(entity); int result = await _context.SaveChangesAsync(); return result; }
    }
}
