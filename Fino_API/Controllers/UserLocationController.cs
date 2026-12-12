using System.Globalization;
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
    /// Where signed-in users are.
    ///
    ///   Report   — every signed-in client (Android app, browser) posts its position here every few
    ///              minutes while open. Open to every role (ApiAccessPolicy "userlocation.report");
    ///              the user is always the token's, never a body field.
    ///   Latest   — admin: each user's last known position, last report and how stale it is.
    ///   History  — admin: one user's trail for a date range (pings + sign-ins).
    ///
    /// Latest / History are deliberately NOT listed in ApiAccessPolicy: deny-by-default keeps them
    /// with Admin / Support. A person's movements are not a downline report.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [JwtAuthorization]
    public class UserLocationController : ControllerBase
    {
        /// <summary>Two reports closer together than this, from the same place, are one report.</summary>
        private static readonly TimeSpan DedupeWindow = TimeSpan.FromSeconds(60);
        private const double DedupeMeters = 50;

        private readonly ApplicationDbContext _db;
        private readonly SecurityOptions _options;
        private readonly EncryptDecrypt _encryptDecrypt;
        private readonly Logger _logger = new();

        public UserLocationController(ApplicationDbContext db, IOptions<SecurityOptions> options, IConfiguration configuration)
        {
            _db = db;
            _options = options.Value;
            _encryptDecrypt = new EncryptDecrypt(configuration["Encryption:Key"] ?? string.Empty, configuration["Encryption:IV"] ?? string.Empty);
        }

        public class ReportRequest
        {
            public string Latitude { get; set; } = string.Empty;
            public string Longitude { get; set; } = string.Empty;
            public double? Accuracy { get; set; }
            /// <summary>ok | denied | off | unavailable | insecure | unsupported.</summary>
            public string Status { get; set; } = "ok";
            /// <summary>Login | Heartbeat | Resume | Manual.</summary>
            public string Source { get; set; } = "Heartbeat";
            /// <summary>Android | Web.</summary>
            public string Channel { get; set; } = "Web";
            public bool Mock { get; set; }
            public string AppVersion { get; set; } = string.Empty;
            public string DeviceID { get; set; } = string.Empty;
            /// <summary>When the device took the fix, epoch milliseconds.</summary>
            public long? FixTime { get; set; }
            /// <summary>
            /// The first report after the console was opened (page load / app start) — as opposed to a
            /// heartbeat or a return to the foreground. Drives the "Session resumed" login-history row.
            /// </summary>
            public bool SessionOpen { get; set; }
        }

        public class LatestQuery
        {
            public string Search { get; set; } = string.Empty;
            public int UserTypeID { get; set; }
            /// <summary>all | live (reported within StaleMinutes) | stale | never | denied.</summary>
            public string Filter { get; set; } = "all";
            public int StaleMinutes { get; set; } = 30;
            public int PageNumber { get; set; } = 1;
            public int PageSize { get; set; } = 50;
        }

        public class HistoryQuery
        {
            public int UserID { get; set; }
            public DateTime? FromDate { get; set; }
            public DateTime? ToDate { get; set; }
            public int Take { get; set; } = 500;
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

        // ------------------------------------------------------------------ report

        /// <summary>
        /// A signed-in client says where it is (or that it cannot say). Answers with the policy the
        /// client enforces: whether a position is required, and how often to report.
        /// </summary>
        [HttpPost("Report")]
        public async Task<APIResponse> Report([FromForm] APIRequest apiRequest)
        {
            var userId = HttpContext.Items["UserId"] as int? ?? 0;
            if (userId <= 0) return ResponseProcess.GetUnauthorizedResponse(Messages.Common.Message.InvalidSession);

            var request = Read<ReportRequest>(apiRequest) ?? new ReportRequest();
            var policy = new
            {
                Required = _options.Login.RequireLocation,
                IntervalSeconds = 600,
                Recorded = false,
            };

            try
            {
                bool hasFix = LoginSecurityService.IsCoordinatePair(request.Latitude, request.Longitude);
                string status = Clip(Normalise(request.Status, hasFix), 20);

                // A position that claims to be fine but is not a coordinate is a malformed client,
                // not a "denied" — refuse it rather than record nonsense.
                if (status == "ok" && !hasFix)
                    return ResponseProcess.GetFailResponse("Send a valid latitude and longitude, or a status saying why there is none.");

                var now = DateTime.Now;

                // Login History carries a position for every session, not only for the moment of
                // a password sign-in. Separate try: it must never cost the trail its row.
                try { await RecordSessionLocation(userId, request, hasFix, now); }
                catch (Exception ex) { _logger.Write(ex); }

                var last = await _db.UserLocationLogs.AsNoTracking()
                    .Where(x => x.UserID == userId && !x.IsDeleted)
                    .OrderByDescending(x => x.UserLocationLogID)
                    .Select(x => new { x.Latitude, x.Longitude, x.Status, x.DateTime })
                    .FirstOrDefaultAsync();

                if (last != null && now - last.DateTime < DedupeWindow && last.Status == status &&
                    (!hasFix || DistanceMeters(last.Latitude, last.Longitude, request.Latitude, request.Longitude) < DedupeMeters))
                {
                    return Payload(policy);
                }

                _db.UserLocationLogs.Add(new UserLocationLog
                {
                    UserID = userId,
                    Latitude = hasFix ? Clip(request.Latitude.Trim(), 32) : string.Empty,
                    Longitude = hasFix ? Clip(request.Longitude.Trim(), 32) : string.Empty,
                    AccuracyMeters = hasFix && request.Accuracy is > 0 and < 1_000_000 ? Math.Round(request.Accuracy.Value, 1) : null,
                    Source = Clip(OneOf(request.Source, "Heartbeat", "Login", "Heartbeat", "Resume", "Manual"), 20),
                    Status = status,
                    Channel = Clip(OneOf(request.Channel, "Web", "Android", "Web"), 20),
                    IsMock = hasFix && request.Mock,
                    DeviceID = Clip(ClientNetwork.DeviceId(HttpContext, request.DeviceID), 150),
                    AppVersion = Clip(request.AppVersion ?? string.Empty, 30),
                    IPAddress = Clip(IPAddressHelper.GetClientIPAddress(HttpContext) ?? string.Empty, 150),
                    UserAgent = Clip(ClientNetwork.UserAgent(HttpContext), 500),
                    FixTime = FromEpoch(request.FixTime),
                    DateTime = now,
                    UpdatedateTime = now,
                    IsDeleted = false,
                });
                await _db.SaveChangesAsync();
                return Payload(policy with { Recorded = true });
            }
            catch (Exception ex)
            {
                // A failed write must never sign anybody out or block the app; report the policy anyway.
                _logger.Write(ex);
                return Payload(policy);
            }
        }

        /// <summary>
        /// Keeps Login History's Latitude / Longitude filled for sessions that did not sign in
        /// with a position.
        ///
        /// A sign-in row is written once, with whatever the browser could tell the login form at
        /// that moment. A session kept alive by refresh tokens never signs in again, so a user who
        /// signed in on the 27th (location not yet granted, or the fix too slow) and reopened the
        /// console on the 29th had a login history with no coordinates at all — although the
        /// console was reporting a position the whole time. Two rules, both per user and device:
        ///
        ///  1. Backfill. The newest successful sign-in / resume row that has no coordinates gets
        ///     this fix. Only the newest: an older empty row belongs to an older session and this
        ///     position says nothing about where that one was. A row that already has coordinates
        ///     is never overwritten.
        ///
        ///  2. Resume. When a stored session is opened (page load / app start) and this device has
        ///     no login-history row yet today, a "Session resumed" row is written with this
        ///     position — so the day it was used shows in the report with where it was used from.
        ///     Once a day per device keeps reloads and tab switches out of the report.
        /// </summary>
        private async Task RecordSessionLocation(int userId, ReportRequest request, bool hasFix, DateTime now)
        {
            string deviceId = Clip(ClientNetwork.DeviceId(HttpContext, request.DeviceID), 150);
            string lat = hasFix ? Clip(request.Latitude.Trim(), 32) : string.Empty;
            string lng = hasFix ? Clip(request.Longitude.Trim(), 32) : string.Empty;

            var mine = _db.LoginHistories.Where(l => l.UserID == userId && !l.IsDeleted);
            // Same device when both sides know it; a row or a client without a device id still matches.
            if (deviceId.Length > 0) mine = mine.Where(l => l.DeviceID == "" || l.DeviceID == deviceId);

            if (request.SessionOpen)
            {
                var today = now.Date;
                bool seenToday = await mine.AnyAsync(l => l.Date >= today);
                if (!seenToday)
                {
                    _db.LoginHistories.Add(new LoginHistory
                    {
                        UserID = userId,
                        IPAddress = Clip(IPAddressHelper.GetClientIPAddress(HttpContext) ?? string.Empty, 150),
                        Token = string.Empty,
                        Through = Clip(OneOf(request.Channel, "Web", "Android", "Web"), 20),
                        Date = now,
                        LoginMessage = SessionResumedMessage,
                        Location = hasFix ? $"{lat},{lng}" : string.Empty,
                        Latitude = lat,
                        Longitude = lng,
                        UserAgent = Clip(ClientNetwork.UserAgent(HttpContext), 500),
                        DeviceID = deviceId,
                        SimCardDetails = string.Empty,
                        DateTime = now,
                        UpdatedateTime = now,
                        IsDeleted = false,
                    });
                    await _db.SaveChangesAsync();
                    return; // the new row already carries this fix
                }
            }

            if (!hasFix) return;

            // Successful sign-ins are written as "Login successful" (AuthService) and "Login Success"
            // (CredentialService); failed attempts must never be given a position they did not have.
            var newest = await mine
                .Where(l => (l.LoginMessage.Contains("uccess") && !l.LoginMessage.Contains("unsuccess") && !l.LoginMessage.Contains("fail"))
                    || l.LoginMessage == SessionResumedMessage)
                .Where(l => l.Date >= now.AddDays(-30))
                .OrderByDescending(l => l.LoginHistoryID)
                .FirstOrDefaultAsync();
            if (newest == null || !string.IsNullOrWhiteSpace(newest.Latitude)) return;

            newest.Latitude = lat;
            newest.Longitude = lng;
            if (string.IsNullOrWhiteSpace(newest.Location)) newest.Location = $"{lat},{lng}";
            newest.UpdatedateTime = now;
            await _db.SaveChangesAsync();
        }

        private const string SessionResumedMessage = "Session resumed";

        // ------------------------------------------------------------------ latest

        /// <summary>Every user's last known position — newest report first.</summary>
        [HttpPost("Latest")]
        public async Task<APIResponse> Latest([FromForm] APIRequest apiRequest)
        {
            var q = Read<LatestQuery>(apiRequest) ?? new LatestQuery();
            try
            {
                int size = Math.Clamp(q.PageSize, 1, 500), page = Math.Max(1, q.PageNumber);
                int staleMinutes = Math.Clamp(q.StaleMinutes, 1, 7 * 24 * 60);
                var now = DateTime.Now;

                var users = _db.UserMasters.AsNoTracking().Where(u => !u.IsDeleted);
                if (q.UserTypeID > 0) users = users.Where(u => u.UserTypeID == q.UserTypeID);
                if (!string.IsNullOrWhiteSpace(q.Search))
                {
                    string s = q.Search.Trim();
                    users = users.Where(u => u.PersonName.Contains(s) || u.MobileNumber.Contains(s) || u.FirmName.Contains(s));
                }
                var userRows = await users
                    .Select(u => new { u.UserMasterID, u.PersonName, u.FirmName, u.MobileNumber, u.UserTypeID, u.IsActive, TypeName = u.UserType != null ? u.UserType.UserType : "" })
                    .ToListAsync();
                var ids = userRows.Select(u => u.UserMasterID).ToList();

                // Newest report of any kind, and newest report that carried a position.
                var lastAnyIds = await _db.UserLocationLogs.AsNoTracking()
                    .Where(x => !x.IsDeleted && ids.Contains(x.UserID))
                    .GroupBy(x => x.UserID).Select(g => g.Max(x => x.UserLocationLogID)).ToListAsync();
                var lastFixIds = await _db.UserLocationLogs.AsNoTracking()
                    .Where(x => !x.IsDeleted && x.Status == "ok" && ids.Contains(x.UserID))
                    .GroupBy(x => x.UserID).Select(g => g.Max(x => x.UserLocationLogID)).ToListAsync();
                var wanted = lastAnyIds.Concat(lastFixIds).Distinct().ToList();
                var logs = await _db.UserLocationLogs.AsNoTracking()
                    .Where(x => wanted.Contains(x.UserLocationLogID)).ToListAsync();
                var lastAny = logs.GroupBy(x => x.UserID).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.UserLocationLogID).First());
                var lastFix = logs.Where(x => x.Status == "ok").GroupBy(x => x.UserID)
                    .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.UserLocationLogID).First());

                // Sign-ins from before the trail existed still carry a position — use it as the
                // fallback so the screen is useful on day one.
                var loginIds = await _db.LoginHistories.AsNoTracking()
                    .Where(l => !l.IsDeleted && l.Latitude != "" && ids.Contains(l.UserID))
                    .GroupBy(l => l.UserID).Select(g => g.Max(l => l.LoginHistoryID)).ToListAsync();
                var logins = await _db.LoginHistories.AsNoTracking()
                    .Where(l => loginIds.Contains(l.LoginHistoryID))
                    .Select(l => new { l.UserID, l.Latitude, l.Longitude, l.Date, l.Through, l.IPAddress, l.DeviceID })
                    .ToListAsync();
                var lastLogin = logins.GroupBy(l => l.UserID).ToDictionary(g => g.Key, g => g.OrderByDescending(l => l.Date).First());

                var rows = userRows.Select(u =>
                {
                    lastAny.TryGetValue(u.UserMasterID, out var any);
                    lastFix.TryGetValue(u.UserMasterID, out var fix);
                    lastLogin.TryGetValue(u.UserMasterID, out var login);

                    // The position shown: the newest of (last good ping, last sign-in with a position).
                    bool useLogin = login != null && (fix == null || login.Date > fix.DateTime);
                    DateTime? positionAt = useLogin ? login!.Date : fix?.DateTime;
                    DateTime? lastSeen = new[] { any?.DateTime, login?.Date }.Where(d => d.HasValue).Max();
                    double? minutesAgo = lastSeen.HasValue ? Math.Round((now - lastSeen.Value).TotalMinutes, 1) : null;

                    string state =
                        lastSeen == null ? "never" :
                        any != null && any.Status != "ok" && any.DateTime >= (positionAt ?? DateTime.MinValue) ? "denied" :
                        minutesAgo <= staleMinutes ? "live" : "stale";

                    return new
                    {
                        UserID = u.UserMasterID,
                        u.PersonName,
                        u.FirmName,
                        u.MobileNumber,
                        u.UserTypeID,
                        UserType = u.TypeName,
                        u.IsActive,
                        Latitude = useLogin ? login!.Latitude : fix?.Latitude ?? string.Empty,
                        Longitude = useLogin ? login!.Longitude : fix?.Longitude ?? string.Empty,
                        AccuracyMeters = useLogin ? null : fix?.AccuracyMeters,
                        PositionAt = positionAt,
                        PositionSource = useLogin ? "Login" : fix?.Source ?? string.Empty,
                        Channel = useLogin ? login!.Through : fix?.Channel ?? any?.Channel ?? string.Empty,
                        IsMock = !useLogin && (fix?.IsMock ?? false),
                        LastStatus = any?.Status ?? (login != null ? "ok" : string.Empty),
                        LastSeen = lastSeen,
                        MinutesAgo = minutesAgo,
                        AppVersion = any?.AppVersion ?? string.Empty,
                        DeviceID = any?.DeviceID ?? login?.DeviceID ?? string.Empty,
                        IPAddress = any?.IPAddress ?? login?.IPAddress ?? string.Empty,
                        State = state,
                    };
                }).ToList();

                var counts = new
                {
                    All = rows.Count,
                    Live = rows.Count(r => r.State == "live"),
                    Stale = rows.Count(r => r.State == "stale"),
                    Denied = rows.Count(r => r.State == "denied"),
                    Never = rows.Count(r => r.State == "never"),
                    Mock = rows.Count(r => r.IsMock),
                };

                string filter = (q.Filter ?? "all").Trim().ToLowerInvariant();
                var filtered = filter switch
                {
                    "live" or "stale" or "denied" or "never" => rows.Where(r => r.State == filter),
                    "mock" => rows.Where(r => r.IsMock),
                    _ => rows,
                };
                var ordered = filtered.OrderByDescending(r => r.LastSeen ?? DateTime.MinValue).ThenBy(r => r.PersonName).ToList();

                return Payload(new
                {
                    TotalRecords = ordered.Count,
                    PageNumber = page,
                    PageSize = size,
                    StaleMinutes = staleMinutes,
                    Counts = counts,
                    Data = ordered.Skip((page - 1) * size).Take(size),
                });
            }
            catch (Exception ex) { _logger.Write(ex); return ResponseProcess.GetErrorResponse(Messages.Common.Message.ExceptionOccured); }
        }

        // ----------------------------------------------------------------- history

        /// <summary>One user's trail: periodic reports and sign-ins, newest first.</summary>
        [HttpPost("History")]
        public async Task<APIResponse> History([FromForm] APIRequest apiRequest)
        {
            var q = Read<HistoryQuery>(apiRequest);
            if (q == null || q.UserID <= 0) return ResponseProcess.GetFailResponse(Messages.Common.Message.InvalidRequest);
            try
            {
                var from = (q.FromDate ?? DateTime.Today).Date;
                var to = (q.ToDate ?? DateTime.Today).Date.AddDays(1);
                int take = Math.Clamp(q.Take, 1, 2000);

                var pings = await _db.UserLocationLogs.AsNoTracking()
                    .Where(x => x.UserID == q.UserID && !x.IsDeleted && x.DateTime >= from && x.DateTime < to)
                    .OrderByDescending(x => x.UserLocationLogID).Take(take)
                    .Select(x => new
                    {
                        At = x.DateTime, x.Latitude, x.Longitude, x.AccuracyMeters, x.Source, x.Status, x.Channel,
                        x.IsMock, x.AppVersion, x.DeviceID, x.IPAddress,
                    })
                    .ToListAsync();

                // Sign-ins recorded before the trail existed (they also write a Login ping now, so
                // only those older than the first ping are taken, to avoid listing a sign-in twice).
                DateTime firstPing = await _db.UserLocationLogs.AsNoTracking()
                    .Where(x => x.UserID == q.UserID && !x.IsDeleted)
                    .OrderBy(x => x.UserLocationLogID).Select(x => (DateTime?)x.DateTime).FirstOrDefaultAsync() ?? DateTime.MaxValue;
                var logins = await _db.LoginHistories.AsNoTracking()
                    .Where(l => l.UserID == q.UserID && !l.IsDeleted && l.Date >= from && l.Date < to && l.Date < firstPing)
                    .OrderByDescending(l => l.LoginHistoryID).Take(take)
                    .Select(l => new
                    {
                        At = l.Date, l.Latitude, l.Longitude, AccuracyMeters = (double?)null, Source = "Login",
                        Status = l.Latitude != "" ? "ok" : "unavailable", Channel = l.Through, IsMock = false,
                        AppVersion = "", l.DeviceID, l.IPAddress,
                    })
                    .ToListAsync();

                var rows = pings.Concat(logins).OrderByDescending(r => r.At).Take(take).ToList();
                return Payload(new { TotalRecords = rows.Count, Data = rows });
            }
            catch (Exception ex) { _logger.Write(ex); return ResponseProcess.GetErrorResponse(Messages.Common.Message.ExceptionOccured); }
        }

        // ----------------------------------------------------------------- helpers

        /// <summary>
        /// The sign-in's position, as the first point of the session's trail. Best-effort: called
        /// from the login path, so it swallows everything.
        /// </summary>
        public static async Task RecordLogin(HttpContext http, int userId, string? latitude, string? longitude, string? deviceType, string? deviceId)
        {
            try
            {
                if (userId <= 0) return;
                var db = http.RequestServices.GetService<ApplicationDbContext>();
                if (db == null) return;
                bool hasFix = LoginSecurityService.IsCoordinatePair(latitude, longitude);
                var now = DateTime.Now;
                db.UserLocationLogs.Add(new UserLocationLog
                {
                    UserID = userId,
                    Latitude = hasFix ? Clip(latitude!.Trim(), 32) : string.Empty,
                    Longitude = hasFix ? Clip(longitude!.Trim(), 32) : string.Empty,
                    Source = "Login",
                    Status = hasFix ? "ok" : "unavailable",
                    Channel = string.Equals(deviceType, "Android", StringComparison.OrdinalIgnoreCase) ? "Android" : "Web",
                    DeviceID = Clip(ClientNetwork.DeviceId(http, deviceId), 150),
                    IPAddress = Clip(IPAddressHelper.GetClientIPAddress(http) ?? string.Empty, 150),
                    UserAgent = Clip(ClientNetwork.UserAgent(http), 500),
                    DateTime = now,
                    UpdatedateTime = now,
                });
                await db.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                new Logger().Write(ex);
            }
        }

        private static string Normalise(string? status, bool hasFix)
        {
            var s = (status ?? string.Empty).Trim().ToLowerInvariant();
            if (s.Length == 0) return hasFix ? "ok" : "unavailable";
            return s is "ok" or "denied" or "off" or "unavailable" or "insecure" or "unsupported" ? s : "unavailable";
        }

        private static string OneOf(string? value, string fallback, params string[] allowed)
        {
            var v = (value ?? string.Empty).Trim();
            return allowed.FirstOrDefault(a => a.Equals(v, StringComparison.OrdinalIgnoreCase)) ?? fallback;
        }

        private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];

        private static DateTime? FromEpoch(long? ms)
        {
            if (ms is null or <= 0) return null;
            try { return DateTimeOffset.FromUnixTimeMilliseconds(ms.Value).LocalDateTime; }
            catch { return null; }
        }

        private static double DistanceMeters(string lat1, string lng1, string lat2, string lng2)
        {
            if (!double.TryParse(lat1, NumberStyles.Float, CultureInfo.InvariantCulture, out var a1) ||
                !double.TryParse(lng1, NumberStyles.Float, CultureInfo.InvariantCulture, out var o1) ||
                !double.TryParse(lat2, NumberStyles.Float, CultureInfo.InvariantCulture, out var a2) ||
                !double.TryParse(lng2, NumberStyles.Float, CultureInfo.InvariantCulture, out var o2))
                return double.MaxValue;
            const double R = 6_371_000;
            double dLat = (a2 - a1) * Math.PI / 180, dLng = (o2 - o1) * Math.PI / 180;
            double h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                       Math.Cos(a1 * Math.PI / 180) * Math.Cos(a2 * Math.PI / 180) * Math.Sin(dLng / 2) * Math.Sin(dLng / 2);
            return 2 * R * Math.Asin(Math.Min(1, Math.Sqrt(h)));
        }
    }
}
