namespace Fino.EkoApi.Endpoints
{
    /// <summary>One Eko EPS endpoint. Path segments in braces are filled from the call's arguments.</summary>
    public sealed record EkoEndpoint(
        string Slug,
        string Method,
        string Path,
        bool MovesMoney = false,
        bool Multipart = false,
        bool NeedsUserCode = false);

    /// <summary>
    /// Every EPS endpoint this library calls, by the slug Eko's own docs and SDKs use
    /// (https://eps.eko.in/agent/index.json). The verification APIs (PAN, bank-account, GST,
    /// DigiLocker, DL, RC, …) are intentionally absent — they were left out of scope.
    /// </summary>
    public static class EkoEndpoints
    {
        // ---- DMT – Fino --------------------------------------------------------------------
        public const string DmtGetSender = "dmt-get-sender";
        public const string DmtOnboardSender = "dmt-onboard-sender";
        public const string DmtSenderEkyc = "dmt-fino-sender-ekyc";
        public const string DmtValidateEkycOtp = "dmt-fino-validate-ekyc-otp";
        public const string DmtGetRecipients = "dmt-get-recipients";
        public const string DmtAddRecipient = "dmt-add-recipient";
        public const string DmtSendOtp = "dmt-send-otp";
        public const string DmtInitiateTransfer = "dmt-initiate-transfer";

        // ---- DMT – Levin -------------------------------------------------------------------
        public const string LevinGetSender = "dmt-levin-get-sender";
        public const string LevinOnboardSender = "dmt-levin-onboard-sender";
        public const string LevinValidateAadhaar = "aadhaar-dmt-levin-validate";
        public const string LevinVerifyAadhaarOtp = "aadhaar-dmt-levin-verify-otp";
        public const string LevinSenderEkyc = "dmt-levin-sender-ekyc";
        public const string LevinGetRecipients = "dmt-levin-get-recipients";
        public const string LevinAddRecipient = "dmt-levin-add-recipient";
        public const string LevinSendOtp = "dmt-levin-send-otp";
        public const string LevinInitiateTransfer = "dmt-levin-initiate-transfer";

        // ---- AePS – Fingpay ----------------------------------------------------------------
        public const string AepsActivate = "activate-aeps-fingpay";
        public const string AepsShopTypes = "aeps-fingpay-shop-types";
        public const string AepsStates = "aeps-fingpay-states";
        public const string AepsKycSendOtp = "aeps-fingpay-send-otp-kyc";
        public const string AepsKycVerifyOtp = "aeps-fingpay-verify-otp-kyc";
        public const string AepsKycBiometric = "aeps-fingpay-biometric-ekyc";
        public const string AepsDailyAuth = "aeps-fingpay-daily-auth";
        public const string AepsCashWithdrawalOtp = "aeps-fingpay-cash-withdrawal-otp";
        public const string AepsCashWithdrawal = "aeps-fingpay-cash-withdrawal";
        public const string AepsBalanceEnquiry = "aeps-fingpay-balance-enquiry";
        public const string AepsMiniStatement = "aeps-fingpay-mini-statement";
        public const string AepsAddSettlementAccount = "aeps-add-settlement-account";
        public const string AepsGetSettlementAccounts = "aeps-get-settlement-accounts";
        public const string AepsInitiateSettlement = "aeps-initiate-settlement";

        // ---- UPI cash withdrawal -----------------------------------------------------------
        public const string UpiCashWithdrawal = "upi-cash-withdrawal";
        public const string UpiCashWithdrawalStatus = "upi-cash-withdrawal-status";

        // ---- BBPS --------------------------------------------------------------------------
        public const string BbpsCategories = "bbps-get-categories";
        public const string BbpsLocations = "bbps-get-locations";
        public const string BbpsOperators = "bbps-get-operators";
        public const string BbpsOperatorParameters = "bbps-get-operator-parameters";
        public const string BbpsDistrictDiscome = "bbps-district-discome";
        public const string BbpsOperatorCircle = "bbps-operator-code-circle";
        public const string BbpsRechargePlans = "bbps-recharge-plans";
        public const string BbpsFetchBill = "bbps-fetch-bill";
        public const string BbpsPayBill = "bbps-pay-bill";

        // ---- User & agent management -------------------------------------------------------
        public const string OnboardUser = "onboard-user";
        public const string ActivateUserService = "activate-user-service";
        public const string DeactivateUserService = "deactivate-user-service";
        public const string GetUserServices = "get-user-services";
        public const string GetAllServices = "get-all-services";
        public const string GetWalletBalance = "get-wallet-balance";

        // ---- Transactions & refunds --------------------------------------------------------
        public const string TransactionInquiry = "transaction-inquiry";
        public const string GetRefundOtp = "get-refund-otp";
        public const string InitiateRefund = "initiate-refund";

        // ---- Bank & IFSC -------------------------------------------------------------------
        public const string GetBanks = "get-banks";
        public const string GetBankDetails = "get-bank-details";
        public const string GetIfscDetails = "get-ifsc-details";

        public static readonly IReadOnlyDictionary<string, EkoEndpoint> All = new[]
        {
            new EkoEndpoint(DmtGetSender, "GET", "/customer/payment/dmt-fino/sender/{customer_id}", NeedsUserCode: true),
            new EkoEndpoint(DmtOnboardSender, "POST", "/customer/payment/dmt-fino/sender/{customer_id}"),
            new EkoEndpoint(DmtSenderEkyc, "PUT", "/customer/payment/dmt-fino/sender/{customer_id}/otp"),
            new EkoEndpoint(DmtValidateEkycOtp, "PUT", "/customer/payment/dmt-fino/sender/{customer_id}/otp/verify"),
            new EkoEndpoint(DmtGetRecipients, "GET", "/customer/payment/dmt-fino/sender/{customer_id}/recipients"),
            new EkoEndpoint(DmtAddRecipient, "POST", "/customer/payment/dmt-fino/sender/{customer_id}/recipient"),
            new EkoEndpoint(DmtSendOtp, "POST", "/customer/payment/dmt-fino/otp"),
            new EkoEndpoint(DmtInitiateTransfer, "POST", "/customer/payment/dmt-fino", MovesMoney: true),

            new EkoEndpoint(LevinGetSender, "GET", "/customer/profile/{customer_id}/dmt-levin", NeedsUserCode: true),
            new EkoEndpoint(LevinOnboardSender, "POST", "/customer/account/{customer_id}/dmt-levin", NeedsUserCode: true),
            new EkoEndpoint(LevinValidateAadhaar, "POST", "/customer/payment/dmt-levin/sender/{customer_id}/aadhaar/otp"),
            new EkoEndpoint(LevinVerifyAadhaarOtp, "POST", "/customer/payment/dmt-levin/sender/{customer_id}/aadhaar/otp/verify"),
            new EkoEndpoint(LevinSenderEkyc, "POST", "/customer/account/{customer_id}/dmt-levin/ekyc", NeedsUserCode: true),
            new EkoEndpoint(LevinGetRecipients, "GET", "/customer/payment/dmt-levin/sender/{customer_id}/recipients", NeedsUserCode: true),
            new EkoEndpoint(LevinAddRecipient, "POST", "/customer/payment/dmt-levin/sender/{customer_id}/recipient", NeedsUserCode: true),
            new EkoEndpoint(LevinSendOtp, "POST", "/customer/payment/dmt-levin/otp", NeedsUserCode: true),
            new EkoEndpoint(LevinInitiateTransfer, "POST", "/customer/payment/dmt-levin", MovesMoney: true, NeedsUserCode: true),

            new EkoEndpoint(AepsActivate, "PUT", "/admin/network/agent/{user_code}/aeps-fingpay/activate", Multipart: true),
            new EkoEndpoint(AepsShopTypes, "GET", "/user/collection/aeps-fingpay/get-Mcc-Category"),
            new EkoEndpoint(AepsStates, "GET", "/user/collection/aeps-fingpay/get-states"),
            new EkoEndpoint(AepsKycSendOtp, "POST", "/user/collection/aeps-fingpay/kyc/otp", NeedsUserCode: true),
            new EkoEndpoint(AepsKycVerifyOtp, "PUT", "/user/collection/aeps-fingpay/kyc/otp/verify", NeedsUserCode: true),
            new EkoEndpoint(AepsKycBiometric, "PUT", "/user/collection/aeps-fingpay/kyc/biometric", NeedsUserCode: true),
            new EkoEndpoint(AepsDailyAuth, "PUT", "/user/collection/aeps-fingpay/kyc/biometric/daily", NeedsUserCode: true),
            new EkoEndpoint(AepsCashWithdrawalOtp, "POST", "/customer/collection/aeps-fingpay/cash-withdrawal/otp/{customer_id}", NeedsUserCode: true),
            // Eko's path really is spelled "cash-withdrawl".
            new EkoEndpoint(AepsCashWithdrawal, "POST", "/customer/collection/aeps-fingpay/cash-withdrawl/{customer_id}", MovesMoney: true, NeedsUserCode: true),
            new EkoEndpoint(AepsBalanceEnquiry, "POST", "/customer/collection/aeps-fingpay/balance-enquiry/{customer_id}", NeedsUserCode: true),
            new EkoEndpoint(AepsMiniStatement, "POST", "/customer/collection/aeps-fingpay/mini-statement/{customer_id}", NeedsUserCode: true),
            new EkoEndpoint(AepsAddSettlementAccount, "POST", "/user/payment/aeps/settlement/account", NeedsUserCode: true),
            new EkoEndpoint(AepsGetSettlementAccounts, "GET", "/user/payment/aeps/settlement/accounts", NeedsUserCode: true),
            new EkoEndpoint(AepsInitiateSettlement, "POST", "/user/payment/aeps/settlement", MovesMoney: true, NeedsUserCode: true),

            new EkoEndpoint(UpiCashWithdrawal, "POST", "/customer/payment/upi-cash-withdrawal", NeedsUserCode: true),
            new EkoEndpoint(UpiCashWithdrawalStatus, "POST", "/customer/payment/upi-cash-withdrawal/status", NeedsUserCode: true),

            new EkoEndpoint(BbpsCategories, "GET", "/customer/payment/bbps/categories"),
            new EkoEndpoint(BbpsLocations, "GET", "/customer/payment/bbps/locations"),
            new EkoEndpoint(BbpsOperators, "GET", "/customer/payment/bbps/operators"),
            new EkoEndpoint(BbpsOperatorParameters, "GET", "/customer/payment/bbps/operator/{operator_id}/parameters"),
            new EkoEndpoint(BbpsDistrictDiscome, "GET", "/customer/payment/bbps/operators/190/district-discome"),
            new EkoEndpoint(BbpsOperatorCircle, "GET", "/customer/payment/bbps/recharge/{customer_mobile}/operator"),
            new EkoEndpoint(BbpsRechargePlans, "GET", "/customer/payment/bbps/recharge/{customer_mobile}/operator/plans"),
            new EkoEndpoint(BbpsFetchBill, "GET", "/customer/payment/bbps/bill"),
            new EkoEndpoint(BbpsPayBill, "POST", "/customer/payment/bbps", MovesMoney: true),

            new EkoEndpoint(OnboardUser, "POST", "/user/network/eps-agent"),
            new EkoEndpoint(ActivateUserService, "PUT", "/admin/network/agent/{user_code}/service/{service_code}/activate"),
            new EkoEndpoint(DeactivateUserService, "PUT", "/admin/network/agent/{user_code}/service/{service_code}/deactivate"),
            new EkoEndpoint(GetUserServices, "GET", "/user/account/services", NeedsUserCode: true),
            new EkoEndpoint(GetAllServices, "GET", "/tools/catalog/service-codes"),
            new EkoEndpoint(GetWalletBalance, "GET", "/user/account/balance/{customer_id}"),

            new EkoEndpoint(TransactionInquiry, "GET", "/tools/reference/transaction"),
            new EkoEndpoint(GetRefundOtp, "POST", "/customer/payment/refund/{tid}/otp"),
            new EkoEndpoint(InitiateRefund, "POST", "/customer/payment/refund/{tid}", MovesMoney: true),

            new EkoEndpoint(GetBanks, "GET", "/tools/reference/banks"),
            new EkoEndpoint(GetBankDetails, "GET", "/tools/reference/bank"),
            new EkoEndpoint(GetIfscDetails, "GET", "/tools/reference/banks/ifsc"),
        }.ToDictionary(e => e.Slug, StringComparer.OrdinalIgnoreCase);
    }
}
