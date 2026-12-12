using Fino.EkoApi.Endpoints;
using Fino.EkoApi.Services;
using FintechApp.Interfaces.Repositories;
using FintechApp.Providers;

namespace FintechApp.Services.Eko
{
    public class EkoLookupRequest
    {
        public string Category { get; set; } = string.Empty;
        public string Location { get; set; } = string.Empty;
        public string OperatorID { get; set; } = string.Empty;
        public string CustomerMobile { get; set; } = string.Empty;
        public string PhoneOperatorCode { get; set; } = string.Empty;
        public string CircleID { get; set; } = string.Empty;
        public string Ifsc { get; set; } = string.Empty;
        public string BankCode { get; set; } = string.Empty;
    }

    public class EkoAdminRequest
    {
        public int UserID { get; set; }                 // the retailer acted on (0 = the account itself)
        public int ProviderID { get; set; }             // which Eko row (0 = first active)
        public string UserCode { get; set; } = string.Empty;
        public string ServiceCode { get; set; } = string.Empty;
        public string Tid { get; set; } = string.Empty;
        public string ClientRefID { get; set; } = string.Empty;
        public string ProviderRequestID { get; set; } = string.Empty; // ours; turned into Eko's client_ref_id
        public string Otp { get; set; } = string.Empty;
        public string OtpRefID { get; set; } = string.Empty;
        public int BankID { get; set; }
        public string Ifsc { get; set; } = string.Empty;
        public string Account { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        public long RecipientID { get; set; }
        public int PaymentMode { get; set; } = 5;       // 4 NEFT, 5 IMPS, 13 RTGS
    }

    public interface IEkoUtilityService
    {
        // Reads any transacting user may make (BBPS catalogue, bank lists).
        Task<EkoResult> Lookup(string slug, EkoLookupRequest r, int userID, string ip);

        // Admin.
        Task<EkoResult> MapUserCode(EkoAdminRequest r, int adminID);
        Task<EkoResult> ActivateService(EkoAdminRequest r, int adminID, string ip, bool activate);
        Task<EkoResult> GetUserServices(EkoAdminRequest r, int adminID, string ip);
        Task<EkoResult> GetAllServices(EkoAdminRequest r, int adminID, string ip);
        Task<EkoResult> WalletBalance(EkoAdminRequest r, int adminID, string ip);
        Task<EkoResult> TransactionInquiry(EkoAdminRequest r, int adminID, string ip);
        Task<EkoResult> RefundOtp(EkoAdminRequest r, int adminID, string ip);
        Task<EkoResult> Refund(EkoAdminRequest r, int adminID, string ip);
        Task<EkoResult> AddSettlementAccount(EkoAdminRequest r, int adminID, string ip);
        Task<EkoResult> GetSettlementAccounts(EkoAdminRequest r, int adminID, string ip);
        Task<EkoResult> InitiateSettlement(EkoAdminRequest r, int adminID, string ip);
    }

    /// <summary>
    /// Eko's catalogue reads and the admin-side utilities: service activation per agent, wallet
    /// balance, transaction inquiry and the DMT refund (which needs the customer's OTP), plus
    /// AePS fund settlement. Settlement is admin-only on purpose: this platform already credits
    /// the retailer's own AePS wallet on every withdrawal, so a retailer settling the same money
    /// out of Eko as well would be paid twice.
    /// </summary>
    public class EkoUtilityService : IEkoUtilityService
    {
        private static readonly HashSet<string> RetailerReads = new(StringComparer.OrdinalIgnoreCase)
        {
            EkoEndpoints.BbpsCategories, EkoEndpoints.BbpsLocations, EkoEndpoints.BbpsOperators,
            EkoEndpoints.BbpsOperatorParameters, EkoEndpoints.BbpsDistrictDiscome, EkoEndpoints.BbpsOperatorCircle,
            EkoEndpoints.BbpsRechargePlans, EkoEndpoints.GetBanks, EkoEndpoints.GetBankDetails, EkoEndpoints.GetIfscDetails,
        };

        private readonly IEkoAccountResolver _accounts;
        private readonly IEkoApiService _eko;
        private readonly EkoLog _log;

        public EkoUtilityService(IEkoAccountResolver accounts, IEkoApiService eko, IProviderRequestResponseLogRepository logRepo)
        {
            _accounts = accounts;
            _eko = eko;
            _log = new EkoLog(logRepo);
        }

        private async Task<EkoResult> Run(int providerID, int actingUser, string ip, string slug, Dictionary<string, object?> args)
        {
            var account = await _accounts.Any(providerID);
            if (account == null) return EkoResult.Fail("No active Eko provider row.");
            var reply = await _eko.Call(slug, args, account.Credentials);
            await _log.Write(account.Provider.ProviderID, actingUser, 0, 0, ip, "Eko " + slug, reply);
            return EkoResult.From(reply);
        }

        public Task<EkoResult> Lookup(string slug, EkoLookupRequest r, int userID, string ip)
        {
            if (!RetailerReads.Contains(slug)) return Task.FromResult(EkoResult.Fail("Unknown lookup."));
            var args = new Dictionary<string, object?>();
            void Add(string k, string v) { if (!string.IsNullOrWhiteSpace(v)) args[k] = v.Trim(); }
            Add("category", r.Category);
            Add("location", r.Location);
            Add("operator_id", r.OperatorID);
            Add("customer_mobile", r.CustomerMobile);
            Add("phone_operator_code", r.PhoneOperatorCode);
            Add("circleid", r.CircleID);
            Add("ifsc", r.Ifsc);
            Add("bank_code", r.BankCode);
            return Run(0, userID, ip, slug, args);
        }

        public async Task<EkoResult> MapUserCode(EkoAdminRequest r, int adminID)
        {
            if (r.UserID <= 0 || string.IsNullOrWhiteSpace(r.UserCode)) return EkoResult.Fail("UserID and UserCode are required.");
            var account = await _accounts.Any(r.ProviderID);
            if (account == null) return EkoResult.Fail("No active Eko provider row.");
            await _accounts.SetUserCode(r.UserID, account.Provider.ProviderID, r.UserCode);
            return new EkoResult { Success = true, Status = 0, Message = "Eko user code saved." };
        }

        private async Task<string> CodeFor(EkoAdminRequest r) =>
            !string.IsNullOrWhiteSpace(r.UserCode) ? r.UserCode.Trim() : await _accounts.GetUserCode(r.UserID);

        public async Task<EkoResult> ActivateService(EkoAdminRequest r, int adminID, string ip, bool activate)
        {
            string code = await CodeFor(r);
            if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(r.ServiceCode))
                return EkoResult.Fail("User code and service code are required.");
            return await Run(r.ProviderID, adminID, ip,
                activate ? EkoEndpoints.ActivateUserService : EkoEndpoints.DeactivateUserService,
                new() { ["user_code"] = code, ["service_code"] = r.ServiceCode.Trim() });
        }

        public async Task<EkoResult> GetUserServices(EkoAdminRequest r, int adminID, string ip)
        {
            var args = new Dictionary<string, object?>();
            string code = await CodeFor(r);
            if (!string.IsNullOrWhiteSpace(code)) args["user_code"] = code;
            return await Run(r.ProviderID, adminID, ip, EkoEndpoints.GetUserServices, args);
        }

        public Task<EkoResult> GetAllServices(EkoAdminRequest r, int adminID, string ip) =>
            Run(r.ProviderID, adminID, ip, EkoEndpoints.GetAllServices, new());

        public async Task<EkoResult> WalletBalance(EkoAdminRequest r, int adminID, string ip)
        {
            var account = await _accounts.Any(r.ProviderID);
            if (account == null) return EkoResult.Fail("No active Eko provider row.");
            return await Run(account.Provider.ProviderID, adminID, ip, EkoEndpoints.GetWalletBalance, new()
            {
                ["customer_id"] = account.Credentials.InitiatorId,
                ["customer_id_type"] = "mobile_number",
            });
        }

        public Task<EkoResult> TransactionInquiry(EkoAdminRequest r, int adminID, string ip)
        {
            var args = new Dictionary<string, object?>();
            if (!string.IsNullOrWhiteSpace(r.Tid)) args["tid"] = r.Tid.Trim();
            else if (!string.IsNullOrWhiteSpace(r.ClientRefID)) args["client_ref_id"] = r.ClientRefID.Trim();
            else if (!string.IsNullOrWhiteSpace(r.ProviderRequestID)) args["client_ref_id"] = EkoProviderResolver.ClientRef(r.ProviderRequestID);
            else return Task.FromResult(EkoResult.Fail("Give Eko's tid, a client_ref_id or our ProviderRequestID."));
            return Run(r.ProviderID, adminID, ip, EkoEndpoints.TransactionInquiry, args);
        }

        public Task<EkoResult> RefundOtp(EkoAdminRequest r, int adminID, string ip) =>
            string.IsNullOrWhiteSpace(r.Tid)
                ? Task.FromResult(EkoResult.Fail("Eko tid is required."))
                : Run(r.ProviderID, adminID, ip, EkoEndpoints.GetRefundOtp, new() { ["tid"] = r.Tid.Trim() });

        /// <summary>
        /// Returns a "refund pending" (tx_status 3) DMT transfer's money to the Eko wallet. Our own
        /// transaction is NOT touched here: the next status check reads tx_status 4 (refunded) and
        /// the normal pipeline refunds the retailer exactly once.
        /// </summary>
        public Task<EkoResult> Refund(EkoAdminRequest r, int adminID, string ip)
        {
            if (string.IsNullOrWhiteSpace(r.Tid) || string.IsNullOrWhiteSpace(r.Otp))
                return Task.FromResult(EkoResult.Fail("Eko tid and the customer's OTP are required."));
            var args = new Dictionary<string, object?>
            {
                ["tid"] = r.Tid.Trim(),
                ["otp"] = long.TryParse(r.Otp, out var o) ? o : r.Otp,
                ["state"] = 1,
            };
            if (!string.IsNullOrWhiteSpace(r.OtpRefID)) args["otp_ref_id"] = r.OtpRefID;
            if (!string.IsNullOrWhiteSpace(r.ServiceCode) && int.TryParse(r.ServiceCode, out var sc)) args["service_code"] = sc;
            return Run(r.ProviderID, adminID, ip, EkoEndpoints.InitiateRefund, args);
        }

        public async Task<EkoResult> AddSettlementAccount(EkoAdminRequest r, int adminID, string ip)
        {
            string code = await CodeFor(r);
            if (string.IsNullOrWhiteSpace(code)) return EkoResult.Fail("User code is required.");
            return await Run(r.ProviderID, adminID, ip, EkoEndpoints.AepsAddSettlementAccount, new()
            {
                ["user_code"] = code, ["bank_id"] = r.BankID, ["ifsc"] = r.Ifsc, ["account"] = r.Account, ["service_code"] = 39
            });
        }

        public async Task<EkoResult> GetSettlementAccounts(EkoAdminRequest r, int adminID, string ip)
        {
            string code = await CodeFor(r);
            if (string.IsNullOrWhiteSpace(code)) return EkoResult.Fail("User code is required.");
            return await Run(r.ProviderID, adminID, ip, EkoEndpoints.AepsGetSettlementAccounts, new() { ["user_code"] = code });
        }

        public async Task<EkoResult> InitiateSettlement(EkoAdminRequest r, int adminID, string ip)
        {
            string code = await CodeFor(r);
            if (string.IsNullOrWhiteSpace(code) || r.Amount <= 0 || r.RecipientID <= 0)
                return EkoResult.Fail("User code, amount and settlement recipient are required.");
            if (r.PaymentMode is not (4 or 5 or 13)) return EkoResult.Fail("Payment mode must be 4 (NEFT), 5 (IMPS) or 13 (RTGS).");
            return await Run(r.ProviderID, adminID, ip, EkoEndpoints.AepsInitiateSettlement, new()
            {
                ["user_code"] = code, ["amount"] = (long)r.Amount, ["recipient_id"] = r.RecipientID, ["payment_mode"] = r.PaymentMode
            });
        }
    }
}
