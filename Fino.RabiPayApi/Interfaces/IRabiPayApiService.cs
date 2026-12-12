using Fino.RabiPayApi.Configuration;
using Fino.RabiPayApi.Requests;
using Fino.RabiPayApi.Responses;

namespace Fino.RabiPayApi.Interfaces
{
    // Service layer: typed payout operations over api.rabipay.in. Signs the auth token and the
    // encrypted_payload, builds the endpoint URL, delegates the transport to IRabiPayApiClient and
    // parses the reply into RabiPayApiResponse. Credentials resolve from the optional per-call
    // `creds` override when supplied (e.g. the active payout gateway row), otherwise from the
    // static "RabiPayApi" configuration section.
    public interface IRabiPayApiService
    {
        // Initiate a payout (POST /fund-transfer). The reply is ALWAYS "pending" — the outcome
        // arrives on the webhook, or from GetPayoutStatus.
        Task<RabiPayApiResponse> SendPayout(PayoutRequest request, RabiPayCredentials? creds = null);

        // Status enquiry (POST /fund-transfer/status), by RabiPay's transaction id or our order id.
        Task<RabiPayApiResponse> GetPayoutStatus(PayoutStatusRequest request, RabiPayCredentials? creds = null);

        // Wallet enquiry (GET /fund-transfer/balance) — spendable balance plus the amount held
        // against payouts still in flight.
        Task<RabiPayApiResponse> GetBalance(RabiPayCredentials? creds = null);

        // Verify and read a payout webhook. `authorizationHeader` is the raw Authorization header
        // the push arrived with; the JWT inside it is signed with the webhook secret, NOT the
        // client secret.
        RabiPayCallbackResult ParseCallback(string? authorizationHeader, string rawBody, RabiPayCredentials? creds = null);
    }
}
