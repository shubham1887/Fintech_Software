using FintechApp.Entities;
using FintechApp.Requests.FundTransaction;

namespace FintechApp.Interfaces.Repositories
{
    public interface IFundTransactionRepository
    {
        Task<List<FundTransaction>> GetAllFundTransactions();
        /// <summary>The same rows as GetAllFundTransactions, limited IN SQL to TransactionDOC in [from, toExclusive).</summary>
        Task<List<FundTransaction>> GetByDocRange(DateTime from, DateTime toExclusive);
        /// <summary>A user's own wallet-to-wallet legs (sender = receiver, sender &gt; 0) from <paramref name="from"/> onwards.</summary>
        Task<List<FundTransaction>> GetSelfLegsFrom(DateTime from);
        /// <summary>The rows of GetAllFundTransactions whose id is in <paramref name="ids"/>.</summary>
        Task<List<FundTransaction>> GetByIds(IReadOnlyCollection<int> ids);
        Task<FundTransaction?> GetFundTransactionById(int fundTransactionId);
        Task<List<FundTransaction>> GetFundTransactions(GetFundTransactionRequest request);
        Task<int> Insert(FundTransaction fundTransaction);
        Task<int> Update(FundTransaction fundTransaction);
        Task<int> Delete(FundTransaction fundTransaction);
        Task<int> GetPendingRequestCount(int requestToId);
        Task<int> GetPendingReverseRequestCount(int requestToId);
        /// <summary>Undecided requests of the given types that this user raised (they are the receiver).</summary>
        Task<int> GetPendingRaisedCount(int receiverId, string status, params string[] types);
    }
}