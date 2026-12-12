using Fino.EkoApi.Endpoints;
using FintechApp.Helpers;
using Fino.EkoApi.Responses;
using Fino.EkoApi.Services;
using FintechApp.Interfaces.Repositories;
using FintechApp.Interfaces.Services;
using FintechApp.Providers;
using FintechApp.StaticModels;

namespace FintechApp.Services.Eko
{
    public class EkoUpiCashRequest
    {
        public decimal Amount { get; set; }                      // ₹200–₹5,000, multiples of ₹100
        public string CustomerMobile { get; set; } = string.Empty;
        public string Latitude { get; set; } = string.Empty;     // a real, current GPS fix
        public string Longitude { get; set; } = string.Empty;
        public string Through { get; set; } = "APP";
    }

    public interface IEkoUpiCashService
    {
        Task<EkoResult> GenerateQr(EkoUpiCashRequest r, int userID, string ip);
        Task<EkoResult> CheckStatus(int transactionMasterID, int userID, string ip);
    }

    /// <summary>
    /// UPI cash withdrawal: the retailer shows Eko's QR, the customer pays it from their UPI
    /// app, and once Eko reports the payment the retailer hands over the cash and is credited.
    /// A QR on screen means NO money has moved; only a status of tx_status "0" is "paid".
    ///
    /// Booked under the operator named like "UPI Cash Withdrawal" when one exists, otherwise
    /// under AePS cash withdrawal, so it shows in the AePS report either way.
    /// </summary>
    public class EkoUpiCashService : IEkoUpiCashService
    {
        private const int AepsServiceID = 4;
        private const int WithdrawOperatorID = 5;

        private readonly IEkoAccountResolver _accounts;
        private readonly IEkoApiService _eko;
        private readonly IEkoCashInSettler _settler;
        private readonly ITransactionMasterRepository _txns;
        private readonly IOperatorRepository _operators;
        private readonly IUserRepository _users;
        private readonly ISystemDowntimeService _downtime;
        private readonly EkoLog _log;

        public EkoUpiCashService(IEkoAccountResolver accounts, IEkoApiService eko, IEkoCashInSettler settler,
            ITransactionMasterRepository txns, IOperatorRepository operators, IUserRepository users,
            ISystemDowntimeService downtime, IProviderRequestResponseLogRepository logRepo)
        {
            _accounts = accounts;
            _eko = eko;
            _settler = settler;
            _txns = txns;
            _operators = operators;
            _users = users;
            _downtime = downtime;
            _log = new EkoLog(logRepo);
        }

        public async Task<EkoResult> GenerateQr(EkoUpiCashRequest r, int userID, string ip)
        {
            if (r.Amount < 200 || r.Amount > 5000 || r.Amount % 100 != 0)
                return EkoResult.Fail("UPI cash withdrawal is ₹200 to ₹5,000, in multiples of ₹100.");
            if (!double.TryParse(r.Latitude, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lat) ||
                !double.TryParse(r.Longitude, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lng) ||
                (lat == 0 && lng == 0))
                return EkoResult.Fail("A current GPS location is required.");

            string downtime = await _downtime.EnsureOpenForKind(ServiceKinds.AEPS);
            if (!downtime.EqualsIgnoreCase(StatusType.Ok)) return EkoResult.Fail(downtime);

            var account = await _accounts.Any();
            if (account == null) return EkoResult.Fail("No active Eko provider row.");
            string userCode = await _accounts.GetUserCode(userID);
            if (string.IsNullOrWhiteSpace(userCode)) return EkoResult.Fail("This retailer is not onboarded at Eko yet.");
            var user = await _users.GetUserById(userID);
            if (user == null || !user.IsActive) return EkoResult.Fail(Messages.UserMessages.UserNotFound);

            var (serviceID, operatorID) = await Operator();
            var (openFail, txn) = await _settler.Open(userID, serviceID, operatorID, account.Provider.ProviderID, r.Amount,
                string.IsNullOrWhiteSpace(r.CustomerMobile) ? user.MobileNumber : r.CustomerMobile, r.Through, ip,
                $"{r.Latitude},{r.Longitude}", "UPC");
            if (txn == null) return EkoResult.Fail(openFail);

            var args = new Dictionary<string, object?>
            {
                ["user_code"] = userCode,
                ["amount"] = ((long)r.Amount).ToString(),
                ["latitude"] = r.Latitude,
                ["longitude"] = r.Longitude,
            };
            if (!string.IsNullOrWhiteSpace(r.CustomerMobile)) args["customer_mobile"] = r.CustomerMobile;

            var reply = await _eko.Call(EkoEndpoints.UpiCashWithdrawal, args, account.Credentials);
            await _log.Write(account.Provider.ProviderID, userID, txn.TransactionMasterID, serviceID, ip, "EkoUPICash generate", reply);

            var result = EkoResult.From(reply);
            result.TransactionMasterID = txn.TransactionMasterID;

            if (reply.ResponseTypeId == 99012 && !string.IsNullOrWhiteSpace(reply.Tid))
            {
                // QR issued. Keep Eko's tid as the reference — the status call is keyed on it.
                await _txns.UpdateProviderReply(txn.TransactionMasterID, account.Provider.ProviderID, reply.Tid,
                    Trim(reply.Raw), null, null);
                await _txns.UpdateStatus(txn.TransactionMasterID, StatusType.Pending, reply.Tid, "QR shown, awaiting customer payment");
                result.TransactionStatus = StatusType.Pending;
                return result;
            }

            // 99014 / 99015 / 99016, or no tid: no QR was shown, nothing can be paid.
            // A timeout with no tid also means the customer never saw a QR.
            await _settler.Settle(txn.TransactionMasterID, StatusType.Failed, string.Empty,
                string.IsNullOrWhiteSpace(reply.Message) ? "QR could not be generated" : reply.Message, reply.Raw);
            result.TransactionStatus = StatusType.Failed;
            return result;
        }

        public async Task<EkoResult> CheckStatus(int transactionMasterID, int userID, string ip)
        {
            var txn = await _txns.GetByID(transactionMasterID);
            if (txn == null || (userID > 0 && txn.UserID != userID &&
                (await _users.GetUserById(userID))?.UserTypeID is not (UserTypeCode.Admin or UserTypeCode.SupportUser)))
                return EkoResult.Fail(Messages.Common.Message.InvalidRequest);
            if (string.IsNullOrWhiteSpace(txn.ReferenceNo)) return EkoResult.Fail("This withdrawal has no Eko tid (no QR was issued).");

            var account = await _accounts.Any(txn.ProviderID);
            if (account == null) return EkoResult.Fail("The Eko provider row for this transaction is not active.");
            string userCode = await _accounts.GetUserCode(txn.UserID);

            var reply = await _eko.Call(EkoEndpoints.UpiCashWithdrawalStatus, new Dictionary<string, object?>
            {
                ["user_code"] = userCode,
                ["tid"] = txn.ReferenceNo,
            }, account.Credentials);
            await _log.Write(account.Provider.ProviderID, txn.UserID, txn.TransactionMasterID, txn.ServiceID, ip, "EkoUPICash status", reply);

            // Compare tx_status to the STRING "0"; anything else is not paid.
            string status = reply.ResponseTypeId == 99013 && reply.TxStatus == "0" ? StatusType.Success
                          : reply.ResponseTypeId == 99018 || reply.TxStatus == "1" ? StatusType.Failed
                          : StatusType.Pending;
            if (txn.Status.EqualsIgnoreCase(StatusType.Pending))
                await _settler.Settle(txn.TransactionMasterID, status,
                    status == StatusType.Success && !string.IsNullOrWhiteSpace(reply.BankRef) ? reply.BankRef : txn.ReferenceNo,
                    reply.Message, reply.Raw);

            var result = EkoResult.From(reply);
            result.TransactionMasterID = txn.TransactionMasterID;
            result.TransactionStatus = (await _txns.GetByID(transactionMasterID))?.Status ?? status;
            return result;
        }

        private async Task<(int serviceID, int operatorID)> Operator()
        {
            var ops = await _operators.GetAllOperators();
            var upi = ops.FirstOrDefault(o => o.IsActive &&
                o.OperatorName.Contains("upi", StringComparison.OrdinalIgnoreCase) &&
                (o.OperatorName.Contains("cash", StringComparison.OrdinalIgnoreCase) ||
                 o.OperatorName.Contains("withdraw", StringComparison.OrdinalIgnoreCase)));
            return upi != null ? (upi.ServiceID, upi.OperatorID) : (AepsServiceID, WithdrawOperatorID);
        }

        private static string Trim(string s) => string.IsNullOrEmpty(s) || s.Length <= 4000 ? s ?? string.Empty : s[..4000];
    }
}
