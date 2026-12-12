namespace FintechApp.Security
{
    /// <summary>
    /// Everything under "Security" in appsettings. Every value has a working default here, so an
    /// installation whose appsettings has no "Security" section at all is still protected — and a
    /// client that needs a check off (no GPS on their counters, staff behind a corporate VPN) turns
    /// it off in configuration, never in code.
    /// </summary>
    public class SecurityOptions
    {
        public const string Section = "Security";

        public HeaderOptions Headers { get; set; } = new();
        public RateLimitOptions RateLimit { get; set; } = new();
        public MaskingOptions Masking { get; set; } = new();
        public LoginOptions Login { get; set; } = new();
        public AuditOptions Audit { get; set; } = new();

        /// <summary>Reverse proxies (IP or CIDR) whose X-Forwarded-For is believed. Loopback always is.</summary>
        public string[] TrustedProxies { get; set; } = [];
        /// <summary>Also believe X-Forwarded-For from private-range (10/8, 172.16/12, 192.168/16) peers — a LAN or container proxy.</summary>
        public bool TrustPrivateNetworkProxies { get; set; } = true;
        /// <summary>Also believe CF-Connecting-IP / X-Forwarded-For when the peer is a Cloudflare edge.</summary>
        public bool TrustCloudflare { get; set; } = true;

        /// <summary>Largest request body accepted, in megabytes (uploads included).</summary>
        public int MaxRequestBodyMb { get; set; } = 30;
        /// <summary>Refuse URLs carrying script tags, null bytes or path traversal before they reach a controller.</summary>
        public bool RejectMaliciousUrls { get; set; } = true;

        public class HeaderOptions
        {
            public bool Enabled { get; set; } = true;
            public bool Hsts { get; set; } = true;
            public int HstsMaxAgeDays { get; set; } = 365;
            /// <summary>Blank = the built-in policy written for this panel. Set to "off" to send none.</summary>
            public string PanelContentSecurityPolicy { get; set; } = string.Empty;
            public string ApiContentSecurityPolicy { get; set; } = string.Empty;
        }

        public class RateLimitOptions
        {
            public bool Enabled { get; set; } = true;
            /// <summary>Sign-in / OTP / forgot-password attempts allowed per IP per window.</summary>
            public int AuthPermitLimit { get; set; } = 15;
            public int AuthWindowSeconds { get; set; } = 60;
            /// <summary>Everything else, per signed-in user (or per IP when anonymous) per window.</summary>
            public int GlobalPermitLimit { get; set; } = 900;
            public int GlobalWindowSeconds { get; set; } = 60;
            /// <summary>Extra path prefixes that are never limited, on top of the built-in callback/Hangfire/health/B2B list.</summary>
            public string[] ExemptPathPrefixes { get; set; } = [];
            public string Message { get; set; } = "Too many requests. Please wait a moment and try again.";
        }

        public class MaskingOptions
        {
            /// <summary>Mask secrets and identity numbers in the application log files.</summary>
            public bool AppLogs { get; set; } = true;
            /// <summary>
            /// What is masked in the provider request/response log before it is stored:
            ///   Secrets — passwords, tokens, auth keys, PINs, OTPs, plus Aadhaar / PAN / card numbers (default);
            ///   Full    — the above plus account and mobile numbers (support loses the ability to search the log by them);
            ///   Off     — store exactly what was sent and received.
            /// </summary>
            public string ProviderLogs { get; set; } = "Secrets";
            /// <summary>Mask Aadhaar / PAN / account / mobile in the provider log screens for anyone who is not admin or support.</summary>
            public bool ApiResponsesForNonAdmin { get; set; } = true;
        }

        public class AuditOptions
        {
            public bool Enabled { get; set; } = true;
        }

        public class LoginOptions
        {
            /// <summary>Refuse a sign-in that carries no latitude/longitude.</summary>
            public bool RequireLocation { get; set; } = true;
            public string LocationRequiredMessage { get; set; } =
                "Location is required to sign in. Please allow location access for this site/app and try again.";

            /// <summary>Refuse a sign-in from a Tor exit node, or from an address the reputation provider flags as VPN/proxy.</summary>
            public bool BlockVpn { get; set; } = true;
            public string VpnBlockedMessage { get; set; } =
                "Sign-in from a VPN, proxy or Tor network is not allowed. Please disconnect it and try again.";

            public bool TorCheckEnabled { get; set; } = true;
            public string TorListUrl { get; set; } = "https://check.torproject.org/torbulkexitlist";
            public int TorRefreshHours { get; set; } = 6;

            public IpReputationOptions IpReputation { get; set; } = new();

            /// <summary>Addresses (IP or CIDR) that skip the VPN/Tor check and the per-IP lockout. The admin's own list lives in the database (Security/IpRule).</summary>
            public string[] WhitelistIPs { get; set; } = [];

            public LockoutOptions Lockout { get; set; } = new();
        }

        public class IpReputationOptions
        {
            /// <summary>No key, no lookups: the check is simply off until a key is entered.</summary>
            public string ApiKey { get; set; } = string.Empty;
            /// <summary>{ip} and {key} are substituted. Default is proxycheck.io v2.</summary>
            public string UrlTemplate { get; set; } = "https://proxycheck.io/v2/{ip}?key={key}&vpn=1";
            /// <summary>Response fragments (case-insensitive) that mean "this is a VPN/proxy". Matched after whitespace is stripped.</summary>
            public string[] FlaggedMarkers { get; set; } = ["\"proxy\":\"yes\"", "\"vpn\":\"yes\"", "\"proxy\":true", "\"vpn\":true", "\"tor\":true"];
            public int TimeoutSeconds { get; set; } = 3;
            public int CacheMinutes { get; set; } = 360;
        }

        public class LockoutOptions
        {
            public bool Enabled { get; set; } = true;
            public int MaxFailedPerUser { get; set; } = 5;
            public int MaxFailedPerIp { get; set; } = 30;
            /// <summary>Failures are counted over this many minutes, and a lock lasts as long.</summary>
            public int LockoutMinutes { get; set; } = 15;
            public string Message { get; set; } =
                "Too many failed sign-in attempts. Please try again after {minutes} minutes.";
        }
    }
}
