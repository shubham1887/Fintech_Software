using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Fino.EkoApi.Configuration;
using Fino.EkoApi.Endpoints;
using Fino.EkoApi.Responses;
using Fino.EkoApi.Security;

namespace Fino.EkoApi.Services
{
    /// <summary>A file part for the one multipart endpoint (AePS activation's PAN / Aadhaar scans).</summary>
    public sealed record EkoFile(string FieldName, string FileName, byte[] Content, string ContentType);

    /// <summary>
    /// The generic EPS call: one endpoint slug + its arguments, exactly as Eko's own SDKs do it
    /// (<c>call(slug, params)</c>). Path placeholders are filled from the arguments; what is left
    /// goes into the query string for a GET and into a JSON body otherwise. Every call is signed
    /// fresh — a timestamp may not be reused (status 2485).
    /// </summary>
    public interface IEkoApiService
    {
        Task<EkoResponse> Call(string slug, IDictionary<string, object?> args, EkoCredentials credentials,
            IReadOnlyList<EkoFile>? files = null, CancellationToken ct = default);

        /// <summary>A fresh 10–20 character client_ref_id.</summary>
        string NewClientRefId(string prefix = "F");
    }

    public class EkoApiService : IEkoApiService
    {
        // A money call that has not answered in this long is treated as "sent, outcome unknown".
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);

        // Fields that must never reach a log line in clear.
        private static readonly HashSet<string> Secret = new(StringComparer.OrdinalIgnoreCase)
            { "aadhar", "piddata", "otp", "pan_card", "aadhar_front", "aadhar_back" };

        private readonly IHttpClientFactory _http;

        public EkoApiService(IHttpClientFactory http) => _http = http;

        public string NewClientRefId(string prefix = "F")
        {
            // prefix + yyMMddHHmmss + 5 random digits = 18 characters with a one-letter prefix.
            string p = string.IsNullOrWhiteSpace(prefix) ? "F" : prefix.Trim();
            if (p.Length > 3) p = p[..3];
            return p + DateTime.UtcNow.ToString("yyMMddHHmmss") + RandomNumberGenerator.GetInt32(0, 100000).ToString("D5");
        }

        public async Task<EkoResponse> Call(string slug, IDictionary<string, object?> args, EkoCredentials credentials,
            IReadOnlyList<EkoFile>? files = null, CancellationToken ct = default)
        {
            if (!EkoEndpoints.All.TryGetValue(slug, out var ep))
                return EkoResponse.NotSent($"Unknown Eko endpoint '{slug}'.");
            if (credentials == null || !credentials.IsComplete)
                return EkoResponse.NotSent("Eko credentials are incomplete (developer key, access key and initiator id are all required).");

            var values = new Dictionary<string, object?>(args ?? new Dictionary<string, object?>(), StringComparer.OrdinalIgnoreCase);
            if (!values.ContainsKey("initiator_id") || IsBlank(values["initiator_id"]))
                values["initiator_id"] = credentials.InitiatorId;
            if (ep.NeedsUserCode && (!values.ContainsKey("user_code") || IsBlank(values["user_code"])) &&
                !string.IsNullOrWhiteSpace(credentials.DefaultUserCode))
                values["user_code"] = credentials.DefaultUserCode;
            if (ep.Method != "GET" && (!values.ContainsKey("client_ref_id") || IsBlank(values["client_ref_id"])) &&
                slug is not (EkoEndpoints.UpiCashWithdrawal or EkoEndpoints.UpiCashWithdrawalStatus
                             or EkoEndpoints.GetRefundOtp or EkoEndpoints.InitiateRefund))
                values["client_ref_id"] = NewClientRefId();

            // Fill {placeholders} from the arguments; a placeholder left empty is a caller error.
            string path = ep.Path;
            foreach (var name in Placeholders(ep.Path))
            {
                if (!values.TryGetValue(name, out var v) || IsBlank(v))
                    return EkoResponse.NotSent($"'{name}' is required for {slug}.");
                path = path.Replace("{" + name + "}", Uri.EscapeDataString(Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty));
                values.Remove(name);
            }

            var rest = values.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            string url = credentials.EffectiveBaseUrl + path;
            string clientRef = rest.TryGetValue("client_ref_id", out var cr) ? Convert.ToString(cr) ?? string.Empty : string.Empty;

            HttpContent? content = null;
            if (ep.Method == "GET")
            {
                if (rest.Count > 0)
                    url += "?" + string.Join("&", rest.Select(kv =>
                        Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(Scalar(kv.Value))));
            }
            else if (ep.Multipart || (files != null && files.Count > 0))
            {
                // Eko's file endpoints take ONE form field named "form-data" holding every
                // non-file argument as a JSON object, plus one part per upload.
                var form = new MultipartFormDataContent();
                form.Add(new StringContent(JsonSerializer.Serialize(rest), Encoding.UTF8), "form-data");
                foreach (var f in files ?? Array.Empty<EkoFile>())
                {
                    var part = new ByteArrayContent(f.Content);
                    part.Headers.ContentType = new MediaTypeHeaderValue(string.IsNullOrWhiteSpace(f.ContentType) ? "application/octet-stream" : f.ContentType);
                    form.Add(part, f.FieldName, f.FileName);
                }
                content = form;
            }
            else
            {
                content = new StringContent(JsonSerializer.Serialize(rest), Encoding.UTF8, "application/json");
            }

            string summary = ep.Method + " " + MaskUrl(url) + (ep.Method == "GET" ? string.Empty : " " + JsonSerializer.Serialize(Masked(rest)));

            using var request = new HttpRequestMessage(new HttpMethod(ep.Method), url) { Content = content };
            string ts = EkoSigner.Timestamp();
            request.Headers.TryAddWithoutValidation("developer_key", credentials.DeveloperKey.Trim());
            request.Headers.TryAddWithoutValidation("secret-key", EkoSigner.SecretKey(credentials.AccessKey.Trim(), ts));
            request.Headers.TryAddWithoutValidation("secret-key-timestamp", ts);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            HttpResponseMessage response;
            string raw;
            try
            {
                var client = _http.CreateClient("Fino.EkoApi");
                client.Timeout = Timeout;
                response = await client.SendAsync(request, ct);
                raw = await response.Content.ReadAsStringAsync(ct);
            }
            catch (Exception ex)
            {
                // Sent (or may have been) and no answer: the caller must treat a money call as PENDING.
                return new EkoResponse
                {
                    Attempted = true,
                    Received = false,
                    HttpStatus = 0,
                    Message = ex is TaskCanceledException ? "Eko did not answer in time." : "Eko could not be reached: " + ex.Message,
                    RequestSummary = summary,
                    ClientRefId = clientRef
                };
            }

            return Parse((int)response.StatusCode, raw, summary, clientRef);
        }

        internal static EkoResponse Parse(int http, string raw, string summary, string clientRef)
        {
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(raw) ? "null" : raw);
                var root = doc.RootElement.Clone();
                if (root.ValueKind != JsonValueKind.Object)
                    return Unreadable(http, raw, summary, clientRef);

                int? status = Int(root, "status");
                JsonElement? data = root.TryGetProperty("data", out var d) ? d.Clone() : null;
                string message = root.TryGetProperty("message", out var m) ? EkoResponse.AsString(m) : string.Empty;
                if (string.IsNullOrWhiteSpace(message) && data is { ValueKind: JsonValueKind.Object } dd &&
                    dd.TryGetProperty("description", out var desc))
                    message = EkoResponse.AsString(desc);

                return new EkoResponse
                {
                    Attempted = true,
                    Received = status.HasValue,
                    HttpStatus = http,
                    Status = status,
                    ResponseStatusId = Int(root, "response_status_id"),
                    ResponseTypeId = Int(root, "response_type_id"),
                    Message = message,
                    Raw = raw,
                    RequestSummary = summary,
                    ClientRefId = clientRef,
                    Envelope = root,
                    Data = data
                };
            }
            catch (JsonException)
            {
                return Unreadable(http, raw, summary, clientRef);
            }
        }

        private static EkoResponse Unreadable(int http, string raw, string summary, string clientRef) => new()
        {
            Attempted = true,
            Received = false,
            HttpStatus = http,
            Message = http >= 400 ? $"Eko returned HTTP {http}." : "Eko's reply could not be read.",
            Raw = raw,
            RequestSummary = summary,
            ClientRefId = clientRef
        };

        private static int? Int(JsonElement root, string name)
        {
            if (!root.TryGetProperty(name, out var v)) return null;
            if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) return i;
            if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var s)) return s;
            return null;
        }

        private static IEnumerable<string> Placeholders(string path)
        {
            int i = 0;
            while ((i = path.IndexOf('{', i)) >= 0)
            {
                int j = path.IndexOf('}', i);
                if (j < 0) yield break;
                yield return path.Substring(i + 1, j - i - 1);
                i = j + 1;
            }
        }

        private static bool IsBlank(object? v) => v == null || string.IsNullOrWhiteSpace(Convert.ToString(v));

        private static string Scalar(object? v) => v switch
        {
            null => string.Empty,
            string s => s,
            bool b => b ? "true" : "false",
            IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
            _ => JsonSerializer.Serialize(v)
        };

        private static Dictionary<string, object?> Masked(Dictionary<string, object?> values) =>
            values.ToDictionary(kv => kv.Key, kv => Secret.Contains(kv.Key) ? (object?)"****" : kv.Value);

        private static string MaskUrl(string url)
        {
            // Query strings carry no secrets on the endpoints in scope; keep them for tracing.
            return url;
        }
    }
}
