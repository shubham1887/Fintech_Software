using Fino.EkoApi.Endpoints;
using FintechApp.Helpers;
using Fino.EkoApi.Responses;
using Fino.EkoApi.Security;
using Fino.EkoApi.Services;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Interfaces.Services;
using FintechApp.Providers;
using FintechApp.StaticModels;

namespace FintechApp.Services.Eko
{
    public class EkoAepsRequest
    {
        // Agent onboarding (Onboard User + Activate AePS)
        public string PanNumber { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string Dob { get; set; } = string.Empty;          // YYYY-MM-DD
        public string ShopName { get; set; } = string.Empty;
        public EkoAddress Address { get; set; } = new();
        public EkoAddress AddressAsPerProof { get; set; } = new();
        public string ModelName { get; set; } = string.Empty;     // biometric device model
        public string DeviceNumber { get; set; } = string.Empty;  // device serial
        public string SettlementAccount { get; set; } = string.Empty;
        public string SettlementIfsc { get; set; } = string.Empty;
        public string ShopType { get; set; } = string.Empty;      // from GetShopTypes
        public string PanCardBase64 { get; set; } = string.Empty; // JPEG/JPG/PDF, max 1 MB each
        public string AadhaarFrontBase64 { get; set; } = string.Empty;
        public string AadhaarBackBase64 { get; set; } = string.Empty;
        public string FileType { get; set; } = "image/jpeg";

        // eKYC / transactions
        public string Aadhaar { get; set; } = string.Empty;       // plain 12 digits — encrypted here, never stored
        public string PidData { get; set; } = string.Empty;
        public string BankCode { get; set; } = string.Empty;      // Eko bank code (HDFC, SBIN …)
        public string CustomerMobile { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        public string Otp { get; set; } = string.Empty;
        public string OtpRefID { get; set; } = string.Empty;
        public string ReferenceTid { get; set; } = string.Empty;
        public string TxnOtpRequestID { get; set; } = string.Empty; // fp_transaction_id, above ₹5,000
        public string Latitude { get; set; } = string.Empty;
        public string Longitude { get; set; } = string.Empty;
        public string Through { get; set; } = "APP";

        public string LatLong => $"{Latitude},{Longitude}";
    }

    public interface IEkoAepsService
    {
        Task<EkoResult> OnboardAgent(EkoAepsRequest r, int userID, string ip);
        Task<EkoResult> GetShopTypes(int userID, string ip);
        Task<EkoResult> GetStates(int userID, string ip);
        Task<EkoResult> Activate(EkoAepsRequest r, int userID, string ip);
        Task<EkoResult> KycSendOtp(EkoAepsRequest r, int userID, string ip);
        Task<EkoResult> KycVerifyOtp(EkoAepsRequest r, int userID, string ip);
        Task<EkoResult> KycBiometric(EkoAepsRequest r, int userID, string ip);
        Task<EkoResult> DailyAuth(EkoAepsRequest r, int userID, string ip);
        Task<EkoResult> CashWithdrawalOtp(EkoAepsRequest r, int userID, string ip);
        Task<EkoResult> CashWithdrawal(EkoAepsRequest r, int userID, string ip);
        Task<EkoResult> BalanceEnquiry(EkoAepsRequest r, int userID, string ip);
        Task<EkoResult> MiniStatement(EkoAepsRequest r, int userID, string ip);
        Task<EkoResult> CheckStatus(int transactionMasterID, int userID, string ip);
    }

    /// <summary>
    /// AePS through Eko's Fingpay rail. Agent setup (once): Onboard → Activate → eKYC OTP →
    /// verify → biometric eKYC. Then Daily KYC once a calendar day, and transactions.
    ///
    /// Aadhaar numbers arrive in plain digits, are RSA-encrypted with Fingpay's key from the
    /// "Eko" AEPS Setting row the moment they arrive, and are never written anywhere; logs carry
    /// the masked form only.
    /// </summary>
    public class EkoAepsService : IEkoAepsService
    {
        private const int AepsServiceID = 4;
        private const int WithdrawOperatorID = 5;
        private const int BalanceOperatorID = 4;
        private const int MiniStatementOperatorID = 9;

        private readonly IEkoAccountResolver _accounts;
        private readonly IEkoApiService _eko;
        private readonly IEkoCashInSettler _settler;
        private readonly IUserRepository _users;
        private readonly ITransactionMasterRepository _txns;
        private readonly IDailyAuthenticationMasterRepository _dailyAuth;
        private readonly ISystemDowntimeService _downtime;
        private readonly IUserServiceAccessService _access;
        private readonly EkoLog _log;

        public EkoAepsService(IEkoAccountResolver accounts, IEkoApiService eko, IEkoCashInSettler settler,
            IUserRepository users, ITransactionMasterRepository txns, IDailyAuthenticationMasterRepository dailyAuth,
            ISystemDowntimeService downtime, IUserServiceAccessService access, IProviderRequestResponseLogRepository logRepo)
        {
            _accounts = accounts;
            _eko = eko;
            _settler = settler;
            _users = users;
            _txns = txns;
            _dailyAuth = dailyAuth;
            _downtime = downtime;
            _access = access;
            _log = new EkoLog(logRepo);
        }

        private const string NotActive = "Eko AePS is not active. Add an active AEPS Setting named 'Eko …' with the Fingpay public key.";

        // ---- plumbing ------------------------------------------------------------

        private sealed record Ctx(EkoAccount Account, UserMaster User, string UserCode);

        private async Task<(string fail, Ctx? ctx)> Context(int userID, bool needUserCode = true)
        {
            var account = await _accounts.ForAeps();
            if (account == null) return (NotActive, null);
            var user = await _users.GetUserById(userID);
            if (user == null) return (Messages.UserMessages.UserNotFound, null);
            if (!user.IsActive) return (Messages.Common.Message.AccountInactive, null);
            string code = await _accounts.GetUserCode(userID);
            if (needUserCode && string.IsNullOrWhiteSpace(code))
                return ("This retailer is not onboarded at Eko yet — run AePS onboarding first.", null);
            return (StatusType.Ok, new Ctx(account, user, code));
        }

        private async Task<EkoResponse> Send(Ctx c, string slug, Dictionary<string, object?> args, int userID, string ip,
            int txnID = 0, IReadOnlyList<EkoFile>? files = null)
        {
            if (!string.IsNullOrWhiteSpace(c.UserCode) && !args.ContainsKey("user_code")) args["user_code"] = c.UserCode;
            var reply = await _eko.Call(slug, args, c.Account.Credentials, files);
            await _log.Write(c.Account.Provider.ProviderID, userID, txnID, AepsServiceID, ip, "EkoAEPS " + slug, reply);
            return reply;
        }

        /// <summary>Encrypts the Aadhaar for the Fingpay calls; returns (cipher, error).</summary>
        private static (string, string) Cipher(Ctx c, string aadhaar) =>
            EkoAadhaar.Encrypt(aadhaar, c.Account.Credentials.AadhaarPublicKey);

        // ---- onboarding ----------------------------------------------------------

        public async Task<EkoResult> OnboardAgent(EkoAepsRequest r, int userID, string ip)
        {
            var (fail, c) = await Context(userID, needUserCode: false);
            if (c == null) return EkoResult.Fail(fail);
            if (!string.IsNullOrWhiteSpace(c.UserCode))
                return new EkoResult { Success = true, Message = "Already onboarded at Eko.", Status = 0 };

            string full = string.IsNullOrWhiteSpace(c.User.PersonName) ? c.User.FirmName ?? string.Empty : c.User.PersonName;
            var parts = full.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            var reply = await Send(c, EkoEndpoints.OnboardUser, new Dictionary<string, object?>
            {
                ["mobile"] = c.User.MobileNumber,
                ["first_name"] = parts.ElementAtOrDefault(0) ?? full,
                ["last_name"] = parts.ElementAtOrDefault(1) ?? ".",
                ["pan_number"] = string.IsNullOrWhiteSpace(r.PanNumber) ? c.User.PANNo : r.PanNumber,
                ["email"] = string.IsNullOrWhiteSpace(r.Email) ? c.User.EmailID : r.Email,
                ["residence_address"] = r.Address.ForSender(),
                ["dob"] = r.Dob,
                ["shop_name"] = string.IsNullOrWhiteSpace(r.ShopName) ? c.User.FirmName : r.ShopName,
            }, userID, ip);

            // A mobile already on Eko (status 17 "wallet already exists") still returns its code.
            string code = reply.Str("user_code");
            if (!string.IsNullOrWhiteSpace(code))
                await _accounts.SetUserCode(userID, c.Account.Provider.ProviderID, code);
            return EkoResult.From(reply);
        }

        public async Task<EkoResult> GetShopTypes(int userID, string ip)
        {
            var (fail, c) = await Context(userID, needUserCode: false);
            if (c == null) return EkoResult.Fail(fail);
            return EkoResult.From(await Send(c, EkoEndpoints.AepsShopTypes, new(), userID, ip));
        }

        public async Task<EkoResult> GetStates(int userID, string ip)
        {
            var (fail, c) = await Context(userID, needUserCode: false);
            if (c == null) return EkoResult.Fail(fail);
            return EkoResult.From(await Send(c, EkoEndpoints.AepsStates, new(), userID, ip));
        }

        public async Task<EkoResult> Activate(EkoAepsRequest r, int userID, string ip)
        {
            var (fail, c) = await Context(userID);
            if (c == null) return EkoResult.Fail(fail);

            var files = new List<EkoFile>();
            foreach (var (field, b64) in new[] { ("pan_card", r.PanCardBase64), ("aadhar_front", r.AadhaarFrontBase64), ("aadhar_back", r.AadhaarBackBase64) })
            {
                if (string.IsNullOrWhiteSpace(b64)) return EkoResult.Fail($"{field} document is required.");
                byte[] bytes;
                try { bytes = Convert.FromBase64String(b64.Contains(',') ? b64[(b64.IndexOf(',') + 1)..] : b64); }
                catch { return EkoResult.Fail($"{field} is not valid Base64."); }
                if (bytes.Length > 1024 * 1024) return EkoResult.Fail($"{field} is larger than 1 MB.");
                string type = string.IsNullOrWhiteSpace(r.FileType) ? "image/jpeg" : r.FileType;
                files.Add(new EkoFile(field, field + (type.Contains("pdf") ? ".pdf" : ".jpg"), bytes, type));
            }

            var reply = await Send(c, EkoEndpoints.AepsActivate, new Dictionary<string, object?>
            {
                ["user_code"] = c.UserCode,
                ["modelname"] = r.ModelName,
                ["devicenumber"] = r.DeviceNumber,
                ["account"] = r.SettlementAccount,
                ["ifsc"] = r.SettlementIfsc,
                ["shop_type"] = r.ShopType,
                ["office_address"] = r.Address.ForAeps(),
                ["address_as_per_proof"] = (string.IsNullOrWhiteSpace(r.AddressAsPerProof.Line) ? r.Address : r.AddressAsPerProof).ForAeps(),
                ["aadhar"] = new string(r.Aadhaar.Where(char.IsDigit).ToArray()),
                ["latlong"] = r.LatLong,
            }, userID, ip, files: files);
            return EkoResult.From(reply);
        }

        // ---- agent eKYC (once) + daily KYC ---------------------------------------

        public async Task<EkoResult> KycSendOtp(EkoAepsRequest r, int userID, string ip)
        {
            var (fail, c) = await Context(userID);
            if (c == null) return EkoResult.Fail(fail);
            var (aadhar, err) = Cipher(c, r.Aadhaar);
            if (err.Length > 0) return EkoResult.Fail(err);
            return EkoResult.From(await Send(c, EkoEndpoints.AepsKycSendOtp, new Dictionary<string, object?>
            {
                ["aadhar"] = aadhar,
                ["customer_id"] = c.User.MobileNumber,
                ["latlong"] = r.LatLong,
            }, userID, ip));
        }

        public async Task<EkoResult> KycVerifyOtp(EkoAepsRequest r, int userID, string ip)
        {
            var (fail, c) = await Context(userID);
            if (c == null) return EkoResult.Fail(fail);
            var (aadhar, err) = Cipher(c, r.Aadhaar);
            if (err.Length > 0) return EkoResult.Fail(err);
            return EkoResult.From(await Send(c, EkoEndpoints.AepsKycVerifyOtp, new Dictionary<string, object?>
            {
                ["customer_id"] = c.User.MobileNumber,
                ["aadhar"] = aadhar,
                ["otp"] = r.Otp,
                ["otp_ref_id"] = r.OtpRefID,
                ["reference_tid"] = r.ReferenceTid,
                ["latlong"] = r.LatLong,
            }, userID, ip));
        }

        public async Task<EkoResult> KycBiometric(EkoAepsRequest r, int userID, string ip)
        {
            var (fail, c) = await Context(userID);
            if (c == null) return EkoResult.Fail(fail);
            var (aadhar, err) = Cipher(c, r.Aadhaar);
            if (err.Length > 0) return EkoResult.Fail(err);
            return EkoResult.From(await Send(c, EkoEndpoints.AepsKycBiometric, new Dictionary<string, object?>
            {
                ["aadhar"] = aadhar,
                ["customer_id"] = c.User.MobileNumber,
                ["latlong"] = r.LatLong,
                ["piddata"] = r.PidData,
                ["bank_code"] = r.BankCode,
                ["otp_ref_id"] = r.OtpRefID,
                ["reference_tid"] = r.ReferenceTid,
            }, userID, ip));
        }

        public async Task<EkoResult> DailyAuth(EkoAepsRequest r, int userID, string ip)
        {
            var (fail, c) = await Context(userID);
            if (c == null) return EkoResult.Fail(fail);
            var (aadhar, err) = Cipher(c, r.Aadhaar);
            if (err.Length > 0) return EkoResult.Fail(err);
            var reply = await Send(c, EkoEndpoints.AepsDailyAuth, new Dictionary<string, object?>
            {
                ["aadhar"] = aadhar,
                ["customer_id"] = c.User.MobileNumber,
                ["latlong"] = r.LatLong,
                ["piddata"] = r.PidData,
                ["bank_code"] = r.BankCode,
            }, userID, ip);

            if (reply.ResponseTypeId == 1713)
            {
                // Same table the YesBank rail would use, so "has the agent done today's KYC" is one question.
                try
                {
                    await _dailyAuth.Insert(new DailyAuthenticationMaster
                    {
                        UserID = userID,
                        ProviderID = c.Account.Provider.ProviderID,
                        ServiceID = AepsServiceID,
                        OperatorID = WithdrawOperatorID,
                        Pipe = "EKO-FINGPAY",
                        DateTime = DateTime.Now,
                        UpdatedateTime = DateTime.Now,
                        IsDeleted = false
                    });
                }
                catch { /* the KYC itself succeeded at Eko; the local note is a convenience */ }
            }
            return EkoResult.From(reply);
        }

        // ---- customer transactions ----------------------------------------------

        public async Task<EkoResult> CashWithdrawalOtp(EkoAepsRequest r, int userID, string ip)
        {
            var (fail, c) = await Context(userID);
            if (c == null) return EkoResult.Fail(fail);
            if (r.Amount <= 5000) return EkoResult.Fail("A withdrawal OTP is only needed above ₹5,000.");
            var (aadhar, err) = Cipher(c, r.Aadhaar);
            if (err.Length > 0) return EkoResult.Fail(err);
            return EkoResult.From(await Send(c, EkoEndpoints.AepsCashWithdrawalOtp, new Dictionary<string, object?>
            {
                ["customer_id"] = r.CustomerMobile,
                ["bank_code"] = r.BankCode,
                ["aadhar"] = aadhar,
                ["latlong"] = r.LatLong,
                ["amount"] = (long)r.Amount,
            }, userID, ip));
        }

        public async Task<EkoResult> CashWithdrawal(EkoAepsRequest r, int userID, string ip)
        {
            if (r.Amount <= 0 || decimal.Truncate(r.Amount) != r.Amount) return EkoResult.Fail(Messages.Common.Message.InvalidAmount);
            if (r.Amount > 5000 && string.IsNullOrWhiteSpace(r.TxnOtpRequestID))
                return EkoResult.Fail("Above ₹5,000 the customer's OTP is required: call CashWithdrawalOtp first.");
            if (string.IsNullOrWhiteSpace(r.PidData)) return EkoResult.Fail("Fingerprint (PID data) is required.");
            if (string.IsNullOrWhiteSpace(r.Latitude) || string.IsNullOrWhiteSpace(r.Longitude)) return EkoResult.Fail("Location is required.");

            string downtime = await _downtime.EnsureOpenForKind(ServiceKinds.AEPS);
            if (!downtime.EqualsIgnoreCase(StatusType.Ok)) return EkoResult.Fail(downtime);
            string access = await _access.EnsureUsable(userID, AepsServiceID);
            if (!access.EqualsIgnoreCase(StatusType.Ok)) return EkoResult.Fail(access);

            var (fail, c) = await Context(userID);
            if (c == null) return EkoResult.Fail(fail);
            var setting = c.Account.AepsSetting;
            if (setting != null && setting.MaximumAmount > 0 && (r.Amount < setting.MinimumAmount || r.Amount > setting.MaximumAmount))
                return EkoResult.Fail($"Amount must be between {setting.MinimumAmount:0} and {setting.MaximumAmount:0}.");

            var (aadhar, err) = Cipher(c, r.Aadhaar);
            if (err.Length > 0) return EkoResult.Fail(err);

            string customer = string.IsNullOrWhiteSpace(r.CustomerMobile) ? c.User.MobileNumber : r.CustomerMobile;
            var (openFail, txn) = await _settler.Open(userID, AepsServiceID, WithdrawOperatorID, c.Account.Provider.ProviderID,
                r.Amount, customer, r.Through, ip, r.LatLong, "AEP");
            if (txn == null) return EkoResult.Fail(openFail);

            var args = new Dictionary<string, object?>
            {
                ["customer_id"] = customer,
                ["bank_code"] = r.BankCode,
                ["aadhar"] = aadhar,
                ["latlong"] = r.LatLong,
                ["piddata"] = r.PidData,
                ["amount"] = (long)r.Amount,
                ["client_ref_id"] = EkoProviderResolver.ClientRef(txn.ProviderRequestID),
            };
            if (!string.IsNullOrWhiteSpace(r.TxnOtpRequestID)) args["txn_otp_request_id"] = r.TxnOtpRequestID;

            var reply = await Send(c, EkoEndpoints.AepsCashWithdrawal, args, userID, ip, txn.TransactionMasterID);
            string status = WithdrawalOutcome(reply);
            string settle = await _settler.Settle(txn.TransactionMasterID, status,
                string.IsNullOrWhiteSpace(reply.BankRef) ? reply.Tid : reply.BankRef, reply.Message, reply.Raw);

            var result = EkoResult.From(reply);
            result.TransactionMasterID = txn.TransactionMasterID;
            result.TransactionStatus = status;
            if (!settle.EqualsIgnoreCase(StatusType.Ok)) result.Message = settle;
            return result;
        }

        /// <summary>
        /// 1463 success · 1464 failed (above ₹5,000 also a bad/expired OTP) · 1465 pending ·
        /// 1459 OTP was required and nothing was withdrawn. No readable answer = pending: the
        /// customer may already have the cash.
        /// </summary>
        internal static string WithdrawalOutcome(EkoResponse r)
        {
            if (!r.Attempted) return StatusType.Failed;
            if (!r.Received) return r.HttpStatus >= 400 && r.HttpStatus < 500 ? StatusType.Failed : StatusType.Pending;
            switch (r.ResponseTypeId)
            {
                case 1463: return StatusType.Success;
                case 1464: case 1459: return StatusType.Failed;
                case 1465: return StatusType.Pending;
            }
            return r.TxStatus switch
            {
                "0" => StatusType.Success,
                "1" or "4" => StatusType.Failed,
                "" when r.IsClearRejection => StatusType.Failed,
                _ => StatusType.Pending
            };
        }

        public async Task<EkoResult> BalanceEnquiry(EkoAepsRequest r, int userID, string ip) =>
            await Enquiry(EkoEndpoints.AepsBalanceEnquiry, r, userID, ip);

        public async Task<EkoResult> MiniStatement(EkoAepsRequest r, int userID, string ip) =>
            await Enquiry(EkoEndpoints.AepsMiniStatement, r, userID, ip);

        private async Task<EkoResult> Enquiry(string slug, EkoAepsRequest r, int userID, string ip)
        {
            if (string.IsNullOrWhiteSpace(r.PidData)) return EkoResult.Fail("Fingerprint (PID data) is required.");
            var (fail, c) = await Context(userID);
            if (c == null) return EkoResult.Fail(fail);
            var (aadhar, err) = Cipher(c, r.Aadhaar);
            if (err.Length > 0) return EkoResult.Fail(err);
            return EkoResult.From(await Send(c, slug, new Dictionary<string, object?>
            {
                ["customer_id"] = string.IsNullOrWhiteSpace(r.CustomerMobile) ? c.User.MobileNumber : r.CustomerMobile,
                ["bank_code"] = r.BankCode,
                ["aadhar"] = aadhar,
                ["latlong"] = r.LatLong,
                ["piddata"] = r.PidData,
            }, userID, ip));
        }

        public async Task<EkoResult> CheckStatus(int transactionMasterID, int userID, string ip)
        {
            var txn = await _txns.GetByID(transactionMasterID);
            if (txn == null || (userID > 0 && txn.UserID != userID && !await IsAdmin(userID)))
                return EkoResult.Fail(Messages.Common.Message.InvalidRequest);

            var account = await _accounts.Any(txn.ProviderID);
            if (account == null) return EkoResult.Fail("The Eko provider row for this transaction is not active.");

            var reply = await _eko.Call(EkoEndpoints.TransactionInquiry,
                new Dictionary<string, object?> { ["client_ref_id"] = EkoProviderResolver.ClientRef(txn.ProviderRequestID) },
                account.Credentials);
            await _log.Write(account.Provider.ProviderID, txn.UserID, txn.TransactionMasterID, txn.ServiceID, ip, "EkoAEPS status", reply);

            string status = FintechApp.Providers.Coded.EkoBillerProviderBase.Outcome(reply, sending: false);
            if (txn.Status.EqualsIgnoreCase(StatusType.Pending))
                await _settler.Settle(txn.TransactionMasterID, status, string.IsNullOrWhiteSpace(reply.BankRef) ? reply.Tid : reply.BankRef, reply.Message, reply.Raw);

            var result = EkoResult.From(reply);
            result.TransactionMasterID = txn.TransactionMasterID;
            result.TransactionStatus = (await _txns.GetByID(transactionMasterID))?.Status ?? status;
            return result;
        }

        private async Task<bool> IsAdmin(int userID) =>
            (await _users.GetUserById(userID))?.UserTypeID is UserTypeCode.Admin or UserTypeCode.SupportUser;
    }
}
