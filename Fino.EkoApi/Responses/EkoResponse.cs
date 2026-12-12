using System.Globalization;
using System.Text.Json;

namespace Fino.EkoApi.Responses
{
    /// <summary>
    /// One EPS reply. EPS wraps every answer in the same envelope — status (0 = success),
    /// response_status_id, response_type_id, message, data — but a few flows put the
    /// response_type_id in <c>status</c> too (a refund OTP comes back with status 2133), so
    /// callers branch on <see cref="ResponseTypeId"/> where the docs say to, not on Status alone.
    /// </summary>
    public sealed class EkoResponse
    {
        /// <summary>False = never left this server (missing credentials, bad argument).</summary>
        public bool Attempted { get; init; }

        /// <summary>True when a JSON envelope with a numeric status came back.</summary>
        public bool Received { get; init; }

        /// <summary>0 when no HTTP response arrived (timeout / network).</summary>
        public int HttpStatus { get; init; }

        public int? Status { get; init; }
        public int? ResponseStatusId { get; init; }
        public int? ResponseTypeId { get; init; }
        public string Message { get; init; } = string.Empty;

        /// <summary>The body exactly as Eko sent it.</summary>
        public string Raw { get; init; } = string.Empty;

        /// <summary>Method + URL + body with secrets and Aadhaar removed — safe for the provider log.</summary>
        public string RequestSummary { get; init; } = string.Empty;

        /// <summary>The client_ref_id this call went with (generated when the caller gave none).</summary>
        public string ClientRefId { get; init; } = string.Empty;

        public JsonElement? Envelope { get; init; }
        public JsonElement? Data { get; init; }

        public bool IsSuccess => Received && Status == 0;

        /// <summary>
        /// Eko answered and plainly refused: an HTTP 4xx, or an envelope with a non-zero status
        /// and no transaction id. Nothing moved. A timeout, a 5xx or anything unreadable is NOT
        /// this — the money may have moved, and only an enquiry can say.
        /// </summary>
        public bool IsClearRejection =>
            (HttpStatus >= 400 && HttpStatus < 500) ||
            (Received && Status != 0 && string.IsNullOrWhiteSpace(Str("tid")) && string.IsNullOrWhiteSpace(Str("tx_status")));

        /// <summary>A string field from <c>data</c>, or from the envelope's top level.</summary>
        public string Str(string name)
        {
            if (Data is { ValueKind: JsonValueKind.Object } d && d.TryGetProperty(name, out var v)) return AsString(v);
            if (Envelope is { ValueKind: JsonValueKind.Object } e && e.TryGetProperty(name, out var t)) return AsString(t);
            return string.Empty;
        }

        public decimal Dec(string name) =>
            decimal.TryParse(Str(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0m;

        public string TxStatus => Str("tx_status");
        public string Tid => Str("tid");
        public string BankRef => Str("bank_ref_num");

        /// <summary>A name/value pair from the top-level <c>dependent_params</c> array (operator detect).</summary>
        public string DependentParam(string name)
        {
            if (Envelope is not { ValueKind: JsonValueKind.Object } e ||
                !e.TryGetProperty("dependent_params", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return string.Empty;
            foreach (var item in arr.EnumerateArray())
                if (item.ValueKind == JsonValueKind.Object &&
                    item.TryGetProperty("name", out var n) && AsString(n) == name &&
                    item.TryGetProperty("value", out var val))
                    return AsString(val);
            return string.Empty;
        }

        internal static string AsString(JsonElement v) => v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? string.Empty,
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
            _ => v.GetRawText()
        };

        public static EkoResponse NotSent(string reason, string summary = "") => new()
        {
            Attempted = false,
            Message = reason,
            RequestSummary = summary
        };
    }
}
