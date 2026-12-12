using FintechApp.Entities;
namespace FintechApp.Interfaces.Repositories
{
    public interface IUserServiceChargeRepository
    {
        Task<List<UserServiceCharge>> GetAll();
        Task<List<UserServiceCharge>> GetByUserID(int userId);
        /// <summary>Charges dated on <paramref name="day"/> (one user's when <paramref name="userId"/> &gt; 0), read from SQL rather than the cached table.</summary>
        Task<List<UserServiceCharge>> GetForDay(DateTime day, int userId = 0);
        Task<UserServiceCharge?> GetByID(int id);
        Task<int> Insert(UserServiceCharge entity);
        Task<int> Update(UserServiceCharge entity);
        Task<int> Delete(int id);
    }
}
