using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace FintechApp.Entities
{
    /// <summary>
    /// One WhatsApp conversation in the admin inbox - one per person, keyed by their WhatsApp id
    /// (normally "&lt;countrycode&gt;&lt;number&gt;@s.whatsapp.net").
    ///
    /// The chat row carries everything the chat list needs (last message, unread count, who it is
    /// in this platform) so the list is a single indexed read, not an aggregate over messages.
    /// </summary>
    [Index(nameof(Jid), IsUnique = true)]
    [Index(nameof(LastMessageAt))]
    public class WhatsAppChat : BaseEntity
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public int WhatsAppChatID { get; set; }

        [Required]
        [Column(TypeName = "varchar(100)")]
        public string Jid { get; set; } = string.Empty;

        /// <summary>The number in international form without "+", e.g. 919812345678. Blank for a hidden-number chat.</summary>
        [Column(TypeName = "varchar(30)")]
        public string Phone { get; set; } = string.Empty;

        /// <summary>The name the person set on WhatsApp, or the admin's saved name for them.</summary>
        [Column(TypeName = "nvarchar(200)")]
        public string Name { get; set; } = string.Empty;

        /// <summary>The platform user whose mobile matches this number - so the admin sees "this is retailer X".</summary>
        public int? LinkedUserID { get; set; }

        public int UnreadCount { get; set; }

        [Column(TypeName = "nvarchar(300)")]
        public string LastMessageText { get; set; } = string.Empty;

        public DateTime? LastMessageAt { get; set; }

        public bool LastFromMe { get; set; }

        [Column(TypeName = "varchar(20)")]
        public string LastStatus { get; set; } = string.Empty;

        public bool IsArchived { get; set; }

        public bool IsPinned { get; set; }

        /// <summary>A WhatsApp group ("...@g.us"): Name is the group's subject and Phone is blank.</summary>
        public bool IsGroup { get; set; }
    }
}
