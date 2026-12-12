namespace Fino.EkoApi.Configuration
{
    /// <summary>
    /// Everything one Eko account needs, supplied per call by the host (it reads them off its own
    /// provider row) so one build serves many clients. Nothing here is read from appsettings.
    /// </summary>
    public class EkoCredentials
    {
        public const string ProductionUrl = "https://api.eko.in/ekoicici/v3";
        public const string SandboxUrl = "https://staging.eko.in/ekoapi/v3";

        /// <summary>Blank = production. Put <see cref="SandboxUrl"/> here for UAT.</summary>
        public string BaseUrl { get; set; } = string.Empty;

        /// <summary>Sent as the developer_key header.</summary>
        public string DeveloperKey { get; set; } = string.Empty;

        /// <summary>Never sent. Only used to sign each request (secret-key).</summary>
        public string AccessKey { get; set; } = string.Empty;

        /// <summary>The API user's registered mobile — the initiator_id on every call.</summary>
        public string InitiatorId { get; set; } = string.Empty;

        /// <summary>
        /// The account's own user_code, used when a call needs one and the retailer has none of
        /// their own yet (DMT-Fino's Get Sender asks for it).
        /// </summary>
        public string DefaultUserCode { get; set; } = string.Empty;

        /// <summary>
        /// Fingpay's RSA public key (Base64 X.509 SubjectPublicKeyInfo). Only the Fingpay AePS
        /// calls need it; Fingpay has no UAT, so there is no test key.
        /// </summary>
        public string AadhaarPublicKey { get; set; } = string.Empty;

        public string EffectiveBaseUrl =>
            (string.IsNullOrWhiteSpace(BaseUrl) ? ProductionUrl : BaseUrl.Trim()).TrimEnd('/');

        public bool IsComplete =>
            !string.IsNullOrWhiteSpace(DeveloperKey) &&
            !string.IsNullOrWhiteSpace(AccessKey) &&
            !string.IsNullOrWhiteSpace(InitiatorId);
    }
}
