using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace FintechApp.Entities
{
    /// <summary>
    /// One WhatsApp message, in either direction.
    ///
    /// <see cref="WaMessageID"/> is WhatsApp's own id. The bridge can hand the same message over
    /// twice (once when it is sent from the panel, again when WhatsApp echoes it back), so the
    /// pair (chat, WaMessageID) is unique and every write is an upsert on it.
    /// </summary>
    [Index(nameof(WhatsAppChatID), nameof(WaMessageID), IsUnique = true)]
    [Index(nameof(WhatsAppChatID), nameof(MessageAt))]
    public class WhatsAppMessage : BaseEntity
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public long WhatsAppMessageID { get; set; }

        public int WhatsAppChatID { get; set; }

        [Required]
        [Column(TypeName = "varchar(100)")]
        public string WaMessageID { get; set; } = string.Empty;

        /// <summary>The address WhatsApp delivered it under (may be a privacy "@lid" alias). Needed to send read receipts.</summary>
        [Column(TypeName = "varchar(100)")]
        public string RemoteJid { get; set; } = string.Empty;

        public bool FromMe { get; set; }

        /// <summary>text | image | video | audio | document | sticker | location | contact | other</summary>
        [Column(TypeName = "varchar(20)")]
        public string MessageType { get; set; } = "text";

        [Column(TypeName = "nvarchar(max)")]
        public string Body { get; set; } = string.Empty;

        /// <summary>File name inside the bridge's media folder. Blank when nothing was downloaded.</summary>
        [Column(TypeName = "varchar(120)")]
        public string MediaFile { get; set; } = string.Empty;

        [Column(TypeName = "varchar(100)")]
        public string MediaMime { get; set; } = string.Empty;

        [Column(TypeName = "nvarchar(255)")]
        public string MediaFileName { get; set; } = string.Empty;

        public long MediaSize { get; set; }

        [Column(TypeName = "varchar(100)")]
        public string QuotedWaMessageID { get; set; } = string.Empty;

        /// <summary>pending | sent | delivered | read | failed (outgoing only); received (incoming).</summary>
        [Column(TypeName = "varchar(20)")]
        public string Status { get; set; } = string.Empty;

        /// <summary>The admin/support user who sent it from the panel. Null for the phone or the customer.</summary>
        public int? SentByUserID { get; set; }

        /// <summary>Imported from the phone's history at link time - never counted as unread.</summary>
        public bool IsHistorical { get; set; }

        public bool IsRevoked { get; set; }

        public bool IsEdited { get; set; }

        /// <summary>Group messages: who wrote it - phone JID when known, else the "@lid" alias. Blank in one-to-one chats.</summary>
        [Column(TypeName = "varchar(100)")]
        public string SenderJid { get; set; } = string.Empty;

        /// <summary>Group messages: the participant address as WhatsApp delivered it (read receipts and replies must use it).</summary>
        [Column(TypeName = "varchar(100)")]
        public string SenderRaw { get; set; } = string.Empty;

        /// <summary>Group messages: the name shown above the bubble.</summary>
        [Column(TypeName = "nvarchar(200)")]
        public string SenderName { get; set; } = string.Empty;

        /// <summary>When WhatsApp says it was sent (UTC).</summary>
        public DateTime MessageAt { get; set; }

        /// <summary>
        /// The attachment was not downloaded when it arrived (older history, or the download
        /// failed), but the bridge kept what it needs to fetch it when somebody opens it.
        /// </summary>
        public bool MediaCanDownload { get; set; }

        /// <summary>Who sent an outgoing message: "panel" (typed in the inbox), "system" (an automatic
        /// notification - OTP, receipt...), blank (the phone itself, or an incoming message).</summary>
        [Column(TypeName = "varchar(20)")]
        public string Source { get; set; } = string.Empty;
    }
}
