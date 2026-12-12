using FintechApp.Data;
using FintechApp.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FintechApp.Security
{
    public static class SecurityEvents
    {
        public const string LoginSuccess = "LOGIN_SUCCESS";
        public const string LoginFailed = "LOGIN_FAILED";
        public const string LoginLocked = "LOGIN_LOCKED";
        public const string LoginBlockedLocation = "LOGIN_BLOCKED_LOCATION";
        public const string LoginBlockedVpn = "LOGIN_BLOCKED_VPN";
        public const string LoginBlockedIp = "LOGIN_BLOCKED_IP";
        public const string Logout = "LOGOUT";
        public const string PasswordChange = "PASSWORD_CHANGE";
        public const string PasswordReset = "PASSWORD_RESET";
        public const string RolePermissionChange = "ROLE_PERMISSION_CHANGE";
        public const string SettingsChange = "SETTINGS_CHANGE";
        public const string FundApproval = "FUND_APPROVAL";
        public const string SecurityRuleChange = "SECURITY_RULE_CHANGE";

        public const string Success = "SUCCESS";
        public const string Failed = "FAILED";
        public const string Blocked = "BLOCKED";
    }

    public class SecurityAuditEntry
    {
        public string EventType { get; set; } = string.Empty;
        public string Outcome { get; set; } = SecurityEvents.Success;
        public int UserID { get; set; }
        public string LoginName { get; set; } = string.Empty;
        public string IPAddress { get; set; } = string.Empty;
        public string UserAgent { get; set; } = string.Empty;
        public string DeviceID { get; set; } = string.Empty;
        public string DeviceType { get; set; } = string.Empty;
        public string Latitude { get; set; } = string.Empty;
        public string Longitude { get; set; } = string.Empty;
        public string Module { get; set; } = string.Empty;
        public string Detail { get; set; } = string.Empty;
    }

    public interface ISecurityAuditService
    {
        /// <summary>Write one event. Never throws - an audit failure must not fail the act it records.</summary>
        Task Record(SecurityAuditEntry entry);

        /// <summary>An event for the current request: user, address, device and location are read from it.</summary>
        Task RecordForRequest(HttpContext context, string eventType, string outcome, string module, string detail = "");

        Task<int> CountSince(string eventType, DateTime since, string? loginName = null, string? ipAddress = null);
        Task<DateTime?> LastEventTime(string eventType, string loginName);
    }

    /// <summary>
    /// Writes through its OWN DbContext, never the request's. The request's context may be inside a
    /// transaction that is about to roll back (the refused fund approval is exactly the row worth
    /// keeping), and a failed insert on a shared context would poison every later SaveChanges in
    /// the same request.
    /// </summary>
    public class SecurityAuditService : ISecurityAuditService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly SecurityOptions _options;
        private readonly ILogger<SecurityAuditService> _log;

        public SecurityAuditService(IServiceScopeFactory scopes, IOptions<SecurityOptions> options, ILogger<SecurityAuditService> log)
        {
            _scopes = scopes;
            _options = options.Value;
            _log = log;
        }

        public async Task Record(SecurityAuditEntry e)
        {
            if (!_options.Audit.Enabled) return;
            try
            {
                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var now = DateTime.Now; // local time, like every other timestamp in this database
                db.SecurityAuditLogs.Add(new SecurityAuditLog
                {
                    EventType = Cut(e.EventType, 50),
                    Outcome = Cut(e.Outcome, 20),
                    UserID = e.UserID,
                    LoginName = Cut(e.LoginName, 50),
                    IPAddress = Cut(e.IPAddress, 64),
                    UserAgent = Cut(e.UserAgent, 500),
                    DeviceID = Cut(e.DeviceID, 150),
                    DeviceType = Cut(e.DeviceType, 30),
                    Latitude = Cut(e.Latitude, 32),
                    Longitude = Cut(e.Longitude, 32),
                    Module = Cut(e.Module, 150),
                    Detail = Cut(SensitiveDataMasker.Mask(e.Detail), 1000),
                    DateTime = now,
                    UpdatedateTime = now,
                    IsDeleted = false,
                });
                await db.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                // Typically: script 85 has not been applied to this database yet.
                _log.LogWarning("Security audit event {Event} could not be written: {Error}", e.EventType, ex.GetBaseException().Message);
            }
        }

        public Task RecordForRequest(HttpContext context, string eventType, string outcome, string module, string detail = "")
        {
            var (lat, lng) = RequestLocation(context);
            return Record(new SecurityAuditEntry
            {
                EventType = eventType,
                Outcome = outcome,
                UserID = context.Items["UserId"] as int? ?? 0,
                IPAddress = ClientNetwork.ResolveClientIp(context),
                UserAgent = ClientNetwork.UserAgent(context),
                DeviceID = ClientNetwork.DeviceId(context),
                DeviceType = context.Request.Headers["X-Device-Type"].ToString(),
                Latitude = lat,
                Longitude = lng,
                Module = module,
                Detail = detail,
            });
        }

        /// <summary>"lat,long" from the X-Geo header the clients attach after sign-in. Blank unless both are real coordinates.</summary>
        public static (string Latitude, string Longitude) RequestLocation(HttpContext context)
        {
            var parts = context.Request.Headers["X-Geo"].ToString().Split(',');
            if (parts.Length == 2 && LoginSecurityService.IsCoordinatePair(parts[0], parts[1]))
                return (parts[0].Trim(), parts[1].Trim());
            return (string.Empty, string.Empty);
        }

        public async Task<int> CountSince(string eventType, DateTime since, string? loginName = null, string? ipAddress = null)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var q = db.SecurityAuditLogs.AsNoTracking().Where(x => x.EventType == eventType && x.DateTime >= since);
            if (loginName != null) q = q.Where(x => x.LoginName == loginName);
            if (ipAddress != null) q = q.Where(x => x.IPAddress == ipAddress);
            return await q.CountAsync();
        }

        public async Task<DateTime?> LastEventTime(string eventType, string loginName)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            return await db.SecurityAuditLogs.AsNoTracking()
                .Where(x => x.EventType == eventType && x.LoginName == loginName)
                .OrderByDescending(x => x.DateTime)
                .Select(x => (DateTime?)x.DateTime)
                .FirstOrDefaultAsync();
        }

        private static string Cut(string? value, int max)
        {
            value ??= string.Empty;
            return value.Length > max ? value[..max] : value;
        }
    }
}
