using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace FintechApp.Entities
{
    /// <summary>
    /// Where a signed-in user's device said it was, and when.
    ///
    /// LoginHistories answers "where did they sign in"; a session that stays signed in for days
    /// (refresh tokens) never signs in again, so that answer goes stale. Every signed-in client
    /// reports a fix every few minutes while it is open (Auth/location), and each sign-in adds a
    /// row too, so "where is this user now" is the newest row here. Script 88.
    ///
    /// A row with Status other than "ok" and blank coordinates is a report that the device could
    /// NOT give a position (permission refused, location switched off) - recorded on purpose, so
    /// the admin can see who is withholding location rather than just a gap.
    /// </summary>
    public class UserLocationLog : BaseEntity
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public long UserLocationLogID { get; set; }

        public int UserID { get; set; }

        /// <summary>Decimal degrees as text; blank = not supplied (0,0 is a real place).</summary>
        [Column(TypeName = "varchar(32)")]
        public string Latitude { get; set; } = string.Empty;

        [Column(TypeName = "varchar(32)")]
        public string Longitude { get; set; } = string.Empty;

        /// <summary>Radius of the fix in metres, as the device reported it. Null = unknown.</summary>
        public double? AccuracyMeters { get; set; }

        /// <summary>Login | Heartbeat | Resume | Manual.</summary>
        [Column(TypeName = "varchar(20)")]
        public string Source { get; set; } = string.Empty;

        /// <summary>ok | denied | off | unavailable.</summary>
        [Column(TypeName = "varchar(20)")]
        public string Status { get; set; } = string.Empty;

        /// <summary>Android | Web.</summary>
        [Column(TypeName = "varchar(20)")]
        public string Channel { get; set; } = string.Empty;

        /// <summary>The device said the fix came from a mock-location app.</summary>
        public bool IsMock { get; set; }

        [Column(TypeName = "varchar(150)")]
        public string DeviceID { get; set; } = string.Empty;

        [Column(TypeName = "varchar(30)")]
        public string AppVersion { get; set; } = string.Empty;

        [Column(TypeName = "varchar(150)")]
        public string IPAddress { get; set; } = string.Empty;

        [Column(TypeName = "varchar(500)")]
        public string UserAgent { get; set; } = string.Empty;

        /// <summary>When the device took the fix (its own clock). Null when it did not say.</summary>
        public DateTime? FixTime { get; set; }
    }
}
