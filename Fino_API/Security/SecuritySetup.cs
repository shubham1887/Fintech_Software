using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Threading.RateLimiting;
using FintechApp.Helpers;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Newtonsoft.Json;

namespace FintechApp.Security
{
    /// <summary>
    /// Wires the security layer into the host: options, the audit and sign-in-guard services, rate
    /// limiting, body-size limits, response headers. Kept out of Program.cs so that file stays a
    /// list of registrations and this stays the one place the security posture is decided.
    /// </summary>
    public static class SecuritySetup
    {
        // ── Paths ───────────────────────────────────────────────────────────────────────────
        // Inbound provider callbacks / webhooks, the Hangfire dashboard, the health probe and the
        // signed B2B gateway. None of these may be rate limited or URL-screened: a provider that is
        // told 429 does not retry politely, it leaves the transaction pending; the B2B gateway has
        // its own credential, signature and nonce gate and carries a partner's whole traffic from
        // one address.
        private static readonly string[] BuiltInExemptPrefixes =
        {
            "/api/Callback", "/api/ECollectionCallback", "/api/OnboardingCallback", "/api/PaySwiffCallback",
            "/hangfire", "/health", "/api/v1/",
        };

        // Where credentials are guessed: sign-in, second factor, OTP send / verify, password reset.
        private static readonly string[] AuthPaths =
        {
            "/api/Auth/login", "/api/Auth/login-2fa", "/api/Auth/ForgotPasswordGenerateOTP", "/api/Auth/ForgotPasswordVerifyOTP",
            "/api/Credential/Login", "/api/Credential/VerifyTwoFAatLogin", "/api/Credential/ForgotPassword",
            "/api/Credential/ForgotPasswordGenerateOTP", "/api/Credential/VerifyForgotPasswordOTP", "/api/Credential/VerifyMpin",
            "/api/OTP/Send",
        };

        public static bool IsExempt(PathString path, SecurityOptions options)
        {
            var value = path.Value ?? string.Empty;
            foreach (var p in BuiltInExemptPrefixes)
                if (value.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return true;
            foreach (var p in options.RateLimit.ExemptPathPrefixes)
                if (!string.IsNullOrWhiteSpace(p) && value.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static bool IsAuthPath(PathString path)
        {
            var value = (path.Value ?? string.Empty).TrimEnd('/');
            foreach (var p in AuthPaths)
                if (value.Equals(p, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // ── Services ────────────────────────────────────────────────────────────────────────

        public static SecurityOptions AddFintechSecurity(this WebApplicationBuilder builder)
        {
            var section = builder.Configuration.GetSection(SecurityOptions.Section);
            builder.Services.Configure<SecurityOptions>(section);
            var options = section.Get<SecurityOptions>() ?? new SecurityOptions();

            ClientNetwork.Configure(options);
            Logger.MaskSensitiveData = options.Masking.AppLogs;
            ProviderLogMasking.Level = SensitiveDataMasker.ParseLevel(options.Masking.ProviderLogs);
            ProviderLogMasking.MaskForNonAdmin = options.Masking.ApiResponsesForNonAdmin;

            builder.Services.AddSingleton<ISecurityAuditService, SecurityAuditService>();
            builder.Services.AddSingleton<TorExitNodeList>();
            builder.Services.AddHostedService<TorExitNodeRefresher>();
            builder.Services.AddSingleton<IIpReputationService, HttpIpReputationService>();
            builder.Services.AddSingleton<ILoginSecurityService, LoginSecurityService>();

            // Body size. One number for Kestrel (Windows service / container), IIS in-process and
            // multipart forms, so an upload is not accepted by one layer and refused by the next.
            long maxBody = Math.Clamp(options.MaxRequestBodyMb, 1, 1024) * 1024L * 1024L;
            builder.Services.Configure<KestrelServerOptions>(o =>
            {
                o.AddServerHeader = false;
                o.Limits.MaxRequestBodySize = maxBody;
            });
            builder.Services.Configure<IISServerOptions>(o => o.MaxRequestBodySize = maxBody);
            builder.Services.Configure<FormOptions>(o =>
            {
                o.MultipartBodyLengthLimit = maxBody;
                o.ValueLengthLimit = (int)Math.Min(maxBody, int.MaxValue);
                o.ValueCountLimit = 2048;
            });

            // A request whose form/JSON does not bind answers in the same envelope as everything
            // else, without echoing the framework's description of the model back to the caller.
            builder.Services.Configure<ApiBehaviorOptions>(o =>
            {
                o.InvalidModelStateResponseFactory = _ =>
                    new BadRequestObjectResult(ResponseProcess.GetFailResponse(Messages.Common.Message.InvalidRequest));
            });

            if (!builder.Environment.IsDevelopment() && options.Headers.Enabled && options.Headers.Hsts)
            {
                builder.Services.AddHsts(o =>
                {
                    o.MaxAge = TimeSpan.FromDays(Math.Clamp(options.Headers.HstsMaxAgeDays, 1, 730));
                    o.IncludeSubDomains = false; // a client's other sub-domains are not ours to promise https for
                });
            }

            AddRateLimiting(builder, options);
            return options;
        }

        private static void AddRateLimiting(WebApplicationBuilder builder, SecurityOptions options)
        {
            var rl = options.RateLimit;
            builder.Services.AddRateLimiter(limiter =>
            {
                limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                limiter.OnRejected = async (context, token) =>
                {
                    var http = context.HttpContext;
                    if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                        http.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                    http.Response.ContentType = "application/json";
                    await http.Response.WriteAsync(JsonConvert.SerializeObject(ResponseProcess.GetFailResponse(rl.Message)), token);
                };

                if (!rl.Enabled) return;

                // Strict, per address, on the endpoints where a password or an OTP is guessed.
                var auth = PartitionedRateLimiter.Create<HttpContext, string>(http =>
                {
                    if (HttpMethods.IsOptions(http.Request.Method) || !IsAuthPath(http.Request.Path))
                        return RateLimitPartition.GetNoLimiter("-");
                    return RateLimitPartition.GetFixedWindowLimiter("auth:" + ClientNetwork.ResolveClientIp(http), _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = Math.Max(1, rl.AuthPermitLimit),
                        Window = TimeSpan.FromSeconds(Math.Max(1, rl.AuthWindowSeconds)),
                        QueueLimit = 0,
                        AutoReplenishment = true,
                    });
                });

                // Loose, per signed-in user (or per address when anonymous), on the rest of /api.
                var general = PartitionedRateLimiter.Create<HttpContext, string>(http =>
                {
                    var path = http.Request.Path;
                    if (HttpMethods.IsOptions(http.Request.Method) ||
                        !path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) ||
                        IsExempt(path, options))
                        return RateLimitPartition.GetNoLimiter("-");

                    string key = http.User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value
                              ?? http.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                              ?? string.Empty;
                    key = key.Length > 0 ? "user:" + key : "ip:" + ClientNetwork.ResolveClientIp(http);
                    return RateLimitPartition.GetSlidingWindowLimiter(key, _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = Math.Max(1, rl.GlobalPermitLimit),
                        Window = TimeSpan.FromSeconds(Math.Max(1, rl.GlobalWindowSeconds)),
                        SegmentsPerWindow = 6,
                        QueueLimit = 0,
                        AutoReplenishment = true,
                    });
                });

                limiter.GlobalLimiter = PartitionedRateLimiter.CreateChained(auth, general);
            });
        }

        // ── JWT ─────────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// The one set of rules an access token is checked against - used by the JwtBearer handler
        /// and by JwtTokenService.ValidateToken, so the two cannot drift apart. Signature, issuer,
        /// audience and expiry are all required; only HS256 is accepted (a token that names another
        /// algorithm, or "none", is refused before its signature is looked at); and the clock
        /// allowance is small (JwtSettings:ClockSkewSeconds, default 30) instead of the library's
        /// five minutes.
        /// </summary>
        public static Microsoft.IdentityModel.Tokens.TokenValidationParameters TokenValidation(IConfiguration configuration)
        {
            var jwt = configuration.GetSection("JwtSettings");
            string key = jwt["SecretKey"] ?? throw new InvalidOperationException("JWT SecretKey not configured");
            int skew = int.TryParse(jwt["ClockSkewSeconds"], out var s) ? Math.Clamp(s, 0, 300) : 30;
            return new Microsoft.IdentityModel.Tokens.TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(key)),
                RequireSignedTokens = true,
                ValidAlgorithms = new[] { Microsoft.IdentityModel.Tokens.SecurityAlgorithms.HmacSha256 },
                ValidateIssuer = true,
                ValidIssuer = jwt["Issuer"],
                ValidateAudience = true,
                ValidAudience = jwt["Audience"],
                ValidateLifetime = true,
                RequireExpirationTime = true,
                ClockSkew = TimeSpan.FromSeconds(skew),
            };
        }

        // Secrets that appear in tutorials, in this product's own history, or that are a word.
        private static readonly string[] WeakKeyMarkers =
        {
            "yoursecret", "your_secret", "your-secret", "yoursupersecret", "supersecret", "secretkey", "secret_key",
            "changeme", "change_me", "change-this", "changethis", "thisismy", "this_is_my", "mysecret", "my_secret",
            "default", "example", "sample", "password", "12345678", "abcdefgh", "qwerty", "testkey", "fintechapp",
        };

        /// <summary>
        /// Says, loudly and at startup, when the JWT signing key is one an attacker could guess.
        /// It does NOT stop the application: on a running installation that would turn a weak key
        /// into an outage, and it would do so at the next restart rather than at a moment anyone
        /// chose. (A key that is missing or under 32 characters already refuses to start outside
        /// Development - that check is in Program.cs and is unchanged.)
        /// </summary>
        public static void WarnOnWeakJwtKey(IConfiguration configuration, ILogger logger)
        {
            string key = configuration["JwtSettings:SecretKey"] ?? string.Empty;
            var problems = new List<string>();
            if (key.Length == 0) problems.Add("it is not set");
            else
            {
                if (key.Length < 32) problems.Add($"it is only {key.Length} characters (32 is the minimum for HS256)");
                string lower = key.ToLowerInvariant();
                string? marker = WeakKeyMarkers.FirstOrDefault(m => lower.Contains(m));
                if (marker != null) problems.Add("it looks like a placeholder or sample value");
                if (key.Distinct().Count() < 10) problems.Add("it has very few distinct characters");
            }
            if (string.IsNullOrWhiteSpace(configuration["JwtSettings:Issuer"]) || string.IsNullOrWhiteSpace(configuration["JwtSettings:Audience"]))
                problems.Add("JwtSettings:Issuer / Audience are not both set");

            if (problems.Count == 0) return;
            logger.LogCritical(
                "SECURITY: JwtSettings:SecretKey is weak - {Problems}. Anyone who can guess it can sign in as any user, admin included. " +
                "Replace it with a long random value in appsettings.Production.json (every installation must have its own); " +
                "doing so signs everybody out once.", string.Join("; ", problems));
            new Logger().Write(new Exception("SECURITY: JwtSettings:SecretKey is weak - " + string.Join("; ", problems)));
        }

        // ── Pipeline ────────────────────────────────────────────────────────────────────────

        /// <summary>First thing in the pipeline: remember the socket peer before ForwardedHeaders rewrites it.</summary>
        public static IApplicationBuilder UseSocketPeerCapture(this IApplicationBuilder app) => app.Use((context, next) =>
        {
            context.Items[ClientNetwork.SocketPeerItem] = context.Connection.RemoteIpAddress;
            context.Items[ClientNetwork.SocketPeerItem + ".Xff"] = string.Join(",", context.Request.Headers["X-Forwarded-For"].ToArray());
            return next();
        });

        /// <summary>
        /// After ForwardedHeaders: make Connection.RemoteIpAddress the address this installation
        /// actually believes, so everything that reads it directly (the Hangfire dashboard's
        /// loopback rule, the transaction controllers) gets the same answer as IPAddressHelper - and
        /// "X-Forwarded-For: 127.0.0.1" from the internet no longer reads as a local request.
        /// </summary>
        public static IApplicationBuilder UseTrustedClientIp(this IApplicationBuilder app) => app.Use((context, next) =>
        {
            if (System.Net.IPAddress.TryParse(ClientNetwork.ResolveClientIp(context), out var ip))
                context.Connection.RemoteIpAddress = ip;
            return next();
        });

        public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app, SecurityOptions options, string[] corsOrigins, bool isDevelopment)
        {
            if (!options.Headers.Enabled) return app;

            string panelCsp = ResolveCsp(options.Headers.PanelContentSecurityPolicy, DefaultPanelCsp(corsOrigins, isDevelopment));
            string apiCsp = ResolveCsp(options.Headers.ApiContentSecurityPolicy, "default-src 'none'; frame-ancestors 'none'");

            return app.Use((context, next) =>
            {
                context.Response.OnStarting(() =>
                {
                    var headers = context.Response.Headers;
                    var path = context.Request.Path.Value ?? string.Empty;

                    headers.Remove("Server");
                    headers.Remove("X-Powered-By");
                    headers["X-Content-Type-Options"] = "nosniff";
                    headers.TryAdd("Referrer-Policy", "strict-origin-when-cross-origin");
                    headers.TryAdd("Permissions-Policy", "geolocation=(self), camera=(self), microphone=(), payment=(), usb=(), bluetooth=(), serial=()");

                    if (path.StartsWith("/api", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/health", StringComparison.OrdinalIgnoreCase))
                    {
                        // JSON, never a document: nothing may run from it and nothing may frame it.
                        headers.TryAdd("X-Frame-Options", "DENY");
                        if (apiCsp.Length > 0) headers.TryAdd("Content-Security-Policy", apiCsp);
                        if (!headers.ContainsKey("Cache-Control")) headers["Cache-Control"] = "no-store";
                    }
                    else if (path.StartsWith("/hangfire", StringComparison.OrdinalIgnoreCase))
                    {
                        // The dashboard ships inline script and style; a policy written for the panel would blank it.
                        headers.TryAdd("X-Frame-Options", "SAMEORIGIN");
                    }
                    else if (path.StartsWith("/uploads", StringComparison.OrdinalIgnoreCase))
                    {
                        // Uploaded files are shown inside a panel that may live on another origin
                        // (the two-site layout), so they are not frame-restricted. A file type that
                        // can carry script is: it is served as inert content.
                        if (path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ||
                            path.EndsWith(".htm", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                            headers.TryAdd("Content-Security-Policy", "default-src 'none'; style-src 'unsafe-inline'; img-src 'self' data:; sandbox");
                    }
                    else if (path.Equals("/app", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/app/", StringComparison.OrdinalIgnoreCase))
                    {
                        // The Android download page: one static file the installer writes, with a
                        // small inline script (it checks whether the APK has been uploaded yet).
                        headers.TryAdd("X-Frame-Options", "SAMEORIGIN");
                        if (panelCsp.Length > 0)
                            headers.TryAdd("Content-Security-Policy", DownloadPageCsp);
                    }
                    else
                    {
                        // The operator console, when this process serves it.
                        headers.TryAdd("X-Frame-Options", "SAMEORIGIN");
                        if (panelCsp.Length > 0) headers.TryAdd("Content-Security-Policy", panelCsp);
                    }
                    return Task.CompletedTask;
                });
                return next();
            });
        }

        private const string DownloadPageCsp =
            "default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; " +
            "font-src 'self' data: https://fonts.gstatic.com; img-src 'self' data: https:; connect-src 'self'; " +
            "object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'self'";

        private static string ResolveCsp(string configured, string fallback)
        {
            configured = (configured ?? string.Empty).Trim();
            if (configured.Equals("off", StringComparison.OrdinalIgnoreCase)) return string.Empty;
            return configured.Length > 0 ? configured : fallback;
        }

        /// <summary>
        /// The policy the panel bundle actually needs - checked against what it loads:
        ///   script   only its own hashed bundle (no inline script, no eval);
        ///   style    its own CSS, React's inline style attributes, Google Fonts' stylesheet;
        ///   font     Google Fonts (gstatic) and the bundle;
        ///   img      own files, data:/blob: (QR codes, receipts), and https for logos served by the API host;
        ///   connect  itself, plus the API when that is on another origin;
        ///   frame    blob:/data: (invoice preview) and the Google Maps embed on the public site.
        /// </summary>
        public static string DefaultPanelCsp(string[] corsOrigins, bool isDevelopment)
        {
            // When panel and API are separate sites the panel's own web.config carries the policy;
            // this one is for the single-site layout, where 'self' IS the API. https:/wss: is left
            // open for connect so a retargeted config.json (apiUrl) keeps working.
            string connect = "'self' blob: data: https: wss:" + (isDevelopment ? " http: ws:" : string.Empty);
            return string.Join("; ",
                "default-src 'self'",
                "script-src 'self'",
                "style-src 'self' 'unsafe-inline' https://fonts.googleapis.com",
                "font-src 'self' data: https://fonts.gstatic.com",
                "img-src 'self' data: blob: https:" + (isDevelopment ? " http:" : string.Empty),
                "connect-src " + connect,
                "frame-src 'self' blob: data: https://www.google.com https://www.youtube.com https://www.youtube-nocookie.com https://player.vimeo.com",
                "media-src 'self' blob: data:",
                "worker-src 'self' blob:",
                "object-src 'none'",
                "base-uri 'self'",
                "form-action 'self'",
                "frame-ancestors 'self'");
        }

        /// <summary>
        /// Refuses a URL that is plainly an attack before any controller sees it: a null byte, a
        /// script tag, path traversal, or a query string far longer than this API ever uses.
        /// Request BODIES are AES-encrypted by the clients, so there is nothing to screen in them
        /// here; they are validated after decryption, by the code that understands them.
        /// </summary>
        public static IApplicationBuilder UseMaliciousUrlGuard(this IApplicationBuilder app, SecurityOptions options)
        {
            if (!options.RejectMaliciousUrls) return app;
            return app.Use(async (context, next) =>
            {
                var path = context.Request.Path.Value ?? string.Empty;
                if (!IsExempt(context.Request.Path, options))
                {
                    string query = context.Request.QueryString.Value ?? string.Empty;
                    if (query.Length > 4096 || LooksMalicious(path) || LooksMalicious(query))
                    {
                        context.Response.StatusCode = StatusCodes.Status400BadRequest;
                        context.Response.ContentType = "application/json";
                        await context.Response.WriteAsync(JsonConvert.SerializeObject(ResponseProcess.GetFailResponse(Messages.Common.Message.InvalidRequest)));
                        return;
                    }
                }
                await next();
            });
        }

        private static bool LooksMalicious(string value)
        {
            if (value.Length == 0) return false;
            string decoded;
            try { decoded = Uri.UnescapeDataString(value); } catch { decoded = value; }
            foreach (var candidate in new[] { value, decoded })
            {
                if (candidate.Contains('\0') || candidate.Contains("%00", StringComparison.Ordinal)) return true;
                if (candidate.Contains("../", StringComparison.Ordinal) || candidate.Contains("..\\", StringComparison.Ordinal)) return true;
                if (candidate.Contains("<script", StringComparison.OrdinalIgnoreCase) ||
                    candidate.Contains("javascript:", StringComparison.OrdinalIgnoreCase) ||
                    candidate.Contains("onerror=", StringComparison.OrdinalIgnoreCase) ||
                    candidate.Contains("onload=", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
    }

    /// <summary>What the provider request/response log masks. Set once at startup from Security:Masking.</summary>
    public static class ProviderLogMasking
    {
        public static SensitiveDataMasker.Level Level { get; set; } = SensitiveDataMasker.Level.Secrets;
        public static bool MaskForNonAdmin { get; set; } = true;

        /// <summary>Applied to Request / Response just before a log row is stored.</summary>
        public static string ForStorage(string? text) => SensitiveDataMasker.Mask(text, Level);

        /// <summary>Applied when a log row is shown to somebody who is not admin or support.</summary>
        public static string ForViewer(string? text, int viewerUserTypeId)
        {
            if (!MaskForNonAdmin) return text ?? string.Empty;
            if (viewerUserTypeId == StaticModels.UserTypeCode.Admin || viewerUserTypeId == StaticModels.UserTypeCode.SupportUser) return text ?? string.Empty;
            return SensitiveDataMasker.Mask(text, SensitiveDataMasker.Level.Full, digitShapes: true);
        }

        /// <summary>Applied to a log row on its way to a screen that non-admin roles can open (the API-user logs).</summary>
        public static string ForDisplay(string? text) =>
            MaskForNonAdmin ? SensitiveDataMasker.Mask(text, SensitiveDataMasker.Level.Secrets) : (text ?? string.Empty);
    }

    /// <summary>
    /// Masks an identity number (Aadhaar, PAN) according to who is looking. The person the number
    /// belongs to, and admin / support / accounts, see it whole; everyone else - an upline browsing
    /// their network - sees the last four characters. Uses '*' rather than 'X' so a masked value
    /// can never be mistaken for a real one when an edit form sends it back (a PAN may contain X).
    /// </summary>
    public static class ViewerMask
    {
        public static IHttpContextAccessor? Accessor { get; set; }

        public static string Identity(string? value, int ownerUserId)
        {
            value ??= string.Empty;
            if (value.Length == 0 || !ProviderLogMasking.MaskForNonAdmin) return value;
            var context = Accessor?.HttpContext;
            if (context == null) return value; // a background job, not somebody looking
            int viewerType = context.Items["UserTypeId"] as int? ?? 0;
            int viewerId = context.Items["UserId"] as int? ?? 0;
            if (viewerId > 0 && viewerId == ownerUserId) return value;
            if (viewerType == StaticModels.UserTypeCode.Admin || viewerType == StaticModels.UserTypeCode.SupportUser ||
                viewerType == StaticModels.UserTypeCode.Accountant) return value;
            return SensitiveDataMasker.KeepLast(value).Replace('X', '*');
        }

        public static bool IsMasked(string? value) => !string.IsNullOrEmpty(value) && value.Contains('*');
    }
}
