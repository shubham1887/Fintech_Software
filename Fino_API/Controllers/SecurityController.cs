using FintechApp.Authorization;
using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Helpers;
using FintechApp.Requests;
using FintechApp.Responses;
using FintechApp.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Newtonsoft.Json;

namespace FintechApp.Controllers
{
    /// <summary>
    /// The admin's side of the security layer: read the security audit log, keep the list of
    /// allowed / blocked addresses, release a locked login, and see what the sign-in guard is
    /// currently enforcing.
    ///
    /// Deliberately NOT listed in ApiAccessPolicy: deny-by-default then keeps the whole controller
    /// with Admin / Support, which is who should decide which addresses skip the VPN check.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [JwtAuthorization]
    public class SecurityController : ControllerBase
    {
        private readonly ApplicationDbContext _db;
        private readonly ILoginSecurityService _loginSecurity;
        private readonly TorExitNodeList _tor;
        private readonly IIpReputationService _reputation;
        private readonly SecurityOptions _options;
        private readonly EncryptDecrypt _encryptDecrypt;
        private readonly Logger _logger = new();

        public SecurityController(ApplicationDbContext db, ILoginSecurityService loginSecurity, TorExitNodeList tor,
            IIpReputationService reputation, IOptions<SecurityOptions> options, IConfiguration configuration)
        {
            _db = db;
            _loginSecurity = loginSecurity;
            _tor = tor;
            _reputation = reputation;
            _options = options.Value;
            _encryptDecrypt = new EncryptDecrypt(configuration["Encryption:Key"] ?? string.Empty, configuration["Encryption:IV"] ?? string.Empty);
        }

        public class AuditLogQuery
        {
            public DateTime? FromDate { get; set; }
            public DateTime? ToDate { get; set; }
            public string EventType { get; set; } = string.Empty;
            public string Search { get; set; } = string.Empty;
            public int UserID { get; set; }
            public int PageNumber { get; set; } = 1;
            public int PageSize { get; set; } = 50;
        }

        public class IpRuleRequest
        {
            public int SecurityIpRuleID { get; set; }
            public string IPAddress { get; set; } = string.Empty;
            public string RuleType { get; set; } = "ALLOW";
            public string Note { get; set; } = string.Empty;
            public bool IsActive { get; set; } = true;
        }

        public class UnlockRequest
        {
            public string LoginName { get; set; } = string.Empty;
        }

        private T? Read<T>(APIRequest apiRequest) where T : class
        {
            try
            {
                var text = _encryptDecrypt.Decrypt(apiRequest.Request);
                return string.IsNullOrWhiteSpace(text) ? null : JsonConvert.DeserializeObject<T>(text);
            }
            catch (Exception ex) { _logger.Write(ex); return null; }
        }

        private APIResponse Payload(object data) => ResponseProcess.GetSuccessResponse(_encryptDecrypt.Encrypt(JsonConvert.SerializeObject(data)));

        /// <summary>The security audit log, newest first. Paged on the server - this table only grows.</summary>
        [HttpPost("GetAuditLog")]
        public async Task<APIResponse> GetAuditLog([FromForm] APIRequest apiRequest)
        {
            var q = Read<AuditLogQuery>(apiRequest) ?? new AuditLogQuery();
            try
            {
                int size = Math.Clamp(q.PageSize, 1, 500), page = Math.Max(1, q.PageNumber);
                var query = _db.SecurityAuditLogs.AsNoTracking().Where(x => !x.IsDeleted);
                if (q.FromDate.HasValue) query = query.Where(x => x.DateTime >= q.FromDate.Value.Date);
                if (q.ToDate.HasValue) { var to = q.ToDate.Value.Date.AddDays(1); query = query.Where(x => x.DateTime < to); }
                if (!string.IsNullOrWhiteSpace(q.EventType)) query = query.Where(x => x.EventType == q.EventType);
                if (q.UserID > 0) query = query.Where(x => x.UserID == q.UserID);
                if (!string.IsNullOrWhiteSpace(q.Search))
                {
                    string s = q.Search.Trim();
                    query = query.Where(x => x.LoginName.Contains(s) || x.IPAddress.Contains(s) || x.Module.Contains(s) || x.DeviceID.Contains(s));
                }

                int total = await query.CountAsync();
                var rows = await query.OrderByDescending(x => x.SecurityAuditLogID).Skip((page - 1) * size).Take(size).ToListAsync();

                var userIds = rows.Where(r => r.UserID > 0).Select(r => r.UserID).Distinct().ToList();
                var names = await _db.UserMasters.AsNoTracking()
                    .Where(u => userIds.Contains(u.UserMasterID))
                    .Select(u => new { u.UserMasterID, u.PersonName, u.MobileNumber })
                    .ToDictionaryAsync(u => u.UserMasterID);

                return Payload(new
                {
                    TotalRecords = total,
                    PageNumber = page,
                    PageSize = size,
                    Data = rows.Select(r => new
                    {
                        r.SecurityAuditLogID,
                        r.EventType,
                        r.Outcome,
                        r.UserID,
                        UserName = names.TryGetValue(r.UserID, out var u) ? u.PersonName : string.Empty,
                        MobileNumber = names.TryGetValue(r.UserID, out var m) ? m.MobileNumber : r.LoginName,
                        r.LoginName,
                        r.IPAddress,
                        r.UserAgent,
                        r.DeviceID,
                        r.DeviceType,
                        r.Latitude,
                        r.Longitude,
                        r.Module,
                        r.Detail,
                        r.DateTime,
                    }),
                });
            }
            catch (Exception ex) { _logger.Write(ex); return ResponseProcess.GetErrorResponse(Messages.Common.Message.ExceptionOccured); }
        }

        [HttpPost("GetIpRules")]
        public async Task<APIResponse> GetIpRules([FromForm] APIRequest apiRequest)
        {
            try
            {
                var rows = await _db.SecurityIpRules.AsNoTracking().Where(x => !x.IsDeleted)
                    .OrderByDescending(x => x.SecurityIpRuleID)
                    .Select(x => new { x.SecurityIpRuleID, x.IPAddress, x.RuleType, x.Note, x.IsActive, x.CreatedBy, x.DateTime })
                    .ToListAsync();
                return Payload(rows);
            }
            catch (Exception ex) { _logger.Write(ex); return ResponseProcess.GetErrorResponse(Messages.Common.Message.ExceptionOccured); }
        }

        /// <summary>Add (SecurityIpRuleID = 0) or change an allow / block rule.</summary>
        [HttpPost("SaveIpRule")]
        public async Task<APIResponse> SaveIpRule([FromForm] APIRequest apiRequest)
        {
            var request = Read<IpRuleRequest>(apiRequest);
            if (request == null) return ResponseProcess.GetFailResponse(Messages.Common.Message.InvalidRequest);

            string address = (request.IPAddress ?? string.Empty).Trim();
            if (!IpRange.TryParse(address, out _))
                return ResponseProcess.GetFailResponse("Enter a valid IP address or CIDR range, for example 203.0.113.7 or 203.0.113.0/24.");
            string type = string.Equals(request.RuleType, "BLOCK", StringComparison.OrdinalIgnoreCase) ? "BLOCK" : "ALLOW";
            // Blocking everything is one typo away ("0.0.0.0/0"), and it would lock the admin out too.
            if (type == "BLOCK" && address.EndsWith("/0", StringComparison.Ordinal))
                return ResponseProcess.GetFailResponse("That range covers every address and would block every sign-in, including yours.");

            try
            {
                var now = DateTime.Now;
                SecurityIpRule? row;
                if (request.SecurityIpRuleID > 0)
                {
                    row = await _db.SecurityIpRules.FirstOrDefaultAsync(x => x.SecurityIpRuleID == request.SecurityIpRuleID && !x.IsDeleted);
                    if (row == null) return ResponseProcess.GetFailResponse(Messages.Common.Message.NoRecordFound);
                }
                else
                {
                    bool exists = await _db.SecurityIpRules.AnyAsync(x => !x.IsDeleted && x.IPAddress == address && x.RuleType == type);
                    if (exists) return ResponseProcess.GetFailResponse("This address is already on the list.");
                    row = new SecurityIpRule { DateTime = now, CreatedBy = HttpContext.Items["UserId"] as int? ?? 0 };
                    _db.SecurityIpRules.Add(row);
                }

                row.IPAddress = address;
                row.RuleType = type;
                row.Note = (request.Note ?? string.Empty).Trim() is { Length: > 250 } n ? n[..250] : (request.Note ?? string.Empty).Trim();
                row.IsActive = request.IsActive;
                row.UpdatedateTime = now;
                await _db.SaveChangesAsync();
                _loginSecurity.InvalidateIpRules();
                return ResponseProcess.GetSuccessResponse(string.Empty, "Saved.");
            }
            catch (Exception ex) { _logger.Write(ex); return ResponseProcess.GetErrorResponse(Messages.Common.Message.ExceptionOccured); }
        }

        [HttpPost("DeleteIpRule")]
        public async Task<APIResponse> DeleteIpRule([FromForm] APIRequest apiRequest)
        {
            var request = Read<IpRuleRequest>(apiRequest);
            if (request == null || request.SecurityIpRuleID <= 0) return ResponseProcess.GetFailResponse(Messages.Common.Message.InvalidRequest);
            try
            {
                var row = await _db.SecurityIpRules.FirstOrDefaultAsync(x => x.SecurityIpRuleID == request.SecurityIpRuleID && !x.IsDeleted);
                if (row == null) return ResponseProcess.GetFailResponse(Messages.Common.Message.NoRecordFound);
                row.IsDeleted = true;
                row.UpdatedateTime = DateTime.Now;
                await _db.SaveChangesAsync();
                _loginSecurity.InvalidateIpRules();
                return ResponseProcess.GetSuccessResponse(string.Empty, "Removed.");
            }
            catch (Exception ex) { _logger.Write(ex); return ResponseProcess.GetErrorResponse(Messages.Common.Message.ExceptionOccured); }
        }

        /// <summary>Release a login that the failed-attempt lockout is holding, without waiting it out.</summary>
        [HttpPost("UnlockLogin")]
        public async Task<APIResponse> UnlockLogin([FromForm] APIRequest apiRequest)
        {
            var request = Read<UnlockRequest>(apiRequest);
            string login = (request?.LoginName ?? string.Empty).Trim();
            if (login.Length == 0) return ResponseProcess.GetFailResponse(Messages.Common.Message.InvalidRequest);
            await _loginSecurity.Unlock(login, HttpContext);
            return ResponseProcess.GetSuccessResponse(string.Empty, "Login unlocked.");
        }

        /// <summary>What the sign-in guard is enforcing right now - so "why can't X sign in" has a first place to look.</summary>
        [HttpPost("GetStatus")]
        public APIResponse GetStatus([FromForm] APIRequest apiRequest)
        {
            var login = _options.Login;
            return Payload(new
            {
                login.RequireLocation,
                login.BlockVpn,
                TorCheck = login.BlockVpn && login.TorCheckEnabled,
                TorExitNodes = _tor.Count,
                TorListLoadedAt = _tor.LoadedAt,
                IpReputationConfigured = _reputation.IsConfigured,
                LockoutEnabled = login.Lockout.Enabled,
                login.Lockout.MaxFailedPerUser,
                login.Lockout.MaxFailedPerIp,
                login.Lockout.LockoutMinutes,
                RateLimitEnabled = _options.RateLimit.Enabled,
                _options.RateLimit.AuthPermitLimit,
                _options.RateLimit.AuthWindowSeconds,
                _options.RateLimit.GlobalPermitLimit,
                _options.RateLimit.GlobalWindowSeconds,
                YourAddress = IPAddressHelper.GetClientIPAddress(HttpContext),
            });
        }
    }
}
