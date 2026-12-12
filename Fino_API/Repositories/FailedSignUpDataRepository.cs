using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Processing;
using FintechApp.StaticModels;
using Microsoft.EntityFrameworkCore;
namespace FintechApp.Repositories
{
    public class FailedSignUpDataRepository : IFailedSignUpDataRepository
    {
        private readonly ApplicationDbContext _context;
        public FailedSignUpDataRepository(ApplicationDbContext context) { _context = context; }
        private IQueryable<FailedSignUpData> Query() => _context.FailedSignUpDatas.AsNoTracking().Where(x => !x.IsDeleted);
        public async Task<List<FailedSignUpData>> GetAll() => await Query().ToListAsync();
        public async Task<FailedSignUpData?> GetByID(int id) { return await Query().FirstOrDefaultAsync(x => x.FailedSignUpDataID == id); }

        public async Task<int> Insert(FailedSignUpData entity) { await _context.FailedSignUpDatas.AddAsync(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Update(FailedSignUpData entity) { _context.FailedSignUpDatas.Update(entity); int result = await _context.SaveChangesAsync(); return result; }
        public async Task<int> Delete(int id) { var entity = await _context.FailedSignUpDatas.FindAsync(id); if (entity == null) return 0; entity.IsDeleted = true; entity.UpdatedateTime = DateTime.UtcNow; int result = await _context.SaveChangesAsync(); return result; }
    }
}
