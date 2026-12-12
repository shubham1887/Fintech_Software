using FintechApp.Requests;
using FintechApp.Requests.WhatsApp;
using FintechApp.Responses.WhatsApp;
using Newtonsoft.Json.Linq;

namespace FintechApp.Interfaces.Services
{
    /// <summary>The admin WhatsApp inbox. See Services/WhatsApp for how the account stays linked.</summary>
    public interface IWhatsAppInboxService
    {
        /// <summary>Store a batch of events pulled from the bridge journal. Throws when they could not be saved (they are then retried).</summary>
        Task ApplyBridgeEvents(JArray events, CancellationToken ct);

        Task<WhatsAppSummaryResponse> GetSummary();
        Task<WhatsAppStatusResponse> GetStatus(bool fresh);
        Task<WhatsAppResult<WhatsAppStatusResponse>> Connect();
        Task<WhatsAppResult<WhatsAppStatusResponse>> Logout();

        Task<WhatsAppChatPage> GetChats(WhatsAppChatListRequest request);
        Task<WhatsAppMessagePage?> GetMessages(WhatsAppMessageListRequest request);
        Task<WhatsAppResult<WhatsAppGroupMembersResponse>> GetGroupMembers(int chatId);
        Task<WhatsAppResult<WhatsAppMessageDto>> Send(WhatsAppSendRequest request, KeyDataModel key);
        Task<WhatsAppResult<WhatsAppMessageDto>> SendMedia(WhatsAppSendMediaRequest request, KeyDataModel key);
        Task<WhatsAppResult<WhatsAppChatDto>> StartChat(WhatsAppStartChatRequest request);
        Task<string> MarkRead(int chatId);
        Task<string> UpdateChat(WhatsAppUpdateChatRequest request);
        /// <summary>An attachment's bytes; one not downloaded when it arrived is fetched from WhatsApp first.</summary>
        Task<WhatsAppResult<WhatsAppMediaResponse>> GetMedia(long messageId);

        /// <summary>List every group again and re-read the phone's contacts and chat states.</summary>
        Task<WhatsAppResult<string>> SyncNow();
        /// <summary>Ask the phone for messages older than the oldest stored for this chat.</summary>
        Task<WhatsAppResult<string>> FetchOlderFromPhone(int chatId);
        Task<List<WhatsAppContactDto>> GetContacts(string? search);

        Task<WhatsAppSettingsDto> GetSettings();
        Task<WhatsAppResult<WhatsAppSettingsDto>> SaveSettings(WhatsAppSettingsRequest request);
        /// <summary>An automatic message (OTP, receipt, alert) from the linked number, spaced out. Data = WhatsApp message id.</summary>
        Task<WhatsAppResult<string>> SendSystemText(string number, string text, CancellationToken ct = default);

        /// <summary>Delete every chat, message and media file (the number was unlinked). Returns rows removed.</summary>
        Task<int> PurgeAll(CancellationToken ct);
    }
}
