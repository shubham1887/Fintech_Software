using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace FintechApp.Entities
{
    /// <summary>
    /// One security-relevant event: a sign-in (accepted, refused, locked out, blocked), a sign-out,
    /// a password change, a role / permission / settings change, a fund approval. Append-only -
    /// nothing in the application updates or deletes a row.
    /// </summary>
    public class SecurityAuditLog : BaseEntity
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public long SecurityAuditLogID { get; set; }

        /// <summary>LOGIN_SUCCESS, LOGIN_FAILED, LOGIN_LOCKED, LOGIN_BLOCKED_LOCATION, LOGIN_BLOCKED_VPN, LOGOUT, PASSWORD_CHANGE, ROLE_PERMISSION_CHANGE, SETTINGS_CHANGE, FUND_APPROVAL ...</summary>
        [Required, Column(TypeName = "varchar(50)")]
        public string EventType { get; set; } = string.Empty;

        /// <summary>SUCCESS, FAILED or BLOCKED.</summary>
        [Required, Column(TypeName = "varchar(20)")]
        public string Outcome { get; set; } = string.Empty;

        /// <summary>Who did it. 0 when nobody is signed in yet (a refused sign-in for an unknown number).</summary>
        public int UserID { get; set; }

        /// <summary>The login the attempt named - recorded even when it matches no account.</summary>
        [Column(TypeName = "varchar(50)")]
        public string LoginName { get; set; } = string.Empty;

        [Column(TypeName = "varchar(64)")]
        public string IPAddress { get; set; } = string.Empty;

        [Column(TypeName = "varchar(500)")]
        public string UserAgent { get; set; } = string.Empty;

        [Column(TypeName = "varchar(150)")]
        public string DeviceID { get; set; } = string.Empty;

        [Column(TypeName = "varchar(30)")]
        public string DeviceType { get; set; } = string.Empty;

        [Column(TypeName = "varchar(32)")]
        public string Latitude { get; set; } = string.Empty;

        [Column(TypeName = "varchar(32)")]
        public string Longitude { get; set; } = string.Empty;

        /// <summary>Which screen / endpoint ("SettingMaster/Update").</summary>
        [Column(TypeName = "varchar(150)")]
        public string Module { get; set; } = string.Empty;

        [Column(TypeName = "nvarchar(1000)")]
        public string Detail { get; set; } = string.Empty;
    }

    /// <summary>
    /// An address the admin has decided about: ALLOW skips the VPN / Tor check and the per-IP
    /// lockout for it (an office that works through a corporate VPN), BLOCK refuses every sign-in
    /// from it.
    /// </summary>
    public class SecurityIpRule : BaseEntity
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public int SecurityIpRuleID { get; set; }

        /// <summary>A single address or a CIDR block.</summary>
        [Required, Column(TypeName = "varchar(64)")]
        public string IPAddress { get; set; } = string.Empty;

        /// <summary>ALLOW or BLOCK.</summary>
        [Required, Column(TypeName = "varchar(10)")]
        public string RuleType { get; set; } = "ALLOW";

        [Column(TypeName = "nvarchar(250)")]
        public string Note { get; set; } = string.Empty;

        public bool IsActive { get; set; } = true;

        public int CreatedBy { get; set; }
    }
}
