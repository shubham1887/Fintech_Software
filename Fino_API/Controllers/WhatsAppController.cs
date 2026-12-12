using FintechApp.Authorization;
using FintechApp.Helpers;
using FintechApp.Interfaces.Services;
using FintechApp.Requests;
using FintechApp.Requests.WhatsApp;
using FintechApp.Responses;
using FintechApp.Services.WhatsApp;
using FintechApp.StaticModels;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json;

namespace FintechApp.Controllers
{
    /// <summary>
    /// The admin WhatsApp inbox: link status / QR, chats, messages, sending.
    ///
    /// Admin ONLY - not Support, not anyone else (owner's instruction, 2 Dec 2026). Enforced twice:
    /// ApiAccessPolicy pins "whatsapp" to AdminOnly, and the role check below says it again so a
    /// future policy edit cannot widen it by accident.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [JwtAuthorization]
    public class WhatsAppController : ControllerBase
    {
        private readonly IWhatsAppInboxService _inbox;
        private readonly WhatsAppBridgeHost _host;
        private readonly EncryptDecrypt _encryptDecrypt;
        private readonly Logger _logger = new();

        public WhatsAppController(IWhatsAppInboxService inbox, WhatsAppBridgeHost host, IConfiguration configuration)
        {
            _inbox = inbox;
            _host = host;
            _encryptDecrypt = new EncryptDecrypt(
                configuration["Encryption:Key"] ?? string.Empty,
                configuration["Encryption:IV"] ?? string.Empty);
        }

        private static bool CanUse(KeyDataModel k) => k.UserTypeID == UserTypeCode.Admin;

        private KeyDataModel? ReadKey(APIRequest apiRequest)
        {
            try { return JsonConvert.DeserializeObject<KeyDataModel>(_encryptDecrypt.Decrypt(apiRequest.KeyData)); }
            catch (Exception ex) { _logger.Write(ex); return null; }
        }

        private T? ReadBody<T>(APIRequest apiRequest) where T : class, new()
        {
            if (string.IsNullOrWhiteSpace(apiRequest.Request)) return new T();
            try { return JsonConvert.DeserializeObject<T>(_encryptDecrypt.Decrypt(apiRequest.Request)) ?? new T(); }
            catch (Exception ex) { _logger.Write(ex); return null; }
        }

        /// <summary>Common front door: decrypt, validate the session, check the role, run, encrypt.</summary>
        private async Task<APIResponse> Run<TReq>(APIRequest apiRequest, Func<TReq, KeyDataModel, Task<APIResponse>> action)
            where TReq : class, new()
        {
            var key = ReadKey(apiRequest);
            var request = ReadBody<TReq>(apiRequest);
            if (key == null || request == null) return ResponseProcess.GetFailResponse(Messages.Common.Message.InvalidRequest);

            string fail = key.IsValidModalState();
            if (!fail.EqualsIgnoreCase(StatusType.Ok)) return ResponseProcess.GetFailResponse(fail);
            if (!CanUse(key)) return ResponseProcess.GetFailResponse("WhatsApp is available to the admin only.");

            try { return await action(request, key); }
            catch (Exception ex)
            {
                _logger.Write(ex);
                return ResponseProcess.GetErrorResponse(Messages.Common.Message.ExceptionOccured);
            }
        }

        private APIResponse Ok(object data, string message = "") =>
            message.Length > 0
                ? ResponseProcess.GetSuccessResponse(_encryptDecrypt.Encrypt(JsonConvert.SerializeObject(data)), message)
                : ResponseProcess.GetSuccessResponse(_encryptDecrypt.Encrypt(JsonConvert.SerializeObject(data)));

        // ------------------------------------------------------------------ link

        /// <summary>The badge poll: connection state + unread counts. Never waits on WhatsApp.</summary>
        /// <summary>
        /// The badge's read. With WaitVersion it is a long-poll: it holds the call until the inbox
        /// changes (or ~25 s), so the panel hears a new message the moment it is stored.
        /// </summary>
        [HttpPost("Summary")]
        public Task<APIResponse> Summary([FromForm] APIRequest apiRequest) =>
            Run<WhatsAppSummaryRequest>(apiRequest, async (r, _) =>
            {
                if (r.WaitVersion >= 0) await _host.WaitForChange(r.WaitVersion, TimeSpan.FromSeconds(25), HttpContext.RequestAborted);
                return Ok(await _inbox.GetSummary());
            });

        [HttpPost("Status")]
        public Task<APIResponse> Status([FromForm] APIRequest apiRequest) =>
            Run<WhatsAppStatusRequest>(apiRequest, async (r, _) => Ok(await _inbox.GetStatus(r.Fresh)));

        /// <summary>Start linking: the engine produces a QR code, which <see cref="Status"/> then returns.</summary>
        [HttpPost("Connect")]
        public Task<APIResponse> Connect([FromForm] APIRequest apiRequest) =>
            Run<object>(apiRequest, async (_, k) =>
            {
                if (k.UserTypeID != UserTypeCode.Admin) return ResponseProcess.GetFailResponse("Only the admin can link a WhatsApp number.");
                var r = await _inbox.Connect();
                return r.Ok ? Ok(r.Data!) : ResponseProcess.GetFailResponse(r.Message);
            });

        [HttpPost("Logout")]
        public Task<APIResponse> Logout([FromForm] APIRequest apiRequest) =>
            Run<object>(apiRequest, async (_, k) =>
            {
                if (k.UserTypeID != UserTypeCode.Admin) return ResponseProcess.GetFailResponse("Only the admin can unlink the WhatsApp number.");
                var r = await _inbox.Logout();
                return r.Ok ? Ok(r.Data!, r.Message) : ResponseProcess.GetFailResponse(r.Message);
            });

        // ------------------------------------------------------------------ inbox

        [HttpPost("Chats")]
        public Task<APIResponse> Chats([FromForm] APIRequest apiRequest) =>
            Run<WhatsAppChatListRequest>(apiRequest, async (r, _) => Ok(await _inbox.GetChats(r)));

        [HttpPost("Messages")]
        public Task<APIResponse> MessageList([FromForm] APIRequest apiRequest) =>
            Run<WhatsAppMessageListRequest>(apiRequest, async (r, _) =>
            {
                var page = await _inbox.GetMessages(r);
                return page == null ? ResponseProcess.GetFailResponse("That chat no longer exists.") : Ok(page);
            });

        /// <summary>A group's members, for the chat header.</summary>
        [HttpPost("GroupMembers")]
        public Task<APIResponse> GroupMembers([FromForm] APIRequest apiRequest) =>
            Run<WhatsAppChatRequest>(apiRequest, async (r, _) =>
            {
                var res = await _inbox.GetGroupMembers(r.WhatsAppChatID);
                return res.Ok ? Ok(res.Data!) : ResponseProcess.GetFailResponse(res.Message);
            });

        [HttpPost("Send")]
        public Task<APIResponse> Send([FromForm] APIRequest apiRequest) =>
            Run<WhatsAppSendRequest>(apiRequest, async (r, k) =>
            {
                var res = await _inbox.Send(r, k);
                return res.Ok ? Ok(res.Data!) : ResponseProcess.GetFailResponse(res.Message);
            });

        /// <summary>
        /// An attachment arrives base64 inside the encrypted envelope, which is far above the
        /// framework's 4 MB form-field default - hence the raised limits on this one action only.
        /// </summary>
        [HttpPost("SendMedia")]
        [RequestSizeLimit(40_000_000)]
        [RequestFormLimits(ValueLengthLimit = 40_000_000, MultipartBodyLengthLimit = 40_000_000)]
        public Task<APIResponse> SendMedia([FromForm] APIRequest apiRequest) =>
            Run<WhatsAppSendMediaRequest>(apiRequest, async (r, k) =>
            {
                var res = await _inbox.SendMedia(r, k);
                return res.Ok ? Ok(res.Data!) : ResponseProcess.GetFailResponse(res.Message);
            });

        [HttpPost("StartChat")]
        public Task<APIResponse> StartChat([FromForm] APIRequest apiRequest) =>
            Run<WhatsAppStartChatRequest>(apiRequest, async (r, _) =>
            {
                var res = await _inbox.StartChat(r);
                return res.Ok ? Ok(res.Data!) : ResponseProcess.GetFailResponse(res.Message);
            });

        [HttpPost("MarkRead")]
        public Task<APIResponse> MarkRead([FromForm] APIRequest apiRequest) =>
            Run<WhatsAppChatRequest>(apiRequest, async (r, _) =>
            {
                string res = await _inbox.MarkRead(r.WhatsAppChatID);
                return res == "OK" ? ResponseProcess.GetSuccessResponse("Marked as read.") : ResponseProcess.GetFailResponse(res);
            });

        [HttpPost("UpdateChat")]
        public Task<APIResponse> UpdateChat([FromForm] APIRequest apiRequest) =>
            Run<WhatsAppUpdateChatRequest>(apiRequest, async (r, _) =>
            {
                string res = await _inbox.UpdateChat(r);
                return res == "OK" ? ResponseProcess.GetSuccessResponse("Saved.") : ResponseProcess.GetFailResponse(res);
            });

        [HttpPost("Media")]
        public Task<APIResponse> Media([FromForm] APIRequest apiRequest) =>
            Run<WhatsAppMediaRequest>(apiRequest, async (r, _) =>
            {
                var media = await _inbox.GetMedia(r.WhatsAppMessageID);
                return media.Ok ? Ok(media.Data!) : ResponseProcess.GetFailResponse(media.Message);
            });

        // ------------------------------------------------------------------ sync

        /// <summary>"Sync now": every group, and the phone's contact names, read again.</summary>
        [HttpPost("Sync")]
        public Task<APIResponse> Sync([FromForm] APIRequest apiRequest) =>
            Run<object>(apiRequest, async (_, _) =>
            {
                var res = await _inbox.SyncNow();
                return res.Ok ? ResponseProcess.GetSuccessResponse(res.Message) : ResponseProcess.GetFailResponse(res.Message);
            });

        /// <summary>Older messages of one chat, asked for from the phone.</summary>
        [HttpPost("FetchOlder")]
        public Task<APIResponse> FetchOlder([FromForm] APIRequest apiRequest) =>
            Run<WhatsAppChatRequest>(apiRequest, async (r, _) =>
            {
                var res = await _inbox.FetchOlderFromPhone(r.WhatsAppChatID);
                return res.Ok ? ResponseProcess.GetSuccessResponse(res.Message) : ResponseProcess.GetFailResponse(res.Message);
            });

        /// <summary>The new-chat picker: phone contacts and system users, by name, firm or number.</summary>
        [HttpPost("Contacts")]
        public Task<APIResponse> Contacts([FromForm] APIRequest apiRequest) =>
            Run<WhatsAppContactsRequest>(apiRequest, async (r, _) => Ok(new { Items = await _inbox.GetContacts(r.Search) }));

        // ------------------------------------------------------------------ automatic messages

        [HttpPost("Settings")]
        public Task<APIResponse> Settings([FromForm] APIRequest apiRequest) =>
            Run<object>(apiRequest, async (_, _) => Ok(await _inbox.GetSettings()));

        [HttpPost("SaveSettings")]
        public Task<APIResponse> SaveSettings([FromForm] APIRequest apiRequest) =>
            Run<WhatsAppSettingsRequest>(apiRequest, async (r, _) =>
            {
                var res = await _inbox.SaveSettings(r);
                return res.Ok ? Ok(res.Data!, res.Message) : ResponseProcess.GetFailResponse(res.Message);
            });

        /// <summary>A test of the automatic path: the message goes exactly as an OTP or receipt would.</summary>
        [HttpPost("SendTest")]
        public Task<APIResponse> SendTest([FromForm] APIRequest apiRequest) =>
            Run<WhatsAppSendTestRequest>(apiRequest, async (r, _) =>
            {
                string text = string.IsNullOrWhiteSpace(r.Text) ? "Test message from the system. Automatic WhatsApp messages will come from this number." : r.Text;
                var res = await _inbox.SendSystemText(r.Phone, text, HttpContext.RequestAborted);
                return res.Ok ? ResponseProcess.GetSuccessResponse(res.Message) : ResponseProcess.GetFailResponse(res.Message);
            });
    }
}
