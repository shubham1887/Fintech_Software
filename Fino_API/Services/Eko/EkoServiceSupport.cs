using System.Text.Json;
using Fino.EkoApi.Responses;
using FintechApp.Entities;
using FintechApp.Helpers;
using FintechApp.Interfaces.Repositories;

namespace FintechApp.Services.Eko
{
    /// <summary>
    /// What every Eko endpoint hands back to the panel / app: Eko's own outcome, untouched, so
    /// the screen can branch on <see cref="ResponseTypeId"/> exactly as Eko's docs describe
    /// (e.g. 2134 = sender needs biometric eKYC, 2129 = only the OTP is left).
    /// </summary>
    public sealed class EkoResult
    {
        public bool Success { get; set; }
        public int? Status { get; set; }
        public int? ResponseTypeId { get; set; }
        public string Message { get; set; } = string.Empty;
        public JsonElement? Data { get; set; }
        /// <summary>Eko's param_attributes / dependent_params blocks, for the lookup endpoints.</summary>
        public JsonElement? ParamAttributes { get; set; }
        public JsonElement? DependentParams { get; set; }
        /// <summary>Our own transaction id, for calls that created one (AePS, UPI cash).</summary>
        public int TransactionMasterID { get; set; }
        public string TransactionStatus { get; set; } = string.Empty;

        public static EkoResult From(EkoResponse r)
        {
            var result = new EkoResult
            {
                // Some steps succeed with status = their response type (a refund OTP is 2133), so
                // screens branch on ResponseTypeId; Success is only the plain "status 0" case.
                Success = r.Received && r.Status == 0,
                Status = r.Status,
                ResponseTypeId = r.ResponseTypeId,
                Message = r.Message,
                Data = r.Data,
            };
            if (r.Envelope is { ValueKind: JsonValueKind.Object } e)
            {
                if (e.TryGetProperty("param_attributes", out var pa)) result.ParamAttributes = pa.Clone();
                if (e.TryGetProperty("dependent_params", out var dp)) result.DependentParams = dp.Clone();
            }
            if (!r.Received && string.IsNullOrWhiteSpace(result.Message)) result.Message = "Eko did not answer.";
            return result;
        }

        public static EkoResult Fail(string message) => new() { Success = false, Message = message };
    }

    /// <summary>Writes an Eko exchange to the provider log. Never throws.</summary>
    public sealed class EkoLog
    {
        private readonly IProviderRequestResponseLogRepository _repo;
        private readonly Logger _logger = new();

        public EkoLog(IProviderRequestResponseLogRepository repo) => _repo = repo;

        public async Task Write(int providerID, int userID, int transactionID, int serviceID, string ip,
            string through, EkoResponse reply)
        {
            try
            {
                string request = reply.RequestSummary ?? string.Empty;
                string response = string.IsNullOrWhiteSpace(reply.Raw) ? reply.Message : reply.Raw;
                await _repo.Insert(new ProviderRequestResponseLog
                {
                    ProviderID = providerID,
                    UserID = userID > 0 ? userID : null,
                    TransactionID = transactionID,
                    ServiceID = serviceID,
                    IPAddress = ip ?? string.Empty,
                    Through = through,
                    Request = request.Length > 8000 ? request[..8000] : request,
                    Response = response.Length > 8000 ? response[..8000] : response,
                    DateTime = DateTime.Now,
                    UpdatedateTime = DateTime.Now
                });
            }
            catch (Exception ex) { _logger.Write(ex); }
        }
    }

    /// <summary>A postal address in the shape Eko's onboarding calls want.</summary>
    public class EkoAddress
    {
        public string Line { get; set; } = string.Empty;
        public string City { get; set; } = string.Empty;
        public string State { get; set; } = string.Empty;
        public string StateId { get; set; } = string.Empty;
        public string Pincode { get; set; } = string.Empty;
        public string District { get; set; } = string.Empty;
        public string Area { get; set; } = string.Empty;

        public Dictionary<string, string> ForSender() => new()
        {
            ["line"] = Line, ["city"] = City, ["state"] = State,
            ["pincode"] = Pincode, ["district"] = District, ["area"] = Area
        };

        public Dictionary<string, string> ForAeps() => new()
        {
            ["line"] = Line, ["city"] = City, ["state"] = State,
            ["state_id"] = StateId, ["pincode"] = Pincode
        };
    }
}
