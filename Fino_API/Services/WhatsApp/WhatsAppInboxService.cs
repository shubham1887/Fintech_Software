using System.Text.RegularExpressions;
using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Helpers;
using FintechApp.Interfaces.Services;
using FintechApp.Requests;
using FintechApp.Requests.WhatsApp;
using FintechApp.Responses.WhatsApp;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;

namespace FintechApp.Services.WhatsApp
{
    /// <summary>
    /// The admin WhatsApp inbox: stores what the bridge hands over, and serves the panel.
    ///
    /// Unread counting follows the phone: an incoming message adds one, opening the chat in the
    /// panel clears it (and sends blue ticks), and reading or replying on the phone clears it too -
    /// so the badge never disagrees with the handset in the admin's pocket.
    /// </summary>
    public class WhatsAppInboxService : IWhatsAppInboxService
    {
        private const int MaxContactNames = 20000;
        private static readonly Regex MediaFileRx = new("^[a-f0-9]{40}\\.[a-z0-9]{1,6}$", RegexOptions.Compiled);

        private readonly ApplicationDbContext _db;
        private readonly WhatsAppBridgeHost _host;
        private readonly Logger _logger = new();

        public WhatsAppInboxService(ApplicationDbContext db, WhatsAppBridgeHost host)
        {
            _db = db;
            _host = host;
        }

        // =================================================================== ingest

        public async Task ApplyBridgeEvents(JArray events, CancellationToken ct)
        {
            var chats = new Dictionary<string, WhatsAppChat>(StringComparer.OrdinalIgnoreCase);

            // Names first: a history sync sends the address book alongside the messages it names.
            foreach (var e in events.OfType<JObject>().Where(e => e.Value<string>("type") == "contact"))
            {
                string jid = e["data"]?.Value<string>("jid") ?? "";
                string name = Clip(e["data"]?.Value<string>("name"), 200);
                // A bridge older than 1.2 does not say; its names were mostly the address book's.
                bool saved = e["data"]?.Value<bool?>("saved") ?? true;
                RememberName(jid, name, saved);
            }
            await ApplyContactNames(events, ct);

            foreach (var e in events.OfType<JObject>())
            {
                if (e["data"] is not JObject d) continue;
                switch (e.Value<string>("type"))
                {
                    case "message": await IngestMessage(d, chats, ct); break;
                    case "status": await ApplyStatus(d, ct); break;
                    case "revoke": await ApplyRevoke(d, ct); break;
                    case "edit": await ApplyEdit(d, ct); break;
                    case "chatread": await ApplyChatRead(d, chats, ct); break;
                    case "group": await ApplyGroupName(d, chats, ct); break;
                    case "chat": await ApplyChat(d, chats, ct); break;
                    case "chatdelete": await ApplyChatDelete(d, chats, ct); break;
                    case "connection":
                        // Unlinked - from the panel or from the phone's "Linked devices". Like
                        // WhatsApp Web, nothing of that account may stay on screen afterwards.
                        if (string.Equals(d.Value<string>("state"), "logged_out", StringComparison.OrdinalIgnoreCase))
                        {
                            await _db.SaveChangesAsync(ct);
                            await PurgeAll(ct);
                            chats.Clear();
                        }
                        break;
                }
            }
            await _db.SaveChangesAsync(ct);
            _host.SaveContactNamesIfDirty();
        }

        /// <summary>
        /// Keep a name for a WhatsApp id. A saved (address-book) name is never replaced by what the
        /// person calls themselves.
        /// </summary>
        private void RememberName(string jid, string name, bool saved)
        {
            if (jid.Length == 0 || name.Length == 0) return;
            if (!saved && _host.SavedContacts.ContainsKey(jid)) return;
            bool known = _host.ContactNames.TryGetValue(jid, out string? before);
            if (!known && _host.ContactNames.Count >= MaxContactNames) return;
            if (before != name) { _host.ContactNames[jid] = name; _host.MarkContactsDirty(); }
            if (saved && _host.SavedContacts.TryAdd(jid, 1)) _host.MarkContactsDirty();
        }

        /// <summary>
        /// The name WhatsApp would show for each person: the admin's own name for them - their chat's
        /// name in this panel, else the phone's address book. Absent = not saved; the caller then
        /// falls back to what they call themselves, shown with their number.
        /// </summary>
        private async Task<Dictionary<string, string>> SavedNames(IEnumerable<string> jids, CancellationToken ct = default)
        {
            var list = jids.Where(j => j.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (list.Count == 0) return names;

            foreach (var chunk in list.Chunk(500))
            {
                var rows = await _db.WhatsAppChats.AsNoTracking()
                    .Where(c => chunk.Contains(c.Jid) && !c.IsGroup && !c.IsDeleted)
                    .Select(c => new { c.Jid, c.Name, c.Phone })
                    .ToListAsync(ct);
                foreach (var c in rows)
                    if (c.Name.Length > 0 && c.Name != c.Phone && c.Name != "+" + c.Phone) names[c.Jid] = c.Name;
            }
            foreach (string j in list)
            {
                if (names.ContainsKey(j) || !_host.SavedContacts.ContainsKey(j)) continue;
                if (_host.ContactNames.TryGetValue(j, out string? n) && n.Length > 0) names[j] = n;
            }
            return names;
        }

        private async Task ApplyContactNames(JArray events, CancellationToken ct)
        {
            var named = events.OfType<JObject>()
                .Where(e => e.Value<string>("type") == "contact")
                .Select(e => (Jid: e["data"]?.Value<string>("jid") ?? "", Name: Clip(e["data"]?.Value<string>("name"), 200)))
                .Where(x => x.Jid.Length > 0 && x.Name.Length > 0)
                .GroupBy(x => x.Jid, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Last().Name, StringComparer.OrdinalIgnoreCase);
            if (named.Count == 0) return;

            foreach (var chunk in named.Keys.Chunk(500))
            {
                var rows = await _db.WhatsAppChats.Where(c => chunk.Contains(c.Jid)).ToListAsync(ct);
                foreach (var c in rows)
                {
                    // Never overwrite a name the admin typed in the panel.
                    if (c.Name.Length == 0 || c.Name == c.Phone) c.Name = named[c.Jid];
                }
            }
        }

        private async Task<WhatsAppChat> GetOrCreateChat(string jid, string pushName, Dictionary<string, WhatsAppChat> cache, CancellationToken ct)
        {
            if (cache.TryGetValue(jid, out var cached)) return cached;
            var chat = await _db.WhatsAppChats.FirstOrDefaultAsync(c => c.Jid == jid, ct);
            if (chat == null)
            {
                string phone = PhoneOf(jid);
                bool group = IsGroupJid(jid);
                _host.ContactNames.TryGetValue(jid, out string? saved);
                chat = new WhatsAppChat
                {
                    Jid = jid,
                    Phone = phone,
                    Name = Clip(saved ?? pushName, 200),
                    IsGroup = group,
                    LinkedUserID = group ? null : await FindLinkedUser(phone, ct),
                    DateTime = DateTime.UtcNow,
                    UpdatedateTime = DateTime.UtcNow,
                    IsDeleted = false,
                };
                _db.WhatsAppChats.Add(chat);
                await _db.SaveChangesAsync(ct); // the messages below need its id
            }
            else if (chat.IsDeleted)
            {
                chat.IsDeleted = false;
            }
            cache[jid] = chat;
            return chat;
        }

        private async Task IngestMessage(JObject d, Dictionary<string, WhatsAppChat> chats, CancellationToken ct)
        {
            string jid = d.Value<string>("jid") ?? "";
            string waId = d.Value<string>("id") ?? "";
            if (jid.Length == 0 || waId.Length == 0) return;

            bool fromMe = d.Value<bool?>("fromMe") ?? false;
            bool historical = d.Value<bool?>("historical") ?? false;
            bool group = IsGroupJid(jid);
            string pushName = fromMe ? "" : (d.Value<string>("pushName") ?? "");
            // In a group the push name is the SENDER's, not the chat's - the chat is named after
            // the group's subject.
            string groupName = Clip(d.Value<string>("groupName"), 200);
            var chat = await GetOrCreateChat(jid, group ? groupName : pushName, chats, ct);
            if (group)
            {
                if (groupName.Length > 0 && chat.Name.Length == 0) chat.Name = groupName;
            }
            else if (!fromMe && pushName.Length > 0 && (chat.Name.Length == 0 || chat.Name == chat.Phone)) chat.Name = Clip(pushName, 200);

            string senderJid = group && !fromMe ? Clip(d.Value<string>("senderJid"), 100) : "";
            string senderName = "";
            if (senderJid.Length > 0)
            {
                // The admin's own name for them first, then what they call themselves.
                var saved = await SavedNames([senderJid], ct);
                senderName = Clip(saved.TryGetValue(senderJid, out string? s) ? s : pushName, 200);
                RememberName(senderJid, pushName, saved: false);
            }

            var media = d["media"] as JObject;
            var at = FromUnix(d.Value<long?>("timestamp") ?? 0);

            var msg = await FindMessage(chat.WhatsAppChatID, waId, ct);
            bool isNew = msg == null;
            if (msg == null)
            {
                msg = new WhatsAppMessage
                {
                    WhatsAppChatID = chat.WhatsAppChatID,
                    WaMessageID = Clip(waId, 100),
                    RemoteJid = Clip(d.Value<string>("remoteJid") ?? jid, 100),
                    FromMe = fromMe,
                    MessageType = Clip(d.Value<string>("type") ?? "text", 20),
                    Body = d.Value<string>("text") ?? "",
                    QuotedWaMessageID = Clip(d.Value<string>("quotedId"), 100),
                    SenderJid = senderJid,
                    SenderRaw = group && !fromMe ? Clip(d.Value<string>("senderRaw"), 100) : "",
                    SenderName = senderName,
                    Status = fromMe ? "sent" : "received",
                    IsHistorical = historical,
                    MessageAt = at,
                    DateTime = DateTime.UtcNow,
                    UpdatedateTime = DateTime.UtcNow,
                    IsDeleted = false,
                };
                _db.WhatsAppMessages.Add(msg);
            }
            if (media != null && msg.MediaFile.Length == 0)
            {
                msg.MediaFile = Clip(media.Value<string>("file"), 120);
                msg.MediaMime = Clip(media.Value<string>("mime"), 100);
                msg.MediaFileName = Clip(media.Value<string>("fileName"), 255);
                msg.MediaSize = media.Value<long?>("size") ?? 0;
                msg.MediaCanDownload = msg.MediaFile.Length == 0 && (media.Value<bool?>("canDownload") ?? false);
                if (msg.MessageType == "audio" && (media.Value<bool?>("ptt") ?? false) && msg.Body.Length == 0) msg.Body = "";
            }
            msg.UpdatedateTime = DateTime.UtcNow;

            if (!isNew) return;

            // A chat listed by the history sync before its messages came has a time but no line yet.
            bool newer = chat.LastMessageAt == null || at >= chat.LastMessageAt;
            if (newer || chat.LastMessageText.Length == 0)
            {
                if (newer) chat.LastMessageAt = at;
                chat.LastMessageText = GroupPreview(msg);
                chat.LastFromMe = fromMe;
                chat.LastStatus = msg.Status;
            }
            if (!historical)
            {
                if (fromMe) chat.UnreadCount = 0;     // answered from the phone = read
                else
                {
                    chat.UnreadCount += 1;
                    chat.IsArchived = false;          // a new message brings an archived chat back, as on the phone
                }
            }
            chat.UpdatedateTime = DateTime.UtcNow;
        }

        private static readonly Dictionary<string, int> StatusRank = new()
        {
            ["failed"] = 0, ["pending"] = 1, ["sent"] = 2, ["delivered"] = 3, ["read"] = 4,
        };

        private async Task ApplyStatus(JObject d, CancellationToken ct)
        {
            var chat = await _db.WhatsAppChats.FirstOrDefaultAsync(c => c.Jid == (d.Value<string>("jid") ?? ""), ct);
            if (chat == null) return;
            var msg = await FindMessage(chat.WhatsAppChatID, d.Value<string>("id") ?? "", ct);
            if (msg == null || !msg.FromMe) return;
            string next = d.Value<string>("status") ?? "";
            if (!StatusRank.TryGetValue(next, out int nextRank)) return;
            StatusRank.TryGetValue(msg.Status, out int curRank);
            // Ticks only move forward; "failed" only replaces a message that never left.
            if (nextRank > curRank || (next == "failed" && curRank <= 2))
            {
                msg.Status = next;
                msg.UpdatedateTime = DateTime.UtcNow;
                if (chat.LastFromMe && chat.LastMessageAt == msg.MessageAt) chat.LastStatus = next;
            }
        }

        private async Task ApplyRevoke(JObject d, CancellationToken ct)
        {
            var chat = await _db.WhatsAppChats.FirstOrDefaultAsync(c => c.Jid == (d.Value<string>("jid") ?? ""), ct);
            if (chat == null) return;
            var msg = await FindMessage(chat.WhatsAppChatID, d.Value<string>("id") ?? "", ct);
            if (msg == null || msg.IsRevoked) return;
            msg.IsRevoked = true;
            msg.UpdatedateTime = DateTime.UtcNow;
            if (chat.LastMessageAt == msg.MessageAt) chat.LastMessageText = "This message was deleted";
        }

        private async Task ApplyEdit(JObject d, CancellationToken ct)
        {
            var chat = await _db.WhatsAppChats.FirstOrDefaultAsync(c => c.Jid == (d.Value<string>("jid") ?? ""), ct);
            if (chat == null) return;
            var msg = await FindMessage(chat.WhatsAppChatID, d.Value<string>("id") ?? "", ct);
            string text = d.Value<string>("text") ?? "";
            if (msg == null || text.Length == 0) return;
            msg.Body = text;
            msg.IsEdited = msg.MessageType != "call"; // a call line turning into its outcome is not an edit
            msg.UpdatedateTime = DateTime.UtcNow;
            if (chat.LastMessageAt == msg.MessageAt) chat.LastMessageText = Preview(msg);
        }

        private async Task ApplyChatRead(JObject d, Dictionary<string, WhatsAppChat> chats, CancellationToken ct)
        {
            string jid = d.Value<string>("jid") ?? "";
            var chat = chats.TryGetValue(jid, out var c) ? c : await _db.WhatsAppChats.FirstOrDefaultAsync(x => x.Jid == jid, ct);
            if (chat != null && chat.UnreadCount != 0)
            {
                chat.UnreadCount = 0;
                chat.UpdatedateTime = DateTime.UtcNow;
            }
        }

        private async Task<WhatsAppMessage?> FindMessage(int chatId, string waId, CancellationToken ct)
        {
            if (waId.Length == 0) return null;
            return _db.WhatsAppMessages.Local.FirstOrDefault(m => m.WhatsAppChatID == chatId && m.WaMessageID == waId)
                ?? await _db.WhatsAppMessages.FirstOrDefaultAsync(m => m.WhatsAppChatID == chatId && m.WaMessageID == waId, ct);
        }

        private async Task<int?> FindLinkedUser(string phone, CancellationToken ct)
        {
            if (phone.Length < 10) return null;
            string last10 = phone[^10..];
            try
            {
                int id = await _db.UserMasters.AsNoTracking()
                    .Where(u => !u.IsDeleted && (u.MobileNumber == last10 || u.MobileNumber == phone || u.WhatsAppNumber == last10 || u.WhatsAppNumber == phone))
                    .OrderBy(u => u.UserMasterID)
                    .Select(u => u.UserMasterID)
                    .FirstOrDefaultAsync(ct);
                return id > 0 ? id : null;
            }
            catch (Exception ex)
            {
                _logger.Write(ex);
                return null;
            }
        }

        /// <summary>
        /// Removes every chat, message and downloaded file. Called whenever the number is unlinked:
        /// the inbox belongs to the linked account, and after a logout - or before somebody links a
        /// different number - none of it may remain readable in the panel.
        /// </summary>
        public async Task<int> PurgeAll(CancellationToken ct)
        {
            int messages = await _db.WhatsAppMessages.ExecuteDeleteAsync(ct);
            int chats = await _db.WhatsAppChats.ExecuteDeleteAsync(ct);
            _db.ChangeTracker.Clear();
            _host.ForgetContactNames();

            if (_host.DataPath.Length > 0 && Directory.Exists(_host.MediaPath))
            {
                foreach (string file in Directory.EnumerateFiles(_host.MediaPath))
                {
                    try { File.Delete(file); } catch (Exception ex) { _logger.Write(ex); }
                }
            }
            _host.NotifyChanged();
            return messages + chats;
        }

        // =================================================================== status

        public async Task<WhatsAppSummaryResponse> GetSummary()
        {
            // Read before the counts: a change landing in between then shows up as a newer
            // version on the next call rather than being missed.
            long version = _host.Version;
            var snap = _host.Snapshot;
            var live = _db.WhatsAppChats.AsNoTracking().Where(c => !c.IsDeleted && !c.IsArchived && c.UnreadCount > 0);
            int messages = await live.SumAsync(c => (int?)c.UnreadCount) ?? 0;
            int chats = await live.CountAsync();
            DateTime? lastIn = await _db.WhatsAppChats.AsNoTracking()
                .Where(c => !c.IsDeleted && !c.LastFromMe && c.LastMessageAt != null)
                .MaxAsync(c => c.LastMessageAt);

            return new WhatsAppSummaryResponse
            {
                State = snap.State,
                Connected = snap.Connected,
                Phone = snap.Phone,
                UnreadMessages = messages,
                UnreadChats = chats,
                LastIncomingAt = Iso(lastIn),
                LastError = snap.Connected ? "" : snap.LastError,
                Version = version,
            };
        }

        public async Task<WhatsAppStatusResponse> GetStatus(bool fresh)
        {
            var snap = _host.Snapshot;
            if (fresh && _host.CanRun)
            {
                var res = await _host.GetAsync("status");
                if (res.Ok && res.Body != null)
                {
                    snap = WhatsAppBridgeHost.ToSnapshot(res.Body);
                    _host.Snapshot = snap;
                }
            }
            return ToStatus(snap);
        }

        private WhatsAppStatusResponse ToStatus(WhatsAppSnapshot s) => new()
        {
            State = s.State,
            Connected = s.Connected,
            CanConnect = _host.CanRun,
            Phone = s.Phone,
            Name = s.Name,
            Qr = s.State == "qr" ? s.Qr : "",
            LastError = s.LastError.Length > 0 ? s.LastError : _host.SetupProblem,
            ConnectedSince = s.ConnectedSince,
            LastDisconnectAt = s.LastDisconnectAt,
            HasSession = s.HasSession,
            Pending = s.Pending,
            EngineVersion = s.BridgeVersion.Length > 0 ? $"bridge {s.BridgeVersion} · WA {s.WaVersion}" : "",
        };

        public async Task<WhatsAppResult<WhatsAppStatusResponse>> Connect()
        {
            if (!_host.CanRun) return WhatsAppResult<WhatsAppStatusResponse>.Fail(_host.SetupProblem);
            var res = await _host.PostAsync("connect", null);
            if (!res.Ok || res.Body == null) return WhatsAppResult<WhatsAppStatusResponse>.Fail(res.Error);
            _host.Snapshot = WhatsAppBridgeHost.ToSnapshot(res.Body);
            return WhatsAppResult<WhatsAppStatusResponse>.Success(ToStatus(_host.Snapshot));
        }

        public async Task<WhatsAppResult<WhatsAppStatusResponse>> Logout()
        {
            if (!_host.CanRun) return WhatsAppResult<WhatsAppStatusResponse>.Fail(_host.SetupProblem);
            var res = await _host.PostAsync("logout", null);
            if (!res.Ok || res.Body == null) return WhatsAppResult<WhatsAppStatusResponse>.Fail(res.Error);
            _host.Snapshot = WhatsAppBridgeHost.ToSnapshot(res.Body);
            // Cleared here at once, not when the supervisor next reads the bridge's journal, so
            // the panel is empty the moment the admin's click returns.
            await PurgeAll(CancellationToken.None);
            return WhatsAppResult<WhatsAppStatusResponse>.Success(ToStatus(_host.Snapshot), "WhatsApp has been logged out and its chats removed from the panel.");
        }

        // =================================================================== reading

        public async Task<WhatsAppChatPage> GetChats(WhatsAppChatListRequest request)
        {
            // The list grows as the admin scrolls (every chat and group of the phone is here).
            int size = Math.Clamp(request.PageSize, 1, 1000);
            int page = Math.Max(1, request.PageNumber);
            string filter = (request.Filter ?? "all").Trim().ToLowerInvariant();
            string search = (request.Search ?? "").Trim();

            var all = _db.WhatsAppChats.AsNoTracking().Where(c => !c.IsDeleted);
            var q = filter switch
            {
                "archived" => all.Where(c => c.IsArchived),
                "unread" => all.Where(c => !c.IsArchived && c.UnreadCount > 0),
                _ => all.Where(c => !c.IsArchived),
            };
            if (search.Length > 0)
            {
                string digits = new(search.Where(char.IsDigit).ToArray());
                q = q.Where(c => c.Name.Contains(search)
                    || (digits.Length >= 3 && c.Phone.Contains(digits))
                    || c.LastMessageText.Contains(search)
                    || _db.UserMasters.Any(u => u.UserMasterID == c.LinkedUserID && (u.FirmName.Contains(search) || u.PersonName.Contains(search))));
            }

            int total = await q.CountAsync();
            var rows = await q.OrderByDescending(c => c.IsPinned)
                .ThenByDescending(c => c.LastMessageAt)
                .ThenByDescending(c => c.WhatsAppChatID)
                .Skip((page - 1) * size).Take(size)
                .ToListAsync();

            var items = await ToChatDtos(rows);
            return new WhatsAppChatPage
            {
                Items = items,
                TotalCount = total,
                UnreadChats = await all.CountAsync(c => !c.IsArchived && c.UnreadCount > 0),
                ArchivedCount = await all.CountAsync(c => c.IsArchived),
            };
        }

        private async Task<List<WhatsAppChatDto>> ToChatDtos(List<WhatsAppChat> rows)
        {
            var userIds = rows.Where(r => r.LinkedUserID.HasValue).Select(r => r.LinkedUserID!.Value).Distinct().ToList();
            var users = userIds.Count == 0
                ? new Dictionary<int, (string Person, string Firm, string Type)>()
                : await (from u in _db.UserMasters.AsNoTracking()
                         where userIds.Contains(u.UserMasterID)
                         join t in _db.UserTypeMasters.AsNoTracking() on u.UserTypeID equals t.UserTypeID into tj
                         from t in tj.DefaultIfEmpty()
                         select new { u.UserMasterID, u.PersonName, u.FirmName, Type = t != null ? t.UserType : "" })
                        .ToDictionaryAsync(x => x.UserMasterID, x => (Person: x.PersonName ?? "", Firm: x.FirmName ?? "", Type: x.Type ?? ""));

            return rows.Select(c =>
            {
                var dto = new WhatsAppChatDto
                {
                    WhatsAppChatID = c.WhatsAppChatID,
                    Jid = c.Jid,
                    Phone = c.Phone,
                    Name = c.Name,
                    UnreadCount = c.UnreadCount,
                    LastMessageText = c.LastMessageText,
                    LastMessageAt = Iso(c.LastMessageAt),
                    LastFromMe = c.LastFromMe,
                    LastStatus = c.LastStatus,
                    IsArchived = c.IsArchived,
                    IsPinned = c.IsPinned,
                    IsGroup = c.IsGroup,
                    LinkedUserID = c.LinkedUserID,
                };
                if (c.LinkedUserID.HasValue && users.TryGetValue(c.LinkedUserID.Value, out var u))
                {
                    dto.LinkedUserName = u.Person;
                    dto.LinkedFirmName = u.Firm;
                    dto.LinkedUserType = u.Type;
                }
                return dto;
            }).ToList();
        }

        public async Task<WhatsAppMessagePage?> GetMessages(WhatsAppMessageListRequest request)
        {
            var chat = await _db.WhatsAppChats.AsNoTracking().FirstOrDefaultAsync(c => c.WhatsAppChatID == request.WhatsAppChatID && !c.IsDeleted);
            if (chat == null) return null;
            int size = Math.Clamp(request.PageSize, 1, 200);

            var q = _db.WhatsAppMessages.AsNoTracking().Where(m => m.WhatsAppChatID == chat.WhatsAppChatID && !m.IsDeleted);
            List<WhatsAppMessage> rows;
            bool hasMore = false;
            if (request.AfterID > 0)
            {
                rows = await q.Where(m => m.WhatsAppMessageID > request.AfterID)
                    .OrderBy(m => m.MessageAt).ThenBy(m => m.WhatsAppMessageID).Take(500).ToListAsync();
            }
            else
            {
                if (request.BeforeID > 0)
                {
                    var anchor = await q.Where(m => m.WhatsAppMessageID == request.BeforeID).Select(m => new { m.MessageAt, m.WhatsAppMessageID }).FirstOrDefaultAsync();
                    if (anchor != null)
                        q = q.Where(m => m.MessageAt < anchor.MessageAt || (m.MessageAt == anchor.MessageAt && m.WhatsAppMessageID < anchor.WhatsAppMessageID));
                }
                rows = await q.OrderByDescending(m => m.MessageAt).ThenByDescending(m => m.WhatsAppMessageID).Take(size + 1).ToListAsync();
                hasMore = rows.Count > size;
                rows = rows.Take(size).Reverse().ToList();
            }

            // Quoted replies and "sent by" names, in two small lookups for the whole page.
            var quotedIds = rows.Where(r => r.QuotedWaMessageID.Length > 0).Select(r => r.QuotedWaMessageID).Distinct().ToList();
            var quoted = quotedIds.Count == 0 ? new Dictionary<string, WhatsAppMessage>()
                : (await _db.WhatsAppMessages.AsNoTracking()
                    .Where(m => m.WhatsAppChatID == chat.WhatsAppChatID && quotedIds.Contains(m.WaMessageID))
                    .ToListAsync())
                    .GroupBy(m => m.WaMessageID).ToDictionary(g => g.Key, g => g.First());
            var senderIds = rows.Where(r => r.SentByUserID.HasValue).Select(r => r.SentByUserID!.Value).Distinct().ToList();
            var senders = senderIds.Count == 0 ? new Dictionary<int, string>()
                : await _db.UserMasters.AsNoTracking().Where(u => senderIds.Contains(u.UserMasterID))
                    .ToDictionaryAsync(u => u.UserMasterID, u => u.PersonName ?? "");

            // Group members by the name WhatsApp would show: the admin's own name for them wins over
            // the name stored when the message came in (often what they call themselves).
            var saved = !chat.IsGroup ? new Dictionary<string, string>()
                : await SavedNames(rows.Where(r => !r.FromMe).Select(r => r.SenderJid)
                    .Concat(quoted.Values.Where(q => !q.FromMe).Select(q => q.SenderJid)));

            var items = rows.Select(m =>
            {
                var dto = ToMessageDto(m);
                if (!m.FromMe && saved.TryGetValue(m.SenderJid, out string? own))
                {
                    dto.SenderName = own;
                    dto.SenderIsSaved = true;
                }
                if (m.QuotedWaMessageID.Length > 0 && quoted.TryGetValue(m.QuotedWaMessageID, out var qm))
                {
                    dto.QuotedText = qm.IsRevoked ? "This message was deleted" : Clip(Preview(qm), 160);
                    dto.QuotedFromMe = qm.FromMe;
                    if (!qm.FromMe && qm.SenderJid.Length > 0)
                        dto.QuotedSenderName = saved.TryGetValue(qm.SenderJid, out string? qn) ? qn
                            : qm.SenderName.Length > 0 ? qm.SenderName : "+" + PhoneOf(qm.SenderJid);
                }
                if (m.SentByUserID.HasValue && senders.TryGetValue(m.SentByUserID.Value, out var name)) dto.SentByName = name;
                return dto;
            }).ToList();

            return new WhatsAppMessagePage { Chat = (await ToChatDtos([chat]))[0], Items = items, HasMore = hasMore };
        }

        /// <summary>
        /// Who is in a group, for the chat header - named the way WhatsApp names them: the admin's
        /// own name, else what they call themselves, else just the number.
        /// </summary>
        public async Task<WhatsAppResult<WhatsAppGroupMembersResponse>> GetGroupMembers(int chatId)
        {
            var chat = await _db.WhatsAppChats.AsNoTracking().FirstOrDefaultAsync(c => c.WhatsAppChatID == chatId && !c.IsDeleted);
            if (chat == null || !chat.IsGroup) return WhatsAppResult<WhatsAppGroupMembersResponse>.Fail("That group no longer exists.");
            if (!_host.Snapshot.Connected) return WhatsAppResult<WhatsAppGroupMembersResponse>.Fail(NotConnected());

            var res = await _host.PostAsync("group-members", new { jid = chat.Jid });
            if (!res.Ok || res.Body == null)
                return WhatsAppResult<WhatsAppGroupMembersResponse>.Fail(res.Unreachable ? NotConnected() : res.Error);

            var raw = (res.Body["members"] as JArray)?.OfType<JObject>().ToList() ?? new List<JObject>();
            var jids = raw.Select(m => m.Value<string>("jid") ?? "").Where(j => j.Length > 0).ToList();
            var saved = await SavedNames(jids);

            // What each member last called themselves in this group.
            var recent = await _db.WhatsAppMessages.AsNoTracking()
                .Where(m => m.WhatsAppChatID == chat.WhatsAppChatID && !m.FromMe && m.SenderJid != "" && m.SenderName != "")
                .OrderByDescending(m => m.MessageAt)
                .Select(m => new { m.SenderJid, m.SenderName })
                .Take(3000)
                .ToListAsync();
            var spoken = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in recent) spoken.TryAdd(r.SenderJid, r.SenderName);

            var members = raw.Select(m =>
            {
                string jid = m.Value<string>("jid") ?? "";
                string phone = PhoneOf(jid);
                bool isSaved = saved.TryGetValue(jid, out string? own);
                string name = isSaved ? own!
                    : FirstNonEmpty(m.Value<string>("name"), spoken.GetValueOrDefault(jid),
                        _host.ContactNames.GetValueOrDefault(jid), m.Value<string>("notify"));
                if (!isSaved && name.Length > 0 && (name == phone || name == "+" + phone)) name = "";
                return new WhatsAppGroupMemberDto
                {
                    Jid = jid,
                    Phone = phone,
                    Name = Clip(name, 200),
                    IsSaved = isSaved,
                    IsAdmin = (m.Value<string>("admin") ?? "").Length > 0,
                    IsMe = m.Value<bool?>("isMe") ?? false,
                };
            })
            .Where(m => m.Jid.Length > 0)
            // As WhatsApp lists them: saved names A-Z, then the rest by number, yourself last.
            .OrderBy(m => m.IsMe).ThenBy(m => m.IsSaved ? 0 : 1)
            .ThenBy(m => m.IsSaved ? m.Name : m.Phone, StringComparer.OrdinalIgnoreCase)
            .ToList();

            // For the group info panel: who is a user of this system, and who already has a chat here.
            var memberJids = members.Where(m => m.Phone.Length > 0).Select(m => m.Jid).ToList();
            var chatIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var chunk in memberJids.Chunk(500))
                foreach (var row in await _db.WhatsAppChats.AsNoTracking().Where(c => chunk.Contains(c.Jid) && !c.IsDeleted).Select(c => new { c.Jid, c.WhatsAppChatID }).ToListAsync())
                    chatIds[row.Jid] = row.WhatsAppChatID;
            var last10 = members.Where(m => m.Phone.Length >= 10).Select(m => m.Phone[^10..]).Distinct().ToList();
            var users = new Dictionary<string, (int Id, string Person, string Firm, string Type)>();
            try
            {
                foreach (var chunk in last10.Chunk(500))
                {
                    var rows = await (from u in _db.UserMasters.AsNoTracking()
                                      where !u.IsDeleted && chunk.Contains(u.MobileNumber)
                                      join t in _db.UserTypeMasters.AsNoTracking() on u.UserTypeID equals t.UserTypeID into tj
                                      from t in tj.DefaultIfEmpty()
                                      orderby u.UserMasterID
                                      select new { u.UserMasterID, u.MobileNumber, u.PersonName, u.FirmName, Type = t != null ? t.UserType : "" })
                                     .ToListAsync();
                    foreach (var u in rows) users.TryAdd(u.MobileNumber, (u.UserMasterID, u.PersonName ?? "", u.FirmName ?? "", u.Type ?? ""));
                }
            }
            catch (Exception ex) { _logger.Write(ex); }
            foreach (var m in members)
            {
                if (chatIds.TryGetValue(m.Jid, out int id)) m.WhatsAppChatID = id;
                if (m.Phone.Length >= 10 && users.TryGetValue(m.Phone[^10..], out var u))
                {
                    m.LinkedUserID = u.Id;
                    m.LinkedUserName = u.Person;
                    m.LinkedFirmName = u.Firm;
                    m.LinkedUserType = u.Type;
                }
            }

            long created = res.Body.Value<long?>("creation") ?? 0;
            return WhatsAppResult<WhatsAppGroupMembersResponse>.Success(new WhatsAppGroupMembersResponse
            {
                WhatsAppChatID = chat.WhatsAppChatID,
                Subject = res.Body.Value<string>("subject") is { Length: > 0 } subject ? subject : chat.Name,
                Description = res.Body.Value<string>("desc") ?? "",
                CreatedAt = created > 0 ? Iso(FromUnix(created)) : "",
                AdminsOnly = res.Body.Value<bool?>("announce") ?? false,
                Members = members,
            });
        }

        private static string FirstNonEmpty(params string?[] values) =>
            values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? string.Empty;

        private static WhatsAppMessageDto ToMessageDto(WhatsAppMessage m) => new()
        {
            WhatsAppMessageID = m.WhatsAppMessageID,
            WaMessageID = m.WaMessageID,
            FromMe = m.FromMe,
            MessageType = m.MessageType,
            Body = m.IsRevoked ? "" : m.Body,
            // Downloaded, or fetched from WhatsApp the moment somebody opens it.
            HasMedia = !m.IsRevoked && (m.MediaFile.Length > 0 || m.MediaCanDownload),
            Source = m.Source,
            MediaMime = m.MediaMime,
            MediaFileName = m.MediaFileName,
            MediaSize = m.MediaSize,
            QuotedWaMessageID = m.QuotedWaMessageID,
            Status = m.Status,
            IsHistorical = m.IsHistorical,
            IsRevoked = m.IsRevoked,
            IsEdited = m.IsEdited,
            SenderName = m.SenderName.Length > 0 ? m.SenderName : PhoneOf(m.SenderJid) is { Length: > 0 } p ? "+" + p : "",
            SenderPhone = PhoneOf(m.SenderJid),
            At = Iso(m.MessageAt),
        };

        public async Task<WhatsAppResult<WhatsAppMediaResponse>> GetMedia(long messageId)
        {
            const string gone = "This file is no longer available on the server.";
            var m = await _db.WhatsAppMessages.FirstOrDefaultAsync(x => x.WhatsAppMessageID == messageId && !x.IsDeleted);
            if (m == null || m.IsRevoked || _host.DataPath.Length == 0) return WhatsAppResult<WhatsAppMediaResponse>.Fail(gone);

            if (m.MediaFile.Length == 0 && m.MediaCanDownload)
            {
                // Not downloaded when it arrived (older history): fetch it from WhatsApp now.
                if (!_host.Snapshot.Connected) return WhatsAppResult<WhatsAppMediaResponse>.Fail(NotConnected());
                string chatJid = await _db.WhatsAppChats.AsNoTracking().Where(c => c.WhatsAppChatID == m.WhatsAppChatID).Select(c => c.Jid).FirstOrDefaultAsync() ?? "";
                var res = await _host.PostAsync("download", new { jid = chatJid, id = m.WaMessageID });
                if (!res.Ok || res.Body == null)
                {
                    // 404/410: WhatsApp no longer has it - stop offering it.
                    if (res.StatusCode is 404 or 410) { m.MediaCanDownload = false; await _db.SaveChangesAsync(); }
                    return WhatsAppResult<WhatsAppMediaResponse>.Fail(res.Unreachable ? NotConnected() : res.Error);
                }
                m.MediaFile = Clip(res.Body.Value<string>("file"), 120);
                m.MediaSize = res.Body.Value<long?>("size") ?? m.MediaSize;
                if (m.MediaMime.Length == 0) m.MediaMime = Clip(res.Body.Value<string>("mime"), 100);
                if (m.MediaFileName.Length == 0) m.MediaFileName = Clip(res.Body.Value<string>("fileName"), 255);
                m.MediaCanDownload = false;
                m.UpdatedateTime = DateTime.UtcNow;
                await _db.SaveChangesAsync();
            }

            if (!MediaFileRx.IsMatch(m.MediaFile)) return WhatsAppResult<WhatsAppMediaResponse>.Fail(gone);
            string path = Path.Combine(_host.MediaPath, m.MediaFile);
            if (!File.Exists(path)) return WhatsAppResult<WhatsAppMediaResponse>.Fail(gone);
            byte[] bytes = await File.ReadAllBytesAsync(path);
            return WhatsAppResult<WhatsAppMediaResponse>.Success(new WhatsAppMediaResponse
            {
                Mime = m.MediaMime.Length > 0 ? m.MediaMime.Split(';')[0].Trim() : "application/octet-stream",
                FileName = m.MediaFileName.Length > 0 ? m.MediaFileName : m.MediaFile,
                Base64 = Convert.ToBase64String(bytes),
            });
        }

        // =================================================================== writing

        public async Task<WhatsAppResult<WhatsAppMessageDto>> Send(WhatsAppSendRequest request, KeyDataModel key)
        {
            string text = (request.Text ?? "").Trim();
            if (text.Length == 0) return WhatsAppResult<WhatsAppMessageDto>.Fail("Type a message first.");
            if (text.Length > 4096) return WhatsAppResult<WhatsAppMessageDto>.Fail("A WhatsApp message can be at most 4096 characters.");
            var chat = await _db.WhatsAppChats.FirstOrDefaultAsync(c => c.WhatsAppChatID == request.WhatsAppChatID && !c.IsDeleted);
            if (chat == null) return WhatsAppResult<WhatsAppMessageDto>.Fail("That chat no longer exists.");
            if (!_host.Snapshot.Connected) return WhatsAppResult<WhatsAppMessageDto>.Fail(NotConnected());

            string quotedId = request.QuotedWaMessageID ?? "";
            string quotedParticipant = "";
            if (chat.IsGroup && quotedId.Length > 0)
            {
                // A reply in a group must name who wrote the quoted message.
                quotedParticipant = await _db.WhatsAppMessages.AsNoTracking()
                    .Where(m => m.WhatsAppChatID == chat.WhatsAppChatID && m.WaMessageID == quotedId && !m.FromMe)
                    .Select(m => m.SenderRaw.Length > 0 ? m.SenderRaw : m.SenderJid)
                    .FirstOrDefaultAsync() ?? "";
            }
            var res = await _host.PostAsync("send", new { jid = chat.Jid, text, quotedId, quotedParticipant });
            if (!res.Ok || res.Body == null) return WhatsAppResult<WhatsAppMessageDto>.Fail(res.Unreachable ? NotConnected() : res.Error);

            var msg = await StoreOutgoing(chat, res.Body, "text", text, null, request.QuotedWaMessageID ?? "", key.UserID, "panel");
            return WhatsAppResult<WhatsAppMessageDto>.Success(ToMessageDto(msg));
        }

        public async Task<WhatsAppResult<WhatsAppMessageDto>> SendMedia(WhatsAppSendMediaRequest request, KeyDataModel key)
        {
            var chat = await _db.WhatsAppChats.FirstOrDefaultAsync(c => c.WhatsAppChatID == request.WhatsAppChatID && !c.IsDeleted);
            if (chat == null) return WhatsAppResult<WhatsAppMessageDto>.Fail("That chat no longer exists.");
            if (string.IsNullOrWhiteSpace(request.FileBase64)) return WhatsAppResult<WhatsAppMessageDto>.Fail("Choose a file to send.");
            // base64 is 4 chars per 3 bytes - check the size before decoding anything.
            if ((long)request.FileBase64.Length * 3 / 4 > WhatsAppBridgeHost.MaxMediaBytes)
                return WhatsAppResult<WhatsAppMessageDto>.Fail($"The file is larger than {WhatsAppBridgeHost.MaxMediaBytes / 1024 / 1024} MB.");
            if (!_host.Snapshot.Connected) return WhatsAppResult<WhatsAppMessageDto>.Fail(NotConnected());

            string caption = (request.Caption ?? "").Trim();
            var res = await _host.PostAsync("send-media", new
            {
                jid = chat.Jid,
                base64 = request.FileBase64,
                mime = request.Mime ?? "",
                fileName = request.FileName ?? "",
                caption,
            });
            if (!res.Ok || res.Body == null) return WhatsAppResult<WhatsAppMessageDto>.Fail(res.Unreachable ? NotConnected() : res.Error);

            var msg = await StoreOutgoing(chat, res.Body, res.Body.Value<string>("type") ?? "document", caption, res.Body["media"] as JObject, "", key.UserID, "panel");
            return WhatsAppResult<WhatsAppMessageDto>.Success(ToMessageDto(msg));
        }

        private async Task<WhatsAppMessage> StoreOutgoing(WhatsAppChat chat, JObject sent, string type, string body, JObject? media, string quotedId, int? userId, string source)
        {
            string waId = sent.Value<string>("id") ?? Guid.NewGuid().ToString("N");
            var at = FromUnix(sent.Value<long?>("timestamp") ?? 0);

            // The bridge may already have echoed this message into the journal and the supervisor
            // stored it a moment ago - then this only claims it for the sender.
            var msg = await FindMessage(chat.WhatsAppChatID, waId, CancellationToken.None);
            if (msg == null)
            {
                msg = new WhatsAppMessage
                {
                    WhatsAppChatID = chat.WhatsAppChatID,
                    WaMessageID = Clip(waId, 100),
                    RemoteJid = chat.Jid,
                    FromMe = true,
                    MessageType = Clip(type, 20),
                    Body = body,
                    QuotedWaMessageID = Clip(quotedId, 100),
                    Status = "sent",
                    MessageAt = at,
                    DateTime = DateTime.UtcNow,
                    UpdatedateTime = DateTime.UtcNow,
                    IsDeleted = false,
                };
                _db.WhatsAppMessages.Add(msg);
            }
            msg.SentByUserID = userId;
            msg.Source = source;
            if (media != null && msg.MediaFile.Length == 0)
            {
                msg.MediaFile = Clip(media.Value<string>("file"), 120);
                msg.MediaMime = Clip(media.Value<string>("mime"), 100);
                msg.MediaFileName = Clip(media.Value<string>("fileName"), 255);
                msg.MediaSize = media.Value<long?>("size") ?? 0;
                msg.MediaCanDownload = false;
            }

            chat.LastMessageAt = at;
            chat.LastMessageText = Preview(msg);
            chat.LastFromMe = true;
            chat.LastStatus = msg.Status;
            if (source != "system")
            {
                // Typed by a person: the chat has been read and answered. An automatic notification
                // leaves the chat as it was (archived stays archived, as on the phone).
                chat.UnreadCount = 0;
                chat.IsArchived = false;
            }
            chat.UpdatedateTime = DateTime.UtcNow;

            try { await _db.SaveChangesAsync(); }
            catch (DbUpdateException)
            {
                // Lost the race with the supervisor storing the echo: keep its row, add the sender.
                _db.ChangeTracker.Clear();
                var stored = await _db.WhatsAppMessages.FirstAsync(m => m.WhatsAppChatID == chat.WhatsAppChatID && m.WaMessageID == waId);
                stored.SentByUserID = userId;
                stored.Source = source;
                await _db.SaveChangesAsync();
                return stored;
            }
            _host.NotifyChanged();
            return msg;
        }

        // =================================================================== sync

        public async Task<WhatsAppResult<string>> SyncNow()
        {
            if (!_host.Snapshot.Connected) return WhatsAppResult<string>.Fail(NotConnected());
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var res = await _host.PostAsync("sync", null, cts.Token);
            if (!res.Ok || res.Body == null) return WhatsAppResult<string>.Fail(res.Unreachable ? NotConnected() : res.Error);
            int groups = res.Body.Value<int?>("groups") ?? 0;
            bool contacts = res.Body.Value<bool?>("contacts") ?? false;
            string msg = contacts
                ? $"Sync started: {groups} groups and the phone's contacts are being refreshed. Names update in a few seconds."
                : $"{groups} groups refreshed. The phone's contacts could not be re-read right now - try again in a minute.";
            return WhatsAppResult<string>.Success("OK", msg);
        }

        /// <summary>Ask the phone for messages older than the oldest one stored for this chat.</summary>
        public async Task<WhatsAppResult<string>> FetchOlderFromPhone(int chatId)
        {
            var chat = await _db.WhatsAppChats.AsNoTracking().FirstOrDefaultAsync(c => c.WhatsAppChatID == chatId && !c.IsDeleted);
            if (chat == null) return WhatsAppResult<string>.Fail("That chat no longer exists.");
            if (!_host.Snapshot.Connected) return WhatsAppResult<string>.Fail(NotConnected());
            var oldest = await _db.WhatsAppMessages.AsNoTracking()
                .Where(m => m.WhatsAppChatID == chatId && !m.IsDeleted)
                .OrderBy(m => m.MessageAt).ThenBy(m => m.WhatsAppMessageID)
                .Select(m => new { m.WaMessageID, m.RemoteJid, m.FromMe, m.MessageAt })
                .FirstOrDefaultAsync();
            if (oldest == null) return WhatsAppResult<string>.Fail("There is no message here yet to load older ones from. Older messages are on the phone.");

            var res = await _host.PostAsync("history", new
            {
                jid = oldest.RemoteJid.Length > 0 ? oldest.RemoteJid : chat.Jid,
                id = oldest.WaMessageID,
                fromMe = oldest.FromMe,
                timestamp = new DateTimeOffset(DateTime.SpecifyKind(oldest.MessageAt, DateTimeKind.Utc)).ToUnixTimeSeconds(),
                count = 50,
            });
            if (!res.Ok) return WhatsAppResult<string>.Fail(res.Unreachable ? NotConnected() : res.Error);
            return WhatsAppResult<string>.Success("OK", "Asked the phone for older messages. They appear in a few seconds if the phone is online.");
        }

        // =================================================================== contacts

        /// <summary>
        /// People to start a chat with: the phone's saved contacts and the system's own users,
        /// searched by name, firm or number.
        /// </summary>
        public async Task<List<WhatsAppContactDto>> GetContacts(string? search)
        {
            string q = (search ?? "").Trim();
            string digits = new(q.Where(char.IsDigit).ToArray());
            var list = new List<WhatsAppContactDto>();

            foreach (var kv in _host.ContactNames)
            {
                if (!kv.Key.EndsWith("@s.whatsapp.net", StringComparison.OrdinalIgnoreCase)) continue;
                bool saved = _host.SavedContacts.ContainsKey(kv.Key);
                if (q.Length == 0 && !saved) continue;
                string phone = PhoneOf(kv.Key);
                if (q.Length > 0
                    && !kv.Value.Contains(q, StringComparison.OrdinalIgnoreCase)
                    && !(digits.Length >= 3 && phone.Contains(digits))) continue;
                list.Add(new WhatsAppContactDto { Jid = kv.Key, Phone = phone, Name = kv.Value, IsSaved = saved, Source = "contact" });
            }
            list = list.OrderBy(c => c.IsSaved ? 0 : 1).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Take(q.Length == 0 ? 200 : 60).ToList();

            if (q.Length >= 2)
            {
                string cc = _host.DefaultCountryCode;
                var users = await (from u in _db.UserMasters.AsNoTracking()
                                   where !u.IsDeleted && u.MobileNumber != null && u.MobileNumber != ""
                                         && (u.PersonName.Contains(q) || u.FirmName.Contains(q) || (digits.Length >= 3 && u.MobileNumber.Contains(digits)))
                                   join t in _db.UserTypeMasters.AsNoTracking() on u.UserTypeID equals t.UserTypeID into tj
                                   from t in tj.DefaultIfEmpty()
                                   orderby u.PersonName
                                   select new { u.UserMasterID, u.PersonName, u.FirmName, u.MobileNumber, u.WhatsAppNumber, Type = t != null ? t.UserType : "" })
                                  .Take(30).ToListAsync();
                foreach (var u in users)
                {
                    string number = new(((u.WhatsAppNumber ?? "").Length >= 10 ? u.WhatsAppNumber! : u.MobileNumber ?? "").Where(char.IsDigit).ToArray());
                    string phone = NormalizeNumber(number, cc);
                    if (phone.Length == 0) continue;
                    list.Insert(0, new WhatsAppContactDto
                    {
                        Jid = phone + "@s.whatsapp.net",
                        Phone = phone,
                        Name = (u.PersonName ?? "").Trim(),
                        FirmName = (u.FirmName ?? "").Trim(),
                        UserType = u.Type ?? "",
                        UserID = u.UserMasterID,
                        IsSaved = true,
                        Source = "user",
                    });
                }
            }

            // Which of them already have a chat here, so the picker opens it instead of a new one.
            var jids = list.Select(c => c.Jid).Distinct().ToList();
            var existing = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var chunk in jids.Chunk(500))
            {
                foreach (var row in await _db.WhatsAppChats.AsNoTracking().Where(c => chunk.Contains(c.Jid) && !c.IsDeleted).Select(c => new { c.Jid, c.WhatsAppChatID }).ToListAsync())
                    existing[row.Jid] = row.WhatsAppChatID;
            }
            foreach (var c in list) c.WhatsAppChatID = existing.TryGetValue(c.Jid, out int id) ? id : null;
            return list;
        }

        // =================================================================== automatic (system) messages


        public async Task<WhatsAppSettingsDto> GetSettings()
        {
            var s = await WhatsAppSystemSettings.LoadAsync(_db);
            bool hasGateway = await _db.SmsMasters.AsNoTracking().AnyAsync(x => x.IsActive && !x.IsDeleted && x.WhatsAppURL != null && x.WhatsAppURL != "");
            return new WhatsAppSettingsDto
            {
                SendVia = s.UseLinked ? "linked" : "gateway",
                FallbackToGateway = s.FallbackToGateway,
                GapSeconds = s.GapSeconds,
                HasGateway = hasGateway,
                LinkedConnected = _host.Snapshot.Connected,
                LinkedPhone = _host.Snapshot.Phone,
            };
        }

        public async Task<WhatsAppResult<WhatsAppSettingsDto>> SaveSettings(WhatsAppSettingsRequest request)
        {
            string via = (request.SendVia ?? "").Trim().ToLowerInvariant();
            if (via != "linked" && via != "gateway") return WhatsAppResult<WhatsAppSettingsDto>.Fail("Choose where automatic WhatsApp messages go from.");
            int gap = Math.Clamp(request.GapSeconds, 0, 60);
            await Upsert(WhatsAppSystemSettings.KeySendVia, via == "linked" ? "Linked" : "Gateway");
            await Upsert(WhatsAppSystemSettings.KeyFallback, request.FallbackToGateway ? "Yes" : "No");
            await Upsert(WhatsAppSystemSettings.KeyGap, gap.ToString());
            await _db.SaveChangesAsync();
            return WhatsAppResult<WhatsAppSettingsDto>.Success(await GetSettings(), "WhatsApp settings saved.");

            async Task Upsert(string key, string value)
            {
                var row = await _db.SettingMasters.FirstOrDefaultAsync(x => x.Key == key && !x.IsDeleted);
                if (row == null)
                {
                    _db.SettingMasters.Add(new Entities.SettingMaster
                    {
                        Key = key, Value = value, IsOn = true, Description = string.Empty,
                        DateTime = DateTime.Now, UpdatedateTime = DateTime.Now,
                    });
                }
                else if (row.Value != value)
                {
                    row.Value = value;
                    row.UpdatedateTime = DateTime.Now;
                }
            }
        }

        /// <summary>
        /// Send an automatic message (OTP, receipt, alert) from the linked number. Messages are sent
        /// one at a time with a gap between them, so WhatsApp never sees a burst from this number.
        /// </summary>
        public async Task<WhatsAppResult<string>> SendSystemText(string number, string text, CancellationToken ct = default)
        {
            string body = (text ?? "").Trim();
            if (body.Length == 0) return WhatsAppResult<string>.Fail("The message is empty.");
            if (body.Length > 4096) body = body[..4096];
            if (!_host.CanRun) return WhatsAppResult<string>.Fail(_host.SetupProblem);
            if (!_host.Snapshot.Connected) return WhatsAppResult<string>.Fail(NotConnected());

            string phone = NormalizeNumber(new string((number ?? "").Where(char.IsDigit).ToArray()), _host.DefaultCountryCode);
            if (phone.Length == 0) return WhatsAppResult<string>.Fail($"'{number}' is not a valid mobile number.");

            string? jid = await _host.LookupWhatsAppJid(phone, async () =>
            {
                var chk = await _host.PostAsync("check", new { phone }, ct);
                if (!chk.Ok || chk.Body == null) return (false, "", chk.Unreachable ? NotConnected() : chk.Error);
                bool exists = chk.Body.Value<bool?>("exists") ?? false;
                return (exists, chk.Body.Value<string>("jid") ?? phone + "@s.whatsapp.net", "");
            });
            if (jid == null) return WhatsAppResult<string>.Fail($"+{phone} is not on WhatsApp.");

            var settings = await WhatsAppSystemSettings.LoadAsync(_db);
            WhatsAppHostBridgeResult? sent = null;
            await _host.RunSpaced(TimeSpan.FromSeconds(settings.GapSeconds), async () =>
            {
                var r = await _host.PostAsync("send", new { jid, text = body }, ct);
                sent = new WhatsAppHostBridgeResult(r.Ok, r.Body, r.Unreachable ? NotConnected() : r.Error);
            }, ct);
            if (sent == null || !sent.Ok || sent.Body == null) return WhatsAppResult<string>.Fail(sent?.Error ?? "WhatsApp did not answer.");

            try
            {
                var chat = await GetOrCreateChat(jid, "", new Dictionary<string, WhatsAppChat>(StringComparer.OrdinalIgnoreCase), ct);
                await StoreOutgoing(chat, sent.Body, "text", body, null, "", null, "system");
            }
            catch (Exception ex)
            {
                // Sent all the same; the bridge's own echo stores it a moment later.
                _logger.Write(ex);
            }
            return WhatsAppResult<string>.Success(sent.Body.Value<string>("id") ?? "", $"Sent to +{phone} from the linked WhatsApp.");
        }

        private sealed record WhatsAppHostBridgeResult(bool Ok, JObject? Body, string Error);

        /// <summary>
        /// A mobile number in WhatsApp's form: country code + number, digits only. A 10-digit
        /// number gets the installation's country code. Blank when it cannot be a mobile number.
        /// </summary>
        private static string NormalizeNumber(string digits, string countryCode)
        {
            string d = digits;
            if (d.StartsWith("00")) d = d[2..];
            if (d.Length == 11 && d.StartsWith('0')) d = d[1..];
            if (d.Length == 10 && countryCode.Length > 0) d = countryCode + d;
            return d.Length is >= 11 and <= 15 ? d : string.Empty;
        }

        public async Task<WhatsAppResult<WhatsAppChatDto>> StartChat(WhatsAppStartChatRequest request)
        {
            string digits = NormalizeNumber(new string((request.Phone ?? "").Where(char.IsDigit).ToArray()), _host.DefaultCountryCode);
            if (digits.Length == 0) return WhatsAppResult<WhatsAppChatDto>.Fail("Enter a valid mobile number.");

            string jid = digits + "@s.whatsapp.net";
            var existing = await _db.WhatsAppChats.FirstOrDefaultAsync(c => c.Jid == jid);
            if (existing == null)
            {
                if (!_host.Snapshot.Connected) return WhatsAppResult<WhatsAppChatDto>.Fail(NotConnected());
                var res = await _host.PostAsync("check", new { phone = digits });
                if (!res.Ok || res.Body == null) return WhatsAppResult<WhatsAppChatDto>.Fail(res.Unreachable ? NotConnected() : res.Error);
                if (!(res.Body.Value<bool?>("exists") ?? false)) return WhatsAppResult<WhatsAppChatDto>.Fail($"+{digits} is not on WhatsApp.");
                jid = res.Body.Value<string>("jid") is { Length: > 0 } j ? j : jid;
                existing = await GetOrCreateChat(jid, "", new Dictionary<string, WhatsAppChat>(), CancellationToken.None);
            }
            if (existing.IsDeleted || existing.IsArchived)
            {
                existing.IsDeleted = false;
                existing.IsArchived = false;
            }
            existing.LastMessageAt ??= DateTime.UtcNow;
            await _db.SaveChangesAsync();
            return WhatsAppResult<WhatsAppChatDto>.Success((await ToChatDtos([existing]))[0]);
        }

        public async Task<string> MarkRead(int chatId)
        {
            var chat = await _db.WhatsAppChats.FirstOrDefaultAsync(c => c.WhatsAppChatID == chatId && !c.IsDeleted);
            if (chat == null) return "That chat no longer exists.";
            bool hadUnread = chat.UnreadCount > 0;
            chat.UnreadCount = 0;
            chat.UpdatedateTime = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            if (hadUnread) _host.NotifyChanged();

            // Blue ticks for the customer, like opening the chat on WhatsApp Web. Best effort only:
            // the panel's own unread state must not depend on the phone being reachable.
            if (hadUnread && _host.Snapshot.Connected)
            {
                try
                {
                    DateTime since = await _db.WhatsAppMessages.AsNoTracking()
                        .Where(m => m.WhatsAppChatID == chatId && m.FromMe)
                        .MaxAsync(m => (DateTime?)m.MessageAt) ?? DateTime.MinValue;
                    var keys = await _db.WhatsAppMessages.AsNoTracking()
                        .Where(m => m.WhatsAppChatID == chatId && !m.FromMe && !m.IsHistorical && m.MessageAt >= since)
                        .OrderByDescending(m => m.MessageAt).Take(50)
                        .Select(m => new { id = m.WaMessageID, remoteJid = m.RemoteJid, participant = m.SenderRaw.Length > 0 ? m.SenderRaw : m.SenderJid })
                        .ToListAsync();
                    if (keys.Count > 0)
                    {
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        await _host.PostAsync("read", new { keys }, cts.Token);
                    }
                }
                catch (Exception ex) { _logger.Write(ex); }
            }
            return "OK";
        }

        public async Task<string> UpdateChat(WhatsAppUpdateChatRequest request)
        {
            var chat = await _db.WhatsAppChats.FirstOrDefaultAsync(c => c.WhatsAppChatID == request.WhatsAppChatID && !c.IsDeleted);
            if (chat == null) return "That chat no longer exists.";
            if (request.IsArchived.HasValue) chat.IsArchived = request.IsArchived.Value;
            if (request.IsPinned.HasValue) chat.IsPinned = request.IsPinned.Value;
            if (request.Name != null) chat.Name = Clip(request.Name.Trim(), 200);
            chat.UpdatedateTime = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            _host.NotifyChanged();
            return "OK";
        }

        // =================================================================== helpers

        private string NotConnected()
        {
            var s = _host.Snapshot;
            return s.State switch
            {
                "qr" or "stopped" or "logged_out" => "WhatsApp is not linked. Open WhatsApp settings in the panel and scan the QR code.",
                "reconnecting" or "connecting" or "starting" or "engine_starting" => "WhatsApp is reconnecting. Try again in a few seconds.",
                _ => s.LastError.Length > 0 ? s.LastError : "WhatsApp is not connected.",
            };
        }

        private static bool IsGroupJid(string jid) => jid.EndsWith("@g.us", StringComparison.OrdinalIgnoreCase);

        /// <summary>The chat-list line: in a group it says who wrote it, as WhatsApp does.</summary>
        private static string GroupPreview(WhatsAppMessage m)
        {
            string text = Preview(m);
            if (m.FromMe || m.IsRevoked || m.SenderJid.Length == 0) return text;
            string who = m.SenderName.Length > 0 ? m.SenderName : "+" + PhoneOf(m.SenderJid);
            return Clip($"{who}: {text}", 300);
        }

        private async Task ApplyGroupName(JObject d, Dictionary<string, WhatsAppChat> chats, CancellationToken ct)
        {
            string jid = d.Value<string>("jid") ?? "";
            string name = Clip(d.Value<string>("name"), 200);
            if (!IsGroupJid(jid) || name.Length == 0) return;
            // Held for a chat that does not exist yet (the group list arrives at link time).
            RememberName(jid, name, saved: true);
            var chat = chats.TryGetValue(jid, out var c) ? c : await _db.WhatsAppChats.FirstOrDefaultAsync(x => x.Jid == jid, ct);
            if (chat != null && chat.Name != name)
            {
                // A renamed group is renamed here too; the subject is the group's, not the admin's.
                chat.Name = name;
                chat.IsGroup = true;
                chat.UpdatedateTime = DateTime.UtcNow;
            }
        }

        /// <summary>
        /// A chat as the phone lists it: every chat and group shows up in the panel even before it
        /// has a message here, and archive / pin follow the phone.
        /// </summary>
        private async Task ApplyChat(JObject d, Dictionary<string, WhatsAppChat> chats, CancellationToken ct)
        {
            string jid = Clip(d.Value<string>("jid"), 100);
            bool group = IsGroupJid(jid);
            if (jid.Length == 0 || !(group || jid.EndsWith("@s.whatsapp.net", StringComparison.OrdinalIgnoreCase))) return;
            bool historical = d.Value<bool?>("historical") ?? false;
            string name = Clip(d.Value<string>("name"), 200);

            var existing = chats.TryGetValue(jid, out var cached) ? cached : await _db.WhatsAppChats.FirstOrDefaultAsync(x => x.Jid == jid, ct);
            // Deleted on the phone: only a new message brings it back, not a re-listing.
            if (existing is { IsDeleted: true }) return;
            var chat = existing ?? await GetOrCreateChat(jid, group ? name : "", chats, ct);
            chats[jid] = chat;
            bool created = existing == null;

            if (group)
            {
                chat.IsGroup = true;
                if (name.Length > 0 && chat.Name != name) chat.Name = name;
            }
            if (d["archived"]?.Type == JTokenType.Boolean) chat.IsArchived = d.Value<bool>("archived");
            if (d["pinned"]?.Type == JTokenType.Boolean) chat.IsPinned = d.Value<bool>("pinned");
            // Unread as the phone has it - only when the chat first appears, so a re-sync never
            // brings back a badge the admin already cleared here.
            if (created && historical && (d.Value<int?>("unread") ?? 0) > 0) chat.UnreadCount = Math.Min(d.Value<int>("unread"), 9999);
            long ts = d.Value<long?>("timestamp") ?? 0;
            if (ts > 0 && chat.LastMessageAt == null) chat.LastMessageAt = FromUnix(ts);
            chat.UpdatedateTime = DateTime.UtcNow;
            _host.NotifyChanged();
        }

        private async Task ApplyChatDelete(JObject d, Dictionary<string, WhatsAppChat> chats, CancellationToken ct)
        {
            string jid = d.Value<string>("jid") ?? "";
            var chat = chats.TryGetValue(jid, out var c) ? c : await _db.WhatsAppChats.FirstOrDefaultAsync(x => x.Jid == jid, ct);
            if (chat == null || chat.IsDeleted) return;
            chat.IsDeleted = true;
            chat.UnreadCount = 0;
            chat.UpdatedateTime = DateTime.UtcNow;
            chats.Remove(jid);
            _host.NotifyChanged();
        }

        private static string PhoneOf(string jid) =>
            jid.EndsWith("@s.whatsapp.net", StringComparison.OrdinalIgnoreCase) ? jid.Split('@')[0].Split(':')[0] : string.Empty;

        private static DateTime FromUnix(long seconds) =>
            seconds > 0 ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime : DateTime.UtcNow;

        private static string Iso(DateTime? utc) =>
            utc.HasValue ? DateTime.SpecifyKind(utc.Value, DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ssZ") : string.Empty;

        private static string Clip(string? value, int max)
        {
            string v = value ?? string.Empty;
            return v.Length <= max ? v : v[..max];
        }

        private static string Preview(WhatsAppMessage m)
        {
            if (m.IsRevoked) return "This message was deleted";
            string body = (m.Body ?? "").Replace('\n', ' ').Trim();
            string label = m.MessageType switch
            {
                "image" => "📷 Photo",
                "video" => "🎥 Video",
                "audio" => "🎤 Voice message",
                "document" => "📄 " + (m.MediaFileName.Length > 0 ? m.MediaFileName : "Document"),
                "sticker" => "Sticker",
                "location" => "📍 Location",
                "contact" => "👤 Contact",
                _ => "",
            };
            string text = label.Length == 0 ? body : (body.Length > 0 && m.MessageType != "location" && m.MessageType != "contact" ? $"{label}: {body}" : label);
            return Clip(text, 300);
        }
    }
}
