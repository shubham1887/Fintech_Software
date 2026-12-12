using System.Text;
using System.Text.Json;
using Fino.RabiPayApi.Configuration;
using Fino.RabiPayApi.Interfaces;
using Fino.RabiPayApi.Messages;
using Fino.RabiPayApi.Repositories;
using Fino.RabiPayApi.Requests;
using Fino.RabiPayApi.Responses;
using Microsoft.Extensions.Configuration;

namespace Fino.RabiPayApi.Services
{
    // Builds api.rabipay.in endpoint URLs, signs the two HS256 tokens every call carries, and
    // delegates the HTTP exchange to IRabiPayApiClient. Endpoint paths and payload field names match
    // the provider specification exactly. Credentials come from the optional per-call override (the
    // active payout gateway row) when supplied, otherwise from the "RabiPayApi" configuration
    // section - fully dynamic either way.
    public class RabiPayApiService : IRabiPayApiService
    {
        private const string DefaultBaseUrl = "https://api.rabipay.in/api/v1/gateway";
        private const string SandboxSegment = "sandbox";
        private const string PayoutPath = "fund-transfer";
        private const string StatusPath = "fund-transfer/status";
        private const string BalancePath = "fund-transfer/balance";
        private const string BearerPrefix = "Bearer ";
        private const int RemarkMaxLength = 250;
        private const int MobileLength = 10;
        private const int OrderIDMaxLength = 100;
        private const int AccountMinLength = 5;
        private const int AccountMaxLength = 18;

        // RabiPay's documented IFSC shape: four letters, a zero, six letters or digits.
        private static readonly System.Text.RegularExpressions.Regex IfscPattern =
            new("^[A-Z]{4}0[A-Z0-9]{6}$", System.Text.RegularExpressions.RegexOptions.Compiled);

        private readonly IRabiPayApiClient _client;
        private readonly IConfiguration _config;

        public RabiPayApiService(IRabiPayApiClient client, IConfiguration config)
        {
            _client = client;
            _config = config;
        }

        // Resolve effective options: start from the "RabiPayApi" config section, then overlay any
        // non-blank fields from the per-call credentials override.
        private RabiPayApiOptions Options(RabiPayCredentials? creds)
        {
            var o = new RabiPayApiOptions();
            _config.GetSection(RabiPayApiOptions.SectionName).Bind(o);

            if (creds != null)
            {
                if (!string.IsNullOrWhiteSpace(creds.BaseUrl)) o.BaseUrl = creds.BaseUrl;
                if (!string.IsNullOrWhiteSpace(creds.ClientID)) o.ClientID = creds.ClientID;
                if (!string.IsNullOrWhiteSpace(creds.ClientSecret)) o.ClientSecret = creds.ClientSecret;
                if (!string.IsNullOrWhiteSpace(creds.WebhookSecret)) o.WebhookSecret = creds.WebhookSecret;
                if (creds.UseSandbox.HasValue) o.UseSandbox = creds.UseSandbox.Value;
            }

            if (string.IsNullOrWhiteSpace(o.BaseUrl)) o.BaseUrl = DefaultBaseUrl;
            o.BaseUrl = o.BaseUrl.TrimEnd('/');

            // An operator who pastes the sandbox URL into the provider row has already said what they
            // want; appending /sandbox again would 404 and read as "the provider is down".
            if (o.BaseUrl.EndsWith("/" + SandboxSegment, StringComparison.OrdinalIgnoreCase))
            {
                o.BaseUrl = o.BaseUrl[..^(SandboxSegment.Length + 1)];
                o.UseSandbox = true;
            }

            return o;
        }

        private static string Url(RabiPayApiOptions o, string path) =>
            o.UseSandbox ? $"{o.BaseUrl}/{SandboxSegment}/{path}" : $"{o.BaseUrl}/{path}";

        public Task<RabiPayApiResponse> SendPayout(PayoutRequest request, RabiPayCredentials? creds = null)
        {
            var o = Options(creds);
            if (NotConfigured(o)) return Refuse(RabiPay.Message.NotConfigured);

            string name = Letters(request.AccountHolderName);
            string bank = Letters(request.BankName);
            string mobile = Mobile(request.Mobile);
            string account = Digits(request.AccountNumber);
            string ifsc = (request.IFSC ?? string.Empty).Trim().ToUpperInvariant();
            // RabiPay truncates decimals itself; doing it here means the amount we record as sent is
            // the amount that was sent, instead of a rupee the retailer was charged and nobody paid.
            long amount = (long)decimal.Truncate(request.Amount);

            // Every rule below is one RabiPay enforces with a 400 after the call. Checking it here
            // first is the same refusal - no money moves either way - but it is reported in our own
            // words and never costs a round trip with a 5-second token.
            if (string.IsNullOrWhiteSpace(request.OrderID)) return Refuse(RabiPay.Message.OrderIDRequired);
            if (request.OrderID.Trim().Length > OrderIDMaxLength) return Refuse(RabiPay.Message.OrderIDTooLong);
            if (account.Length == 0) return Refuse(RabiPay.Message.AccountNumberRequired);
            if (account.Length < AccountMinLength || account.Length > AccountMaxLength)
                return Refuse(RabiPay.Message.AccountNumberInvalid);
            if (ifsc.Length == 0) return Refuse(RabiPay.Message.IFSCRequired);
            if (!IfscPattern.IsMatch(ifsc)) return Refuse(RabiPay.Message.IFSCInvalid);
            if (name.Length == 0) return Refuse(RabiPay.Message.BeneficiaryNameRequired);
            if (mobile.Length != MobileLength) return Refuse(RabiPay.Message.MobileRequired);
            if (amount < 1) return Refuse(RabiPay.Message.AmountRequired);

            var payload = new Dictionary<string, object?>
            {
                ["order_id"] = request.OrderID.Trim(),
                ["payment_method"] = PaymentMethod(request.PaymentMethod),
                ["account_holder_name"] = name,
                ["account_number"] = account,
                ["ifsc_code"] = ifsc,
                ["mobile"] = mobile,
                ["amount"] = amount,
                ["account_type"] = AccountType(request.AccountType),
                ["remark"] = Remark(request.Remark)
            };

            // bank_name is optional at RabiPay: left out, it is filled from the IFSC's bank code. A
            // name we do have is sent as-is (it is what the beneficiary's statement will show), and
            // one we do not is omitted rather than sent blank, so a payout from a screen that never
            // asked for the bank still goes through.
            if (bank.Length > 0) payload["bank_name"] = bank;

            return Post(o, PayoutPath, payload);
        }

        public Task<RabiPayApiResponse> GetPayoutStatus(PayoutStatusRequest request, RabiPayCredentials? creds = null)
        {
            var o = Options(creds);
            if (NotConfigured(o)) return Refuse(RabiPay.Message.NotConfigured);

            bool hasTransaction = !string.IsNullOrWhiteSpace(request.TransactionID);
            bool hasOrder = !string.IsNullOrWhiteSpace(request.OrderID);
            if (!hasTransaction && !hasOrder) return Refuse(RabiPay.Message.ReferenceRequired);

            // Sending both is allowed and transaction_id wins upstream, but a stale pair is a quiet
            // way to ask about the wrong transfer. Send the one that identifies it exactly.
            var payload = new Dictionary<string, object?>();
            if (hasTransaction) payload["transaction_id"] = request.TransactionID.Trim();
            else payload["order_id"] = request.OrderID.Trim();

            return Post(o, StatusPath, payload);
        }

        public Task<RabiPayApiResponse> GetBalance(RabiPayCredentials? creds = null)
        {
            var o = Options(creds);
            if (NotConfigured(o)) return Refuse(RabiPay.Message.NotConfigured);

            // GET: the two headers and nothing else - no body, no encrypted_payload.
            return _client.Send(HttpMethod.Get, Url(o, BalancePath), o.ClientID,
                Security.RabiPayJwt.AuthToken(o.ClientID, o.ClientSecret), null, o.TimeoutSeconds);
        }

        public RabiPayCallbackResult ParseCallback(string? authorizationHeader, string rawBody, RabiPayCredentials? creds = null)
        {
            var o = Options(creds);

            string token = (authorizationHeader ?? string.Empty).Trim();
            if (token.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
                token = token[BearerPrefix.Length..].Trim();

            // A callback settles or refunds a transaction. Without a secret configured we cannot tell
            // RabiPay from anyone who found the URL, so there is nothing safe to do but refuse.
            if (string.IsNullOrWhiteSpace(o.WebhookSecret) || token.Length == 0)
                return RabiPayCallbackResult.Reject(RabiPay.Message.CallbackUnsigned);

            if (!Security.RabiPayJwt.TryVerify(token, o.WebhookSecret, out _))
                return RabiPayCallbackResult.Reject(RabiPay.Message.CallbackSignatureInvalid);

            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(rawBody) ? "{}" : rawBody);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    return RabiPayCallbackResult.Reject(RabiPay.Message.InvalidResponse);

                var body = RabiPayApiClient.Map(doc.RootElement);
                return new RabiPayCallbackResult
                {
                    Verified = true,
                    Message = RabiPay.Message.CallbackVerified,
                    OrderID = RabiPayApiClient.Str(body, "order_id"),
                    TransactionID = RabiPayApiClient.Str(body, "transaction_id"),
                    Status = RabiPayApiClient.Str(body, "status").Trim().ToUpperInvariant(),
                    UtrNumber = RabiPayApiClient.Str(body, "utr_number"),
                    Amount = RabiPayApiClient.Dec(body, "amount"),
                    RefundStatus = RabiPayApiClient.Str(body, "refund_status"),
                    RefundTransactionID = RabiPayApiClient.Str(body, "refund_transaction_id"),
                    Description = RabiPayApiClient.Str(body, "message")
                };
            }
            catch (JsonException)
            {
                return RabiPayCallbackResult.Reject(RabiPay.Message.InvalidResponse);
            }
        }

        // Both tokens are minted here, immediately before the call, because RabiPay rejects anything
        // whose iat is more than five seconds old.
        private Task<RabiPayApiResponse> Post(RabiPayApiOptions o, string path, Dictionary<string, object?> payload)
        {
            string authToken = Security.RabiPayJwt.AuthToken(o.ClientID, o.ClientSecret);
            string encrypted = Security.RabiPayJwt.Sign(payload, o.ClientSecret);
            string body = JsonSerializer.Serialize(new { encrypted_payload = encrypted });

            return _client.Send(HttpMethod.Post, Url(o, path), o.ClientID, authToken, body, o.TimeoutSeconds);
        }

        private static bool NotConfigured(RabiPayApiOptions o) =>
            string.IsNullOrWhiteSpace(o.ClientID) || string.IsNullOrWhiteSpace(o.ClientSecret);

        // A refusal, not an outage: nothing was sent, so the caller may fail the transfer and refund
        // rather than leave it pending.
        private static Task<RabiPayApiResponse> Refuse(string message) =>
            Task.FromResult(RabiPayApiResponse.Fail(message));

        // RabiPay strips everything but letters and spaces from the name and the bank before it
        // validates them, then stores what is left. Doing the same here keeps our record of the
        // beneficiary identical to theirs, and turns "rejected after sending" into a local check.
        private static string Letters(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;

            var sb = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                if (char.IsLetter(c)) sb.Append(c);
                else if (char.IsWhiteSpace(c) || c == '.' || c == '-') sb.Append(' ');
            }

            return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }

        // Exactly ten digits. A stored "+91 98765 43210" is the same number, and refusing it here
        // would be our formatting rule, not the bank's.
        private static string Mobile(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;

            var digits = new StringBuilder(value.Length);
            foreach (char c in value) if (char.IsDigit(c)) digits.Append(c);

            string number = digits.ToString();
            return number.Length > MobileLength ? number[^MobileLength..] : number;
        }

        // Digits only. An account number typed with spaces or dashes is the same account; RabiPay
        // would refuse the formatting, not the account.
        private static string Digits(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            var sb = new StringBuilder(value.Length);
            foreach (char c in value) if (char.IsDigit(c)) sb.Append(c);
            return sb.ToString();
        }

        // Payout runs on the bank rails only. A transfer asked for over UPI has no equivalent here,
        // so it goes IMPS - instant, same as UPI would have been - rather than being refused.
        private static string PaymentMethod(string? value)
        {
            string method = (value ?? string.Empty).Trim().ToUpperInvariant();
            return method switch
            {
                RabiPay.PaymentMethod.NEFT => RabiPay.PaymentMethod.NEFT,
                RabiPay.PaymentMethod.RTGS => RabiPay.PaymentMethod.RTGS,
                _ => RabiPay.PaymentMethod.IMPS
            };
        }

        private static string AccountType(string? value) =>
            (value ?? string.Empty).Trim().StartsWith("cur", StringComparison.OrdinalIgnoreCase)
                ? RabiPay.AccountType.Current
                : RabiPay.AccountType.Saving;

        // Required upstream, 1-250 characters. An empty remark would fail validation after the call,
        // so it is filled here with something a reconciler can actually use.
        private static string Remark(string? value)
        {
            string remark = (value ?? string.Empty).Trim();
            if (remark.Length == 0) remark = DefaultRemark;
            return remark.Length > RemarkMaxLength ? remark[..RemarkMaxLength] : remark;
        }

        private const string DefaultRemark = "Payout";
    }
}
