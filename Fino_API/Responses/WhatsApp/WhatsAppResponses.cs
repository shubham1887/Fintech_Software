namespace FintechApp.Responses.WhatsApp
{
    /// <summary>The badge poll: one cheap call that says "connected?" and "how many unread?".</summary>
    public class WhatsAppSummaryResponse
    {
        public string State { get; set; } = string.Empty;
        public bool Connected { get; set; }
        public string Phone { get; set; } = string.Empty;
        public int UnreadMessages { get; set; }
        public int UnreadChats { get; set; }
        /// <summary>Newest incoming message time (UTC ISO). Changes when anything new arrives, even in a chat already unread.</summary>
        public string LastIncomingAt { get; set; } = string.Empty;
        public string LastError { get; set; } = string.Empty;
        /// <summary>Changes whenever the inbox changes. Sent back as WaitVersion to wait for the next change.</summary>
        public long Version { get; set; }
    }

    public class WhatsAppStatusResponse
    {
        public string State { get; set; } = string.Empty;
        public bool Connected { get; set; }
        public bool CanConnect { get; set; }
        public string Phone { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        /// <summary>The raw QR payload; the panel draws it. Empty unless State = "qr".</summary>
        public string Qr { get; set; } = string.Empty;
        public string LastError { get; set; } = string.Empty;
        public string ConnectedSince { get; set; } = string.Empty;
        public string LastDisconnectAt { get; set; } = string.Empty;
        public bool HasSession { get; set; }
        public int Pending { get; set; }
        public string EngineVersion { get; set; } = string.Empty;
    }

    public class WhatsAppChatDto
    {
        public int WhatsAppChatID { get; set; }
        public string Jid { get; set; } = string.Empty;
        public string Phone { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public int UnreadCount { get; set; }
        public string LastMessageText { get; set; } = string.Empty;
        public string LastMessageAt { get; set; } = string.Empty;
        public bool LastFromMe { get; set; }
        public string LastStatus { get; set; } = string.Empty;
        public bool IsArchived { get; set; }
        public bool IsPinned { get; set; }
        public bool IsGroup { get; set; }
        public int? LinkedUserID { get; set; }
        public string LinkedUserName { get; set; } = string.Empty;
        public string LinkedFirmName { get; set; } = string.Empty;
        public string LinkedUserType { get; set; } = string.Empty;
    }

    public class WhatsAppChatPage
    {
        public List<WhatsAppChatDto> Items { get; set; } = new();
        public int TotalCount { get; set; }
        public int UnreadChats { get; set; }
        public int ArchivedCount { get; set; }
    }

    public class WhatsAppMessageDto
    {
        public long WhatsAppMessageID { get; set; }
        public string WaMessageID { get; set; } = string.Empty;
        public bool FromMe { get; set; }
        public string MessageType { get; set; } = "text";
        public string Body { get; set; } = string.Empty;
        public bool HasMedia { get; set; }
        public string MediaMime { get; set; } = string.Empty;
        public string MediaFileName { get; set; } = string.Empty;
        public long MediaSize { get; set; }
        public string QuotedWaMessageID { get; set; } = string.Empty;
        public string QuotedText { get; set; } = string.Empty;
        public bool QuotedFromMe { get; set; }
        /// <summary>Group chats: who wrote the quoted message.</summary>
        public string QuotedSenderName { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string SentByName { get; set; } = string.Empty;
        /// <summary>Group chats: who wrote this incoming message.</summary>
        public string SenderName { get; set; } = string.Empty;
        public string SenderPhone { get; set; } = string.Empty;
        /// <summary>
        /// SenderName is the admin's own name for them. False = it is what they call themselves,
        /// which WhatsApp shows as "~ name" beside the number.
        /// </summary>
        public bool SenderIsSaved { get; set; }
        public bool IsHistorical { get; set; }
        public bool IsRevoked { get; set; }
        public bool IsEdited { get; set; }
        /// <summary>panel | system | blank (the phone, or incoming).</summary>
        public string Source { get; set; } = string.Empty;
        public string At { get; set; } = string.Empty;
    }

    public class WhatsAppMessagePage
    {
        public WhatsAppChatDto Chat { get; set; } = new();
        public List<WhatsAppMessageDto> Items { get; set; } = new();
        public bool HasMore { get; set; }
    }

    public class WhatsAppGroupMemberDto
    {
        public string Jid { get; set; } = string.Empty;
        public string Phone { get; set; } = string.Empty;
        /// <summary>Best name known; empty when only the number is known.</summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>Name is the admin's own name for them (else what they call themselves).</summary>
        public bool IsSaved { get; set; }
        public bool IsAdmin { get; set; }
        public bool IsMe { get; set; }
        /// <summary>The chat already open with this member here, if any.</summary>
        public int? WhatsAppChatID { get; set; }
        /// <summary>The system user with this mobile number, if any.</summary>
        public int? LinkedUserID { get; set; }
        public string LinkedUserName { get; set; } = string.Empty;
        public string LinkedFirmName { get; set; } = string.Empty;
        public string LinkedUserType { get; set; } = string.Empty;
    }

    public class WhatsAppGroupMembersResponse
    {
        public int WhatsAppChatID { get; set; }
        public string Subject { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string CreatedAt { get; set; } = string.Empty;
        /// <summary>Only admins may send messages in this group.</summary>
        public bool AdminsOnly { get; set; }
        public List<WhatsAppGroupMemberDto> Members { get; set; } = new();
    }

    public class WhatsAppMediaResponse
    {
        public string Mime { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public string Base64 { get; set; } = string.Empty;
    }

    /// <summary>Somebody to start a chat with: a contact saved on the phone, or a user of the system.</summary>
    public class WhatsAppContactDto
    {
        public string Jid { get; set; } = string.Empty;
        public string Phone { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool IsSaved { get; set; }
        /// <summary>contact (the phone) | user (the system)</summary>
        public string Source { get; set; } = string.Empty;
        public string FirmName { get; set; } = string.Empty;
        public string UserType { get; set; } = string.Empty;
        public int? UserID { get; set; }
        /// <summary>The chat already open with them, if any.</summary>
        public int? WhatsAppChatID { get; set; }
    }

    public class WhatsAppSettingsDto
    {
        /// <summary>gateway | linked</summary>
        public string SendVia { get; set; } = "gateway";
        public bool FallbackToGateway { get; set; } = true;
        public int GapSeconds { get; set; } = 3;
        public bool HasGateway { get; set; }
        public bool LinkedConnected { get; set; }
        public string LinkedPhone { get; set; } = string.Empty;
    }

    public class WhatsAppResult<T>
    {
        public bool Ok { get; set; }
        public string Message { get; set; } = string.Empty;
        public T? Data { get; set; }

        public static WhatsAppResult<T> Success(T data, string message = "") => new() { Ok = true, Data = data, Message = message };
        public static WhatsAppResult<T> Fail(string message) => new() { Ok = false, Message = message };
    }
}
