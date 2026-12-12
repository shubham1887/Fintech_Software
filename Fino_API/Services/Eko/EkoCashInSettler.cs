using FintechApp.Entities;
using FintechApp.Helpers;
using FintechApp.Interfaces.Repositories;
using FintechApp.Interfaces.Services;
using FintechApp.Requests.AccountProcessing;
using FintechApp.StaticModels;

namespace FintechApp.Services.Eko
{
    /// <summary>
    /// Records and settles a CASH-IN transaction (AePS cash withdrawal, UPI cash withdrawal): the
    /// customer takes cash from the retailer's counter and the retailer's wallet is credited.
    ///
    /// The settlement engine was written for money-OUT services, where the wallet is debited at
    /// initiation and Success only finalises the status. A cash-in service is the other way
    /// round, so the credit happens here — once, on success — and then the usual
    /// SuccessTransaction runs so tax stamping, ledger events and the SMS fire as for anything
    /// else. Nothing is posted before success, which is why a failure only needs a status change
    /// (RefundTransaction skips the wallet for cash-in services anyway).
    /// </summary>
    public interface IEkoCashInSettler
    {
        Task<(string failure, TransactionMaster? txn)> Open(int userID, int serviceID, int operatorID, int providerID,
            decimal amount, string consumerNumber, string through, string ip, string location, string prefix);

        /// <summary>Apply an outcome. Idempotent: a transaction that is no longer PENDING is left alone.</summary>
        Task<string> Settle(int transactionMasterID, string status, string reference, string message, string rawResponse);
    }

    public class EkoCashInSettler : IEkoCashInSettler
    {
        // One settlement at a time per process: two status checks for the same withdrawal must
        // never both see PENDING and both credit the wallet.
        private static readonly SemaphoreSlim Gate = new(1, 1);

        private readonly ITransactionMasterRepository _txns;
        private readonly IAccountProcessingService _account;
        private readonly IAccountCoreProcessingService _core;
        private readonly ISlabCommissionResolver _commission;
        private readonly IServiceWalletResolver _wallets;
        private readonly IUserWalletMasterRepository _walletRepo;
        private readonly Logger _logger = new();

        public EkoCashInSettler(ITransactionMasterRepository txns, IAccountProcessingService account,
            IAccountCoreProcessingService core, ISlabCommissionResolver commission, IServiceWalletResolver wallets,
            IUserWalletMasterRepository walletRepo)
        {
            _txns = txns;
            _account = account;
            _core = core;
            _commission = commission;
            _wallets = wallets;
            _walletRepo = walletRepo;
        }

        public async Task<(string failure, TransactionMaster? txn)> Open(int userID, int serviceID, int operatorID, int providerID,
            decimal amount, string consumerNumber, string through, string ip, string location, string prefix)
        {
            var comm = await _commission.Resolve(userID, serviceID, operatorID, amount);
            if (comm.IsBlocked) return (comm.BlockedReason, null);

            int walletID = await _wallets.Resolve(serviceID, (int)WalletCode.AEPS);
            var wallet = (await _walletRepo.GetByUserID(userID)).FirstOrDefault(w => w.WalletID == walletID);
            if (wallet == null) return (Messages.Wallet.Message.NotFound, null);

            DateTime now = DateTime.Now;
            var txn = new TransactionMaster
            {
                UserID = userID,
                ServiceID = serviceID,
                OperatorID = operatorID,
                WalletID = walletID,
                ProviderID = providerID,
                ConsumerNumber = consumerNumber,
                Amount = amount,
                DebitAmount = 0m,
                OpeningBalance = wallet.Balance,
                ClosingBalance = wallet.Balance,
                Status = StatusType.Pending,
                Description = "Initiated",
                ProviderRequestID = $"{prefix}{userID}{Guid.NewGuid():N}"[..30],
                Through = string.IsNullOrWhiteSpace(through) ? "APP" : through,
                IPAddress = ip ?? string.Empty,
                RetailerCommission = comm.RetailerComm,
                DistributerCommission = comm.DistributorComm,
                SuperDistributerCommission = comm.SuperDistributorComm,
                DistributerUserID = comm.DistributorUserID,
                SuperDistributerUserID = comm.SuperDistributorUserID,
                RetailerCommissionFunderID = comm.RetailerFunderID,
                DistributerCommissionFunderID = comm.DistributorFunderID,
                SuperDistributerCommissionFunderID = comm.SuperDistributorFunderID,
                NetCommission = comm.RetailerComm,
                AdminCommission = 0m,
                Location = location ?? string.Empty,
                DateTime = now,
                UpdatedateTime = now,
                IsDeleted = false
            };
            await _txns.Insert(txn);
            return txn.TransactionMasterID > 0 ? (StatusType.Ok, txn) : (Messages.Common.Message.ExceptionOccured, null);
        }

        public async Task<string> Settle(int transactionMasterID, string status, string reference, string message, string rawResponse)
        {
            await Gate.WaitAsync();
            try
            {
                var txn = await _txns.GetByID(transactionMasterID);
                if (txn == null) return Messages.Common.Message.InvalidRequest;
                if (!string.Equals(txn.Status, StatusType.Pending, StringComparison.OrdinalIgnoreCase))
                    return StatusType.Ok;   // already settled — never twice

                if (!string.IsNullOrWhiteSpace(rawResponse) || !string.IsNullOrWhiteSpace(reference))
                    await _txns.UpdateProviderReply(transactionMasterID, txn.ProviderID, reference ?? string.Empty,
                        (rawResponse ?? string.Empty).Length > 4000 ? rawResponse![..4000] : rawResponse ?? string.Empty, null, null);

                if (status == StatusType.Success)
                {
                    // 1. The principal: the cash the retailer handed over comes back into the wallet.
                    int credited = await _account.CreditBalance(new AccountPostingRequest
                    {
                        UserID = txn.UserID,
                        WalletID = txn.WalletID,
                        AmountWithCommission = txn.Amount,
                        Amount = txn.Amount,
                        ConsumerNumber = txn.ConsumerNumber,
                        CommissionCreditDebit = CommissionCreditDebitType.None,
                        DOCType = DOCTypeConstants.Recharge,
                        AssignedUserID = txn.UserID,
                        ServiceID = txn.ServiceID,
                        OperatorID = txn.OperatorID,
                        TransactionDescription = "Cash withdrawal credit",
                        ReferenceID = txn.TransactionMasterID,
                    });
                    if (credited <= 0)
                    {
                        // Leave it PENDING: the customer has the cash and the retailer is owed it.
                        // An admin settles it once the wallet problem is fixed.
                        _logger.Write(new Exception($"Cash-in credit failed for transaction {transactionMasterID}; left PENDING."));
                        return "Withdrawal succeeded but the wallet could not be credited — the transaction is held for the admin.";
                    }

                    // 2. The chain commissions, now that there is something to pay them on.
                    await _core.PostInitiationCommissions(transactionMasterID);
                    // 3. Status, tax stamp, ledger events, SMS — the single settlement choke point.
                    await _core.SuccessTransaction(transactionMasterID, reference ?? string.Empty, message ?? "Success");
                    return StatusType.Ok;
                }

                if (status == StatusType.Failed)
                {
                    // Nothing was credited and no commission was posted, so a status change is all.
                    await _txns.UpdateStatus(transactionMasterID, StatusType.Failed, reference ?? string.Empty,
                        string.IsNullOrWhiteSpace(message) ? "Failed" : message);
                    return StatusType.Ok;
                }

                await _txns.UpdateStatus(transactionMasterID, StatusType.Pending, reference ?? string.Empty,
                    string.IsNullOrWhiteSpace(message) ? "Awaiting confirmation" : message);
                return StatusType.Ok;
            }
            catch (Exception ex)
            {
                _logger.Write(ex);
                return Messages.Common.Message.ExceptionOccured;
            }
            finally
            {
                Gate.Release();
            }
        }
    }
}
