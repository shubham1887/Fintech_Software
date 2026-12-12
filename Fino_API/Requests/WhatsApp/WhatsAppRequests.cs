namespace FintechApp.Requests.WhatsApp
{
    public class WhatsAppChatListRequest
    {
        public string Search { get; set; } = string.Empty;
        /// <summary>all | unread | archived</summary>
        public string Filter { get; set; } = "all";
        public int PageNumber { get; set; } = 1;
        public int PageSize { get; set; } = 40;
    }

    public class WhatsAppMessageListRequest
    {
        public int WhatsAppChatID { get; set; }
        /// <summary>Load messages older than this one. 0 = the newest page.</summary>
        public long BeforeID { get; set; }
        /// <summary>Only messages newer than this one (the open chat's live refresh). 0 = ignore.</summary>
        public long AfterID { get; set; }
        public int PageSize { get; set; } = 50;
    }

    public class WhatsAppSendRequest
    {
        public int WhatsAppChatID { get; set; }
        public string Text { get; set; } = string.Empty;
        public string QuotedWaMessageID { get; set; } = string.Empty;
    }

    public class WhatsAppSendMediaRequest
    {
        public int WhatsAppChatID { get; set; }
        public string FileBase64 { get; set; } = string.Empty;
        public string Mime { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public string Caption { get; set; } = string.Empty;
    }

    public class WhatsAppChatRequest
    {
        public int WhatsAppChatID { get; set; }
    }

    public class WhatsAppMediaRequest
    {
        public long WhatsAppMessageID { get; set; }
    }

    public class WhatsAppStartChatRequest
    {
        public string Phone { get; set; } = string.Empty;
    }

    public class WhatsAppUpdateChatRequest
    {
        public int WhatsAppChatID { get; set; }
        public bool? IsArchived { get; set; }
        public bool? IsPinned { get; set; }
        /// <summary>A name to show for this contact in the panel. Null = leave it.</summary>
        public string? Name { get; set; }
    }

    public class WhatsAppContactsRequest
    {
        public string Search { get; set; } = string.Empty;
    }

    public class WhatsAppSettingsRequest
    {
        /// <summary>gateway | linked</summary>
        public string SendVia { get; set; } = "gateway";
        public bool FallbackToGateway { get; set; } = true;
        public int GapSeconds { get; set; } = 3;
    }

    public class WhatsAppSendTestRequest
    {
        public string Phone { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
    }

    public class WhatsAppSummaryRequest
    {
        /// <summary>
        /// The Version from the previous summary. When nothing has changed since, the call waits
        /// (up to ~25 s) for the next change instead of answering at once - so a browser tab in the
        /// background, whose timers Chrome slows to once a minute, still hears a message at once.
        /// -1 (the default) answers immediately.
        /// </summary>
        public long WaitVersion { get; set; } = -1;
    }

    public class WhatsAppStatusRequest
    {
        /// <summary>Ask the engine right now instead of the last snapshot (the QR screen does).</summary>
        public bool Fresh { get; set; }
    }
}
