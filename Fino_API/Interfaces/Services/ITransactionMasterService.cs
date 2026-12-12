using FintechApp.Requests.TransactionMaster;
using FintechApp.Responses.TransactionMaster;

namespace FintechApp.Interfaces.Services
{
    public interface ITransactionMasterService
    {
        Task<List<TransactionResponse>> GetAll(GetTransactionRequest request);

        /// <summary>Admin GST report: a calendar month's successful transactions summed per user (whole month, no row limit).</summary>
        Task<List<FintechApp.Interfaces.Repositories.GstAdminUserRow>> GstAdminByUser(int userId, int year, int month);
        Task<TransactionResponse?> GetByID(int transactionMasterID);
        Task<string> Create(CreateTransactionRequest request);
        Task<string> UpdateStatus(UpdateTransactionStatusRequest request);
    }
}
