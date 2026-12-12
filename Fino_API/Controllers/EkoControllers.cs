using Fino.EkoApi.Endpoints;
using FintechApp.Authorization;
using FintechApp.Helpers;
using FintechApp.Requests;
using FintechApp.Responses;
using FintechApp.Services.Eko;
using FintechApp.StaticModels;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json;

namespace FintechApp.Controllers
{
    /// <summary>
    /// Shared plumbing for the Eko controllers: the same encrypted Request + KeyData envelope
    /// every panel/app call uses, and the Eko outcome passed back untouched so the screen can
    /// branch on response_type_id the way Eko's docs say.
    /// </summary>
    public abstract class EkoControllerBase : ControllerBase
    {
        private readonly EncryptDecrypt _crypto;
        private readonly Logger _logger = new();

        protected EkoControllerBase(IConfiguration configuration) =>
            _crypto = new EncryptDecrypt(configuration["Encryption:Key"] ?? string.Empty, configuration["Encryption:IV"] ?? string.Empty);

        protected async Task<APIResponse> Handle<T>(APIRequest apiRequest, Func<T, KeyDataModel, Task<EkoResult>> run) where T : new()
        {
            T? request;
            KeyDataModel? key;
            try
            {
                key = JsonConvert.DeserializeObject<KeyDataModel>(_crypto.Decrypt(apiRequest.KeyData));
                request = string.IsNullOrWhiteSpace(apiRequest.Request)
                    ? new T()
                    : JsonConvert.DeserializeObject<T>(_crypto.Decrypt(apiRequest.Request));
            }
            catch (Exception ex)
            {
                _logger.Write(ex);
                return ResponseProcess.GetFailResponse(Messages.Common.Message.ExceptionOccured);
            }

            if (request == null || key == null) return ResponseProcess.GetFailResponse(Messages.Common.Message.InvalidRequest);
            string fail = key.IsValidModalState();
            if (!fail.EqualsIgnoreCase(StatusType.Ok)) return ResponseProcess.GetFailResponse(fail);

            try
            {
                var result = await run(request, key);
                string json = JsonConvert.SerializeObject(result, new JsonSerializerSettings
                {
                    Converters = { new SystemTextJsonElementConverter() }
                });
                return result.Success || result.Status.HasValue
                    ? ResponseProcess.GetSuccessResponse(json)
                    : ResponseProcess.GetFailResponse(result.Message);
            }
            catch (Exception ex)
            {
                _logger.Write(ex);
                return ResponseProcess.GetFailResponse(Messages.Common.Message.ExceptionOccured);
            }
        }

        /// <summary>
        /// Newtonsoft cannot write a System.Text.Json element on its own; this writes it as raw JSON.
        /// It must also claim <c>JsonElement?</c>: EkoResult.Data is nullable, and a generic
        /// JsonConverter&lt;JsonElement&gt; does not match Nullable&lt;JsonElement&gt;, so every Eko
        /// reply reached the screen as {"ValueKind":1} with Eko's data gone.
        /// </summary>
        internal sealed class SystemTextJsonElementConverter : JsonConverter
        {
            public override bool CanConvert(Type objectType) =>
                objectType == typeof(System.Text.Json.JsonElement) || objectType == typeof(System.Text.Json.JsonElement?);

            public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer)
            {
                if (value is System.Text.Json.JsonElement e && e.ValueKind != System.Text.Json.JsonValueKind.Undefined)
                    writer.WriteRawValue(e.GetRawText());
                else
                    writer.WriteNull();
            }

            public override bool CanRead => false;

            public override object? ReadJson(JsonReader reader, Type objectType, object? existingValue, JsonSerializer serializer) =>
                throw new NotSupportedException();
        }
    }

    public class EkoMobileRequest { public string Mobile { get; set; } = string.Empty; }
    public class EkoTxnRequest { public int TransactionMasterID { get; set; } }

    /// <summary>Eko pure DMT — everything before the transfer. The transfer is the normal DMT transfer call.</summary>
    [Route("api/[controller]")]
    [ApiController]
    [JwtAuthorization]
    public class EkoDmtController : EkoControllerBase
    {
        private readonly IEkoDmtService _dmt;
        private readonly FintechApp.Interfaces.Providers.IBankTransferProviderClient _rails;
        private readonly FintechApp.Providers.IEkoAccountResolver _accounts;

        public EkoDmtController(IConfiguration c, IEkoDmtService dmt,
            FintechApp.Interfaces.Providers.IBankTransferProviderClient rails,
            FintechApp.Providers.IEkoAccountResolver accounts) : base(c)
        {
            _dmt = dmt;
            _rails = rails;
            _accounts = accounts;
        }

        /// <summary>
        /// Is Eko the DMT rail in force right now, and which one (Fino / Levin)? The Money Transfer
        /// screen asks this once and adds the Eko steps only when the answer is yes. Data:
        /// { "active": bool, "levin": bool }.
        /// </summary>
        [HttpPost("Mode")]
        public Task<APIResponse> Mode([FromForm] APIRequest a) =>
            Handle<EkoMobileRequest>(a, async (r, k) =>
            {
                bool active = (await _rails.ActiveRail()) == "EKO";
                bool levin = active && ((await _accounts.ForDmt())?.IsLevin ?? false);
                var data = System.Text.Json.JsonSerializer.SerializeToElement(new { active, levin });
                return new EkoResult { Success = true, Status = 0, Message = active ? "Eko" : "Not Eko", Data = data };
            });

        [HttpPost("GetSender")]
        public Task<APIResponse> GetSender([FromForm] APIRequest a) =>
            Handle<EkoMobileRequest>(a, (r, k) => _dmt.GetSender(r.Mobile, k.UserID, k.IPAddress));

        [HttpPost("OnboardSender")]
        public Task<APIResponse> OnboardSender([FromForm] APIRequest a) =>
            Handle<EkoSenderRequest>(a, (r, k) => _dmt.OnboardSender(r, k.UserID, k.IPAddress));

        [HttpPost("SenderEkyc")]
        public Task<APIResponse> SenderEkyc([FromForm] APIRequest a) =>
            Handle<EkoSenderRequest>(a, (r, k) => _dmt.SenderEkyc(r, k.UserID, k.IPAddress));

        [HttpPost("ValidateSenderEkycOtp")]
        public Task<APIResponse> ValidateSenderEkycOtp([FromForm] APIRequest a) =>
            Handle<EkoSenderRequest>(a, (r, k) => _dmt.ValidateSenderEkycOtp(r, k.UserID, k.IPAddress));

        [HttpPost("LevinValidateAadhaar")]
        public Task<APIResponse> LevinValidateAadhaar([FromForm] APIRequest a) =>
            Handle<EkoSenderRequest>(a, (r, k) => _dmt.LevinValidateAadhaar(r, k.UserID, k.IPAddress));

        [HttpPost("LevinVerifyAadhaarOtp")]
        public Task<APIResponse> LevinVerifyAadhaarOtp([FromForm] APIRequest a) =>
            Handle<EkoSenderRequest>(a, (r, k) => _dmt.LevinVerifyAadhaarOtp(r, k.UserID, k.IPAddress));

        [HttpPost("GetRecipients")]
        public Task<APIResponse> GetRecipients([FromForm] APIRequest a) =>
            Handle<EkoMobileRequest>(a, (r, k) => _dmt.GetRecipients(r.Mobile, k.UserID, k.IPAddress));

        [HttpPost("AddRecipient")]
        public Task<APIResponse> AddRecipient([FromForm] APIRequest a) =>
            Handle<EkoRecipientRequest>(a, (r, k) => _dmt.AddRecipient(r, k.UserID, k.IPAddress));

        [HttpPost("SendTransferOtp")]
        public Task<APIResponse> SendTransferOtp([FromForm] APIRequest a) =>
            Handle<EkoTransferOtpRequest>(a, (r, k) => _dmt.SendTransferOtp(r, k.UserID, k.IPAddress));
    }

    /// <summary>Eko AePS (Fingpay): agent onboarding, eKYC, daily KYC and customer transactions.</summary>
    [Route("api/[controller]")]
    [ApiController]
    [JwtAuthorization]
    public class EkoAepsController : EkoControllerBase
    {
        private readonly IEkoAepsService _aeps;
        public EkoAepsController(IConfiguration c, IEkoAepsService aeps) : base(c) => _aeps = aeps;

        [HttpPost("OnboardAgent")]
        public Task<APIResponse> OnboardAgent([FromForm] APIRequest a) =>
            Handle<EkoAepsRequest>(a, (r, k) => _aeps.OnboardAgent(r, k.UserID, k.IPAddress));

        [HttpPost("GetShopTypes")]
        public Task<APIResponse> GetShopTypes([FromForm] APIRequest a) =>
            Handle<EkoAepsRequest>(a, (r, k) => _aeps.GetShopTypes(k.UserID, k.IPAddress));

        [HttpPost("GetStates")]
        public Task<APIResponse> GetStates([FromForm] APIRequest a) =>
            Handle<EkoAepsRequest>(a, (r, k) => _aeps.GetStates(k.UserID, k.IPAddress));

        [HttpPost("Activate")]
        public Task<APIResponse> Activate([FromForm] APIRequest a) =>
            Handle<EkoAepsRequest>(a, (r, k) => _aeps.Activate(r, k.UserID, k.IPAddress));

        [HttpPost("KycSendOtp")]
        public Task<APIResponse> KycSendOtp([FromForm] APIRequest a) =>
            Handle<EkoAepsRequest>(a, (r, k) => _aeps.KycSendOtp(r, k.UserID, k.IPAddress));

        [HttpPost("KycVerifyOtp")]
        public Task<APIResponse> KycVerifyOtp([FromForm] APIRequest a) =>
            Handle<EkoAepsRequest>(a, (r, k) => _aeps.KycVerifyOtp(r, k.UserID, k.IPAddress));

        [HttpPost("KycBiometric")]
        public Task<APIResponse> KycBiometric([FromForm] APIRequest a) =>
            Handle<EkoAepsRequest>(a, (r, k) => _aeps.KycBiometric(r, k.UserID, k.IPAddress));

        [HttpPost("DailyAuth")]
        public Task<APIResponse> DailyAuth([FromForm] APIRequest a) =>
            Handle<EkoAepsRequest>(a, (r, k) => _aeps.DailyAuth(r, k.UserID, k.IPAddress));

        [HttpPost("CashWithdrawalOtp")]
        public Task<APIResponse> CashWithdrawalOtp([FromForm] APIRequest a) =>
            Handle<EkoAepsRequest>(a, (r, k) => _aeps.CashWithdrawalOtp(r, k.UserID, k.IPAddress));

        [HttpPost("CashWithdrawal")]
        public Task<APIResponse> CashWithdrawal([FromForm] APIRequest a) =>
            Handle<EkoAepsRequest>(a, (r, k) => _aeps.CashWithdrawal(r, k.UserID, k.IPAddress));

        [HttpPost("BalanceEnquiry")]
        public Task<APIResponse> BalanceEnquiry([FromForm] APIRequest a) =>
            Handle<EkoAepsRequest>(a, (r, k) => _aeps.BalanceEnquiry(r, k.UserID, k.IPAddress));

        [HttpPost("MiniStatement")]
        public Task<APIResponse> MiniStatement([FromForm] APIRequest a) =>
            Handle<EkoAepsRequest>(a, (r, k) => _aeps.MiniStatement(r, k.UserID, k.IPAddress));

        [HttpPost("TransactionStatus")]
        public Task<APIResponse> TransactionStatus([FromForm] APIRequest a) =>
            Handle<EkoTxnRequest>(a, (r, k) => _aeps.CheckStatus(r.TransactionMasterID, k.UserID, k.IPAddress));
    }

    /// <summary>Eko UPI cash withdrawal: show the QR, then poll until paid.</summary>
    [Route("api/[controller]")]
    [ApiController]
    [JwtAuthorization]
    public class EkoUpiCashController : EkoControllerBase
    {
        private readonly IEkoUpiCashService _upi;
        public EkoUpiCashController(IConfiguration c, IEkoUpiCashService upi) : base(c) => _upi = upi;

        [HttpPost("GenerateQr")]
        public Task<APIResponse> GenerateQr([FromForm] APIRequest a) =>
            Handle<EkoUpiCashRequest>(a, (r, k) => _upi.GenerateQr(r, k.UserID, k.IPAddress));

        [HttpPost("TransactionStatus")]
        public Task<APIResponse> TransactionStatus([FromForm] APIRequest a) =>
            Handle<EkoTxnRequest>(a, (r, k) => _upi.CheckStatus(r.TransactionMasterID, k.UserID, k.IPAddress));
    }

    /// <summary>Eko catalogue reads for the bill-pay / recharge / DMT screens.</summary>
    [Route("api/[controller]")]
    [ApiController]
    [JwtAuthorization]
    public class EkoLookupController : EkoControllerBase
    {
        private readonly IEkoUtilityService _util;
        public EkoLookupController(IConfiguration c, IEkoUtilityService util) : base(c) => _util = util;

        private Task<APIResponse> L(APIRequest a, string slug) =>
            Handle<EkoLookupRequest>(a, (r, k) => _util.Lookup(slug, r, k.UserID, k.IPAddress));

        [HttpPost("BbpsCategories")] public Task<APIResponse> BbpsCategories([FromForm] APIRequest a) => L(a, EkoEndpoints.BbpsCategories);
        [HttpPost("BbpsLocations")] public Task<APIResponse> BbpsLocations([FromForm] APIRequest a) => L(a, EkoEndpoints.BbpsLocations);
        [HttpPost("BbpsOperators")] public Task<APIResponse> BbpsOperators([FromForm] APIRequest a) => L(a, EkoEndpoints.BbpsOperators);
        [HttpPost("BbpsOperatorParameters")] public Task<APIResponse> BbpsOperatorParameters([FromForm] APIRequest a) => L(a, EkoEndpoints.BbpsOperatorParameters);
        [HttpPost("BbpsDistrictDiscome")] public Task<APIResponse> BbpsDistrictDiscome([FromForm] APIRequest a) => L(a, EkoEndpoints.BbpsDistrictDiscome);
        [HttpPost("RechargeOperatorCircle")] public Task<APIResponse> RechargeOperatorCircle([FromForm] APIRequest a) => L(a, EkoEndpoints.BbpsOperatorCircle);
        [HttpPost("RechargePlans")] public Task<APIResponse> RechargePlans([FromForm] APIRequest a) => L(a, EkoEndpoints.BbpsRechargePlans);
        [HttpPost("Banks")] public Task<APIResponse> Banks([FromForm] APIRequest a) => L(a, EkoEndpoints.GetBanks);
        [HttpPost("BankDetails")] public Task<APIResponse> BankDetails([FromForm] APIRequest a) => L(a, EkoEndpoints.GetBankDetails);
        [HttpPost("IfscDetails")] public Task<APIResponse> IfscDetails([FromForm] APIRequest a) => L(a, EkoEndpoints.GetIfscDetails);
    }

    /// <summary>Admin-only Eko utilities (not listed in ApiAccessPolicy, so Admin/Support only).</summary>
    [Route("api/[controller]")]
    [ApiController]
    [JwtAuthorization]
    public class EkoAdminController : EkoControllerBase
    {
        private readonly IEkoUtilityService _util;
        private readonly IEkoAepsService _aeps;
        public EkoAdminController(IConfiguration c, IEkoUtilityService util, IEkoAepsService aeps) : base(c)
        {
            _util = util;
            _aeps = aeps;
        }

        [HttpPost("MapUserCode")]
        public Task<APIResponse> MapUserCode([FromForm] APIRequest a) => Handle<EkoAdminRequest>(a, (r, k) => _util.MapUserCode(r, k.UserID));

        [HttpPost("OnboardAgent")]
        public Task<APIResponse> OnboardAgent([FromForm] APIRequest a) =>
            Handle<EkoAdminOnboardRequest>(a, (r, k) => _aeps.OnboardAgent(r.Details, r.UserID, k.IPAddress));

        [HttpPost("ActivateService")]
        public Task<APIResponse> ActivateService([FromForm] APIRequest a) => Handle<EkoAdminRequest>(a, (r, k) => _util.ActivateService(r, k.UserID, k.IPAddress, true));

        [HttpPost("DeactivateService")]
        public Task<APIResponse> DeactivateService([FromForm] APIRequest a) => Handle<EkoAdminRequest>(a, (r, k) => _util.ActivateService(r, k.UserID, k.IPAddress, false));

        [HttpPost("UserServices")]
        public Task<APIResponse> UserServices([FromForm] APIRequest a) => Handle<EkoAdminRequest>(a, (r, k) => _util.GetUserServices(r, k.UserID, k.IPAddress));

        [HttpPost("AllServices")]
        public Task<APIResponse> AllServices([FromForm] APIRequest a) => Handle<EkoAdminRequest>(a, (r, k) => _util.GetAllServices(r, k.UserID, k.IPAddress));

        [HttpPost("WalletBalance")]
        public Task<APIResponse> WalletBalance([FromForm] APIRequest a) => Handle<EkoAdminRequest>(a, (r, k) => _util.WalletBalance(r, k.UserID, k.IPAddress));

        [HttpPost("TransactionInquiry")]
        public Task<APIResponse> TransactionInquiry([FromForm] APIRequest a) => Handle<EkoAdminRequest>(a, (r, k) => _util.TransactionInquiry(r, k.UserID, k.IPAddress));

        [HttpPost("RefundOtp")]
        public Task<APIResponse> RefundOtp([FromForm] APIRequest a) => Handle<EkoAdminRequest>(a, (r, k) => _util.RefundOtp(r, k.UserID, k.IPAddress));

        [HttpPost("Refund")]
        public Task<APIResponse> Refund([FromForm] APIRequest a) => Handle<EkoAdminRequest>(a, (r, k) => _util.Refund(r, k.UserID, k.IPAddress));

        [HttpPost("AddSettlementAccount")]
        public Task<APIResponse> AddSettlementAccount([FromForm] APIRequest a) => Handle<EkoAdminRequest>(a, (r, k) => _util.AddSettlementAccount(r, k.UserID, k.IPAddress));

        [HttpPost("SettlementAccounts")]
        public Task<APIResponse> SettlementAccounts([FromForm] APIRequest a) => Handle<EkoAdminRequest>(a, (r, k) => _util.GetSettlementAccounts(r, k.UserID, k.IPAddress));

        [HttpPost("InitiateSettlement")]
        public Task<APIResponse> InitiateSettlement([FromForm] APIRequest a) => Handle<EkoAdminRequest>(a, (r, k) => _util.InitiateSettlement(r, k.UserID, k.IPAddress));
    }

    public class EkoAdminOnboardRequest
    {
        public int UserID { get; set; }
        public EkoAepsRequest Details { get; set; } = new();
    }
}
