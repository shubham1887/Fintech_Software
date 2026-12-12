using System.Globalization;
using System.Net;
using FintechApp.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace FintechApp.Security
{
    public class LoginAttempt
    {
        public string LoginName { get; set; } = string.Empty;
        public string IPAddress { get; set; } = string.Empty;
        public string UserAgent { get; set; } = string.Empty;
        public string DeviceID { get; set; } = string.Empty;
        public string DeviceType { get; set; } = string.Empty;
        public string Latitude { get; set; } = string.Empty;
        public string Longitude { get; set; } = string.Empty;
        public string Module { get; set; } = "Auth/login";
    }

    public class LoginGuardResult
    {
        public bool Allowed { get; set; } = true;
        public string Message { get; set; } = string.Empty;
        public static readonly LoginGuardResult Ok = new();
        public static LoginGuardResult Refuse(string message) => new() { Allowed = false, Message = message };
    }

    public interface ILoginSecurityService
    {
        LoginAttempt Describe(HttpContext context, string? loginName, string? deviceType, string? latitude, string? longitude, string? deviceId = null, string module = "Auth/login");

        /// <summary>Everything that can refuse a sign-in before the password is even looked at.</summary>
        Task<LoginGuardResult> Check(LoginAttempt attempt);

        /// <summary>Only the block list and the failed-attempt lockout - for OTP / reset endpoints, which are guessable too but are not a sign-in.</summary>
        Task<LoginGuardResult> CheckLockout(LoginAttempt attempt);

        Task RecordSuccess(LoginAttempt attempt, int userId);
        Task RecordFailure(LoginAttempt attempt, string reason);
        Task Unlock(string loginName, HttpContext context);
        void InvalidateIpRules();
    }

    /// <summary>
    /// The sign-in guard: admin block list, failed-attempt lockout, the location requirement and
    /// the VPN / proxy / Tor check - in that order, cheapest first. Each is its own switch under
    /// Security:Login, and every refusal is written to the security audit log with its reason.
    ///
    /// Everything here fails OPEN. A database that has not had script 85 applied, a Tor list that
    /// would not download, a reputation provider that timed out: none of them may be the reason
    /// nobody can sign in.
    /// </summary>
    public class LoginSecurityService : ILoginSecurityService
    {
        private const string IpRulesCacheKey = "Security.IpRules";
        public const string LoginUnlocked = "LOGIN_UNLOCKED";

        private readonly SecurityOptions _options;
        private readonly ISecurityAuditService _audit;
        private readonly TorExitNodeList _tor;
        private readonly IIpReputationService _reputation;
        private readonly IMemoryCache _cache;
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<LoginSecurityService> _log;
        private readonly List<IpRange> _configWhitelist;

        public LoginSecurityService(IOptions<SecurityOptions> options, ISecurityAuditService audit, TorExitNodeList tor,
            IIpReputationService reputation, IMemoryCache cache, IServiceScopeFactory scopes, ILogger<LoginSecurityService> log)
        {
            _options = options.Value;
            _audit = audit;
            _tor = tor;
            _reputation = reputation;
            _cache = cache;
            _scopes = scopes;
            _log = log;
            _configWhitelist = IpRange.ParseAll(_options.Login.WhitelistIPs);
        }

        public LoginAttempt Describe(HttpContext context, string? loginName, string? deviceType, string? latitude, string? longitude, string? deviceId = null, string module = "Auth/login") => new()
        {
            LoginName = (loginName ?? string.Empty).Trim(),
            IPAddress = ClientNetwork.ResolveClientIp(context),
            UserAgent = ClientNetwork.UserAgent(context),
            DeviceID = ClientNetwork.DeviceId(context, deviceId),
            DeviceType = string.IsNullOrWhiteSpace(deviceType) ? "Web" : deviceType.Trim(),
            Latitude = (latitude ?? string.Empty).Trim(),
            Longitude = (longitude ?? string.Empty).Trim(),
            Module = module,
        };

        public Task<LoginGuardResult> Check(LoginAttempt a) => Check(a, lockoutOnly: false);

        public Task<LoginGuardResult> CheckLockout(LoginAttempt a) => Check(a, lockoutOnly: true);

        private async Task<LoginGuardResult> Check(LoginAttempt a, bool lockoutOnly)
        {
            var login = _options.Login;
            try
            {
                IPAddress.TryParse(a.IPAddress, out var ip);
                var (allowed, blocked) = ip == null ? (false, false) : await MatchIpRules(ip);

                if (blocked)
                {
                    await Refused(a, SecurityEvents.LoginBlockedIp, "Address is on the admin block list");
                    return LoginGuardResult.Refuse(login.VpnBlockedMessage);
                }

                if (login.Lockout.Enabled)
                {
                    var lockout = login.Lockout;
                    var now = DateTime.Now;
                    var window = now.AddMinutes(-Math.Max(1, lockout.LockoutMinutes));
                    string message = lockout.Message.Replace("{minutes}", Math.Max(1, lockout.LockoutMinutes).ToString(CultureInfo.InvariantCulture));

                    if (a.LoginName.Length > 0 && lockout.MaxFailedPerUser > 0)
                    {
                        // Failures before the last good sign-in (or an admin unlock) are forgiven.
                        var since = window;
                        foreach (var reset in new[] { SecurityEvents.LoginSuccess, LoginUnlocked })
                        {
                            var at = await _audit.LastEventTime(reset, a.LoginName);
                            if (at.HasValue && at.Value > since) since = at.Value;
                        }
                        int failures = await _audit.CountSince(SecurityEvents.LoginFailed, since, loginName: a.LoginName);
                        if (failures >= lockout.MaxFailedPerUser)
                        {
                            await Refused(a, SecurityEvents.LoginLocked, $"Login locked: {failures} failed attempts in {lockout.LockoutMinutes} min");
                            return LoginGuardResult.Refuse(message);
                        }
                    }

                    if (!allowed && a.IPAddress.Length > 0 && lockout.MaxFailedPerIp > 0)
                    {
                        int failures = await _audit.CountSince(SecurityEvents.LoginFailed, window, ipAddress: a.IPAddress);
                        if (failures >= lockout.MaxFailedPerIp)
                        {
                            await Refused(a, SecurityEvents.LoginLocked, $"Address locked: {failures} failed attempts in {lockout.LockoutMinutes} min");
                            return LoginGuardResult.Refuse(message);
                        }
                    }
                }

                if (lockoutOnly) return LoginGuardResult.Ok;

                if (login.RequireLocation && !IsCoordinatePair(a.Latitude, a.Longitude))
                {
                    await Refused(a, SecurityEvents.LoginBlockedLocation, "No usable latitude/longitude on the request");
                    return LoginGuardResult.Refuse(login.LocationRequiredMessage);
                }

                if (login.BlockVpn && !allowed && ip != null && !ClientNetwork.IsPrivateOrLoopback(ip))
                {
                    if (login.TorCheckEnabled && _tor.Contains(ip))
                    {
                        await Refused(a, SecurityEvents.LoginBlockedVpn, "Tor exit node");
                        return LoginGuardResult.Refuse(login.VpnBlockedMessage);
                    }

                    var verdict = await _reputation.Check(ip);
                    if (verdict.Flagged)
                    {
                        await Refused(a, SecurityEvents.LoginBlockedVpn, "IP reputation: " + verdict.Reason);
                        return LoginGuardResult.Refuse(login.VpnBlockedMessage);
                    }
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning("Sign-in guard skipped (failing open): {Error}", ex.GetBaseException().Message);
            }

            return LoginGuardResult.Ok;
        }

        public Task RecordSuccess(LoginAttempt a, int userId) => _audit.Record(Entry(a, SecurityEvents.LoginSuccess, SecurityEvents.Success, "Signed in", userId));

        public Task RecordFailure(LoginAttempt a, string reason) => _audit.Record(Entry(a, SecurityEvents.LoginFailed, SecurityEvents.Failed, reason));

        public async Task Unlock(string loginName, HttpContext context)
        {
            var entry = Entry(Describe(context, loginName, "Web", "", "", module: "Security/Unlock"), LoginUnlocked, SecurityEvents.Success,
                $"Unlocked by user {context.Items["UserId"] as int? ?? 0}");
            await _audit.Record(entry);
        }

        private Task Refused(LoginAttempt a, string eventType, string detail) =>
            _audit.Record(Entry(a, eventType, SecurityEvents.Blocked, detail));

        private static SecurityAuditEntry Entry(LoginAttempt a, string eventType, string outcome, string detail, int userId = 0) => new()
        {
            EventType = eventType,
            Outcome = outcome,
            UserID = userId,
            LoginName = a.LoginName,
            IPAddress = a.IPAddress,
            UserAgent = a.UserAgent,
            DeviceID = a.DeviceID,
            DeviceType = a.DeviceType,
            Latitude = IsCoordinatePair(a.Latitude, a.Longitude) ? a.Latitude : string.Empty,
            Longitude = IsCoordinatePair(a.Latitude, a.Longitude) ? a.Longitude : string.Empty,
            Module = a.Module,
            Detail = detail,
        };

        /// <summary>Two real coordinates. "0,0" is refused: it is what a client sends when it has nothing.</summary>
        public static bool IsCoordinatePair(string? latitude, string? longitude)
        {
            if (!double.TryParse(latitude, NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)) return false;
            if (!double.TryParse(longitude, NumberStyles.Float, CultureInfo.InvariantCulture, out var lng)) return false;
            if (double.IsNaN(lat) || double.IsNaN(lng)) return false;
            if (lat < -90 || lat > 90 || lng < -180 || lng > 180) return false;
            return !(Math.Abs(lat) < 0.000001 && Math.Abs(lng) < 0.000001);
        }

        public void InvalidateIpRules() => _cache.Remove(IpRulesCacheKey);

        private async Task<(bool Allowed, bool Blocked)> MatchIpRules(IPAddress ip)
        {
            if (_configWhitelist.Any(r => r.Contains(ip))) return (true, false);

            var rules = await _cache.GetOrCreateAsync(IpRulesCacheKey, async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2);
                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var rows = await db.SecurityIpRules.AsNoTracking()
                    .Where(x => !x.IsDeleted && x.IsActive)
                    .Select(x => new { x.IPAddress, x.RuleType })
                    .ToListAsync();
                var parsed = new List<(IpRange Range, bool Allow)>();
                foreach (var row in rows)
                    if (IpRange.TryParse(row.IPAddress, out var range))
                        parsed.Add((range, !string.Equals(row.RuleType, "BLOCK", StringComparison.OrdinalIgnoreCase)));
                return parsed;
            }) ?? new List<(IpRange Range, bool Allow)>();

            bool allowed = false, blocked = false;
            foreach (var (range, allow) in rules)
            {
                if (!range.Contains(ip)) continue;
                if (allow) allowed = true; else blocked = true;
            }
            // An explicit ALLOW beats a BLOCK range it sits inside ("block the /24, except the office").
            return (allowed, blocked && !allowed);
        }
    }

    // ── Tor exit nodes ──────────────────────────────────────────────────────────────────────

    /// <summary>The current set of Tor exit addresses. Empty until the first download succeeds.</summary>
    public class TorExitNodeList
    {
        private volatile HashSet<string> _nodes = new();
        public DateTime? LoadedAt { get; private set; }
        public int Count => _nodes.Count;

        public bool Contains(IPAddress ip) => _nodes.Contains(ClientNetwork.Normalize(ip).ToString());

        public int Load(string text)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in text.Split('\n'))
            {
                var t = line.Trim();
                if (t.Length == 0 || t[0] == '#') continue;
                if (IPAddress.TryParse(t, out var ip)) set.Add(ClientNetwork.Normalize(ip).ToString());
            }
            // A truncated or error-page download must not replace a good list with nothing.
            if (set.Count < 50) return 0;
            _nodes = set;
            LoadedAt = DateTime.Now;
            return set.Count;
        }
    }

    /// <summary>
    /// Keeps <see cref="TorExitNodeList"/> fresh. The last good download is kept on disk, so a
    /// restart with no internet still has yesterday's list; with no list at all the check simply
    /// matches nothing.
    /// </summary>
    public class TorExitNodeRefresher : BackgroundService
    {
        private readonly TorExitNodeList _list;
        private readonly SecurityOptions _options;
        private readonly IHttpClientFactory _http;
        private readonly ILogger<TorExitNodeRefresher> _log;

        public TorExitNodeRefresher(TorExitNodeList list, IOptions<SecurityOptions> options, IHttpClientFactory http, ILogger<TorExitNodeRefresher> log)
        {
            _list = list;
            _options = options.Value;
            _http = http;
            _log = log;
        }

        private static string CacheFile => Path.Combine(Path.GetTempPath(), "FinoApiSecurity", "tor-exit-nodes.txt");

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var login = _options.Login;
            if (!login.BlockVpn || !login.TorCheckEnabled || string.IsNullOrWhiteSpace(login.TorListUrl)) return;

            try
            {
                if (File.Exists(CacheFile)) _list.Load(await File.ReadAllTextAsync(CacheFile, stoppingToken));
            }
            catch { /* no cached copy - the download below is the first */ }

            // Let the application finish starting before reaching out to the internet.
            try { await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken); } catch { return; }

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var client = _http.CreateClient();
                    client.Timeout = TimeSpan.FromSeconds(30);
                    var text = await client.GetStringAsync(login.TorListUrl, stoppingToken);
                    int count = _list.Load(text);
                    if (count > 0)
                    {
                        _log.LogInformation("Tor exit-node list refreshed: {Count} addresses.", count);
                        try
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(CacheFile)!);
                            await File.WriteAllTextAsync(CacheFile, text, stoppingToken);
                        }
                        catch { /* the in-memory list is what matters */ }
                    }
                    else
                    {
                        _log.LogWarning("Tor exit-node download looked wrong (too few addresses); keeping the previous list of {Count}.", _list.Count);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    _log.LogWarning("Tor exit-node list could not be refreshed ({Error}); keeping the previous list of {Count}.", ex.GetBaseException().Message, _list.Count);
                }

                try { await Task.Delay(TimeSpan.FromHours(Math.Clamp(login.TorRefreshHours, 1, 168)), stoppingToken); } catch { return; }
            }
        }
    }

    // ── IP reputation ───────────────────────────────────────────────────────────────────────

    public readonly record struct IpVerdict(bool Flagged, string Reason);

    public interface IIpReputationService
    {
        bool IsConfigured { get; }
        Task<IpVerdict> Check(IPAddress ip);
    }

    /// <summary>
    /// Asks an IP-intelligence provider whether an address is a VPN or proxy. Pluggable by
    /// configuration: any provider that answers a GET with JSON works, by setting the URL template
    /// and the response fragments that mean "flagged". With no API key it is off and answers "clean".
    /// </summary>
    public class HttpIpReputationService : IIpReputationService
    {
        private readonly SecurityOptions.IpReputationOptions _options;
        private readonly IHttpClientFactory _http;
        private readonly IMemoryCache _cache;
        private readonly ILogger<HttpIpReputationService> _log;

        public HttpIpReputationService(IOptions<SecurityOptions> options, IHttpClientFactory http, IMemoryCache cache, ILogger<HttpIpReputationService> log)
        {
            _options = options.Value.Login.IpReputation;
            _http = http;
            _cache = cache;
            _log = log;
        }

        public bool IsConfigured => !string.IsNullOrWhiteSpace(_options.ApiKey) && !string.IsNullOrWhiteSpace(_options.UrlTemplate);

        public async Task<IpVerdict> Check(IPAddress ip)
        {
            if (!IsConfigured) return new IpVerdict(false, string.Empty);
            string key = "Security.IpReputation." + ip;
            if (_cache.TryGetValue(key, out IpVerdict cached)) return cached;

            try
            {
                var client = _http.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 1, 15));
                string url = _options.UrlTemplate
                    .Replace("{ip}", Uri.EscapeDataString(ip.ToString()))
                    .Replace("{key}", Uri.EscapeDataString(_options.ApiKey));
                string body = await client.GetStringAsync(url);
                string compact = new string(body.Where(c => !char.IsWhiteSpace(c)).ToArray());
                string? hit = _options.FlaggedMarkers.FirstOrDefault(m =>
                    !string.IsNullOrWhiteSpace(m) && compact.Contains(m.Replace(" ", string.Empty), StringComparison.OrdinalIgnoreCase));
                var verdict = new IpVerdict(hit != null, hit ?? string.Empty);
                _cache.Set(key, verdict, TimeSpan.FromMinutes(Math.Max(1, _options.CacheMinutes)));
                return verdict;
            }
            catch (Exception ex)
            {
                // Fail open, and do not ask again for a few minutes - a provider that is down
                // must not add its timeout to every sign-in.
                _log.LogWarning("IP reputation lookup failed (allowing): {Error}", ex.GetBaseException().Message);
                var open = new IpVerdict(false, string.Empty);
                _cache.Set(key, open, TimeSpan.FromMinutes(5));
                return open;
            }
        }
    }
}
