using System.Text.Json;
using Fino.EkoApi.Endpoints;
using Fino.EkoApi.Services;
using FintechApp.Interfaces.Repositories;
using FintechApp.Providers;

namespace FintechApp.Services.Eko
{
    public class EkoSenderRequest
    {
        public string Mobile { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Dob { get; set; } = string.Empty;          // YYYY-MM-DD
        public EkoAddress Address { get; set; } = new();
        public string Aadhaar { get; set; } = string.Empty;
        public string PidData { get; set; } = string.Empty;
        public string Otp { get; set; } = string.Empty;
        public string OtpRefID { get; set; } = string.Empty;
        public string KycRequestID { get; set; } = string.Empty;
        public string IntentID { get; set; } = "20";              // Levin: 19 onboarding, 20 Aadhaar validation
    }

    public class EkoRecipientRequest
    {
        public string Mobile { get; set; } = string.Empty;       // sender
        public string RecipientName { get; set; } = string.Empty;
        public string RecipientMobile { get; set; } = string.Empty;
        public string Ifsc { get; set; } = string.Empty;
        public string Account { get; set; } = string.Empty;
        public int BankID { get; set; }                          // Levin only; resolved from the IFSC when 0
    }

    public class EkoTransferOtpRequest
    {
        public string Mobile { get; set; } = string.Empty;       // sender
        public long RecipientID { get; set; }
        public string BeneficiaryID { get; set; } = string.Empty; // Levin, optional
        public decimal Amount { get; set; }
    }

    public interface IEkoDmtService
    {
        Task<EkoResult> GetSender(string mobile, int userID, string ip);
        Task<EkoResult> OnboardSender(EkoSenderRequest r, int userID, string ip);
        Task<EkoResult> SenderEkyc(EkoSenderRequest r, int userID, string ip);
        Task<EkoResult> ValidateSenderEkycOtp(EkoSenderRequest r, int userID, string ip);
        Task<EkoResult> LevinValidateAadhaar(EkoSenderRequest r, int userID, string ip);
        Task<EkoResult> LevinVerifyAadhaarOtp(EkoSenderRequest r, int userID, string ip);
        Task<EkoResult> GetRecipients(string mobile, int userID, string ip);
        Task<EkoResult> AddRecipient(EkoRecipientRequest r, int userID, string ip);
        Task<EkoResult> SendTransferOtp(EkoTransferOtpRequest r, int userID, string ip);
    }

    /// <summary>
    /// The Eko pure-DMT steps that come BEFORE money moves: sender onboarding + eKYC, recipient
    /// registration, and the per-transfer OTP. The transfer itself goes through the normal DMT
    /// pipeline (wallet debit, commissions, settlement) with ProviderRecipientID / ProviderOtp /
    /// ProviderOtpRefID filled in, and DynamicBankTransferProviderClient sends it to Eko.
    ///
    /// Fino or Levin is decided by the active Eko DMT row's name ("Levin" in it = Levin).
    /// </summary>
    public class EkoDmtService : IEkoDmtService
    {
        private readonly IEkoAccountResolver _accounts;
        private readonly IEkoApiService _eko;
        private readonly EkoLog _log;

        public EkoDmtService(IEkoAccountResolver accounts, IEkoApiService eko, IProviderRequestResponseLogRepository logRepo)
        {
            _accounts = accounts;
            _eko = eko;
            _log = new EkoLog(logRepo);
        }

        private const string NotActive = "Eko is not an active DMT gateway. Link an active Eko provider row in DMT Settings.";

        private async Task<EkoResult> Run(int userID, string ip, Func<EkoAccount, string, (string slug, Dictionary<string, object?> args)?> build)
        {
            var account = await _accounts.ForDmt();
            if (account == null) return EkoResult.Fail(NotActive);
            string userCode = await _accounts.GetUserCode(userID);
            var call = build(account, userCode);
            if (call == null) return EkoResult.Fail("This step does not exist on the active Eko DMT rail.");

            var reply = await _eko.Call(call.Value.slug, call.Value.args, account.Credentials);
            await _log.Write(account.Provider.ProviderID, userID, 0, 0, ip, "EkoDMT " + call.Value.slug, reply);
            return EkoResult.From(reply);
        }

        private static void UserCode(Dictionary<string, object?> args, string userCode)
        {
            if (!string.IsNullOrWhiteSpace(userCode)) args["user_code"] = userCode;
        }

        public Task<EkoResult> GetSender(string mobile, int userID, string ip) => Run(userID, ip, (a, uc) =>
        {
            var args = new Dictionary<string, object?> { ["customer_id"] = mobile };
            UserCode(args, uc);
            return (a.IsLevin ? EkoEndpoints.LevinGetSender : EkoEndpoints.DmtGetSender, args);
        });

        public Task<EkoResult> OnboardSender(EkoSenderRequest r, int userID, string ip) => Run(userID, ip, (a, uc) =>
        {
            var args = new Dictionary<string, object?>
            {
                ["customer_id"] = r.Mobile,
                ["name"] = r.Name,
                ["dob"] = r.Dob,
            };
            if (a.IsLevin)
            {
                // Levin takes the address as an object; Fino as a JSON-encoded string.
                args["residence_address"] = r.Address.ForSender();
                UserCode(args, uc);
                return (EkoEndpoints.LevinOnboardSender, args);
            }
            args["residence_address"] = JsonSerializer.Serialize(r.Address.ForSender());
            return (EkoEndpoints.DmtOnboardSender, args);
        });

        public Task<EkoResult> SenderEkyc(EkoSenderRequest r, int userID, string ip) => Run(userID, ip, (a, uc) =>
        {
            if (a.IsLevin)
            {
                var levin = new Dictionary<string, object?>
                {
                    ["customer_id"] = r.Mobile,
                    ["otp_ref_id"] = r.OtpRefID,
                    ["piddata"] = r.PidData,
                };
                UserCode(levin, uc);
                return (EkoEndpoints.LevinSenderEkyc, levin);
            }
            return (EkoEndpoints.DmtSenderEkyc, new Dictionary<string, object?>
            {
                ["customer_id"] = r.Mobile,
                ["aadhar"] = Digits(r.Aadhaar),
                ["piddata"] = r.PidData,
            });
        });

        public Task<EkoResult> ValidateSenderEkycOtp(EkoSenderRequest r, int userID, string ip) => Run(userID, ip, (a, uc) =>
            a.IsLevin ? null : (EkoEndpoints.DmtValidateEkycOtp, new Dictionary<string, object?>
            {
                ["customer_id"] = r.Mobile,
                ["otp"] = r.Otp,
                ["otp_ref_id"] = r.OtpRefID,
                ["kyc_request_id"] = r.KycRequestID,
            }));

        public Task<EkoResult> LevinValidateAadhaar(EkoSenderRequest r, int userID, string ip) => Run(userID, ip, (a, uc) =>
            !a.IsLevin ? null : (EkoEndpoints.LevinValidateAadhaar, new Dictionary<string, object?>
            {
                ["customer_id"] = r.Mobile,
                ["aadhar"] = Digits(r.Aadhaar),
                ["otp_ref_id"] = r.OtpRefID,
                ["additional_info"] = "1",
            }));

        public Task<EkoResult> LevinVerifyAadhaarOtp(EkoSenderRequest r, int userID, string ip) => Run(userID, ip, (a, uc) =>
            !a.IsLevin ? null : (EkoEndpoints.LevinVerifyAadhaarOtp, new Dictionary<string, object?>
            {
                ["customer_id"] = r.Mobile,
                ["otp"] = r.Otp,
                ["otp_ref_id"] = r.OtpRefID,
                ["intent_id"] = string.IsNullOrWhiteSpace(r.IntentID) ? "20" : r.IntentID,
                ["additional_info"] = "1",
            }));

        public Task<EkoResult> GetRecipients(string mobile, int userID, string ip) => Run(userID, ip, (a, uc) =>
        {
            var args = new Dictionary<string, object?> { ["customer_id"] = mobile };
            if (a.IsLevin)
            {
                UserCode(args, uc);
                args["additional_info"] = 1;
                return (EkoEndpoints.LevinGetRecipients, args);
            }
            return (EkoEndpoints.DmtGetRecipients, args);
        });

        public async Task<EkoResult> AddRecipient(EkoRecipientRequest r, int userID, string ip)
        {
            var account = await _accounts.ForDmt();
            if (account == null) return EkoResult.Fail(NotActive);

            int bankID = r.BankID;
            if (account.IsLevin && bankID <= 0)
            {
                // Levin wants Eko's bank_id; resolve it from the IFSC so the screen need not ask.
                var ifsc = await _eko.Call(EkoEndpoints.GetIfscDetails, new Dictionary<string, object?> { ["ifsc"] = r.Ifsc }, account.Credentials);
                int.TryParse(ifsc.Str("bank_id"), out bankID);
                if (bankID <= 0) return EkoResult.Fail("Could not resolve the bank from this IFSC: " + ifsc.Message);
            }

            return await Run(userID, ip, (a, uc) =>
            {
                var args = new Dictionary<string, object?>
                {
                    ["customer_id"] = r.Mobile,
                    ["recipient_name"] = r.RecipientName,
                    ["recipient_mobile"] = r.RecipientMobile,
                    ["ifsc"] = r.Ifsc?.Trim().ToUpperInvariant(),
                    ["account"] = r.Account?.Trim(),
                };
                if (!a.IsLevin) return (EkoEndpoints.DmtAddRecipient, args);
                UserCode(args, uc);
                args["bank_id"] = bankID;
                args["recipient_type"] = 3;
                args["account_type"] = 1;
                args["type"] = "ifsc";
                return (EkoEndpoints.LevinAddRecipient, args);
            });
        }

        public Task<EkoResult> SendTransferOtp(EkoTransferOtpRequest r, int userID, string ip)
        {
            if (r.Amount <= 0 || decimal.Truncate(r.Amount) != r.Amount)
                return Task.FromResult(EkoResult.Fail("Eko transfers are whole rupees only."));
            return Run(userID, ip, (a, uc) =>
            {
                var args = new Dictionary<string, object?>
                {
                    ["recipient_id"] = r.RecipientID,
                    ["amount"] = (long)r.Amount,
                    ["customer_id"] = r.Mobile,
                };
                if (!a.IsLevin) return (EkoEndpoints.DmtSendOtp, args);
                UserCode(args, uc);
                if (!string.IsNullOrWhiteSpace(r.BeneficiaryID)) args["beneficiary_id"] = r.BeneficiaryID;
                return (EkoEndpoints.LevinSendOtp, args);
            });
        }

        private static string Digits(string s) => new string((s ?? string.Empty).Where(char.IsDigit).ToArray());
    }
}
