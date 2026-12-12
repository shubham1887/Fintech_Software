using FintechApp.Data;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using Microsoft.EntityFrameworkCore;

namespace FintechApp.Services.WhatsApp
{
    /// <summary>
    /// Where the system's automatic WhatsApp messages (OTP, receipts, alerts - everything switched
    /// on under Message Settings) go from. Kept in SettingMasters, edited in WhatsApp Inbox →
    /// Connection → "Automatic messages".
    ///
    ///  WhatsAppSendVia            Gateway (the WhatsApp API in Communication Setup - the default)
    ///                             | Linked (the number linked in WhatsApp Inbox).
    ///  WhatsAppFallbackToGateway  Yes | No - when Linked and the number is offline, use the gateway.
    ///  WhatsAppSendGapSeconds     0..60 - pause between automatic messages from the linked number.
    /// </summary>
    public sealed record WhatsAppSystemSettings(bool UseLinked, bool FallbackToGateway, int GapSeconds)
    {
        public const string KeySendVia = "WhatsAppSendVia";
        public const string KeyFallback = "WhatsAppFallbackToGateway";
        public const string KeyGap = "WhatsAppSendGapSeconds";

        public static async Task<WhatsAppSystemSettings> LoadAsync(ApplicationDbContext db)
        {
            var rows = await db.SettingMasters.AsNoTracking()
                .Where(x => !x.IsDeleted && (x.Key == KeySendVia || x.Key == KeyFallback || x.Key == KeyGap))
                .Select(x => new { x.Key, x.Value })
                .ToListAsync();
            return From(rows.GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.First().Value));
        }

        public static async Task<WhatsAppSystemSettings> LoadAsync(ISettingMasterRepository repo)
        {
            var rows = (await repo.GetAll()).Where(x => !x.IsDeleted && (x.Key == KeySendVia || x.Key == KeyFallback || x.Key == KeyGap));
            return From(rows.GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.First().Value));
        }

        private static WhatsAppSystemSettings From(Dictionary<string, string> v)
        {
            bool linked = string.Equals(v.GetValueOrDefault(KeySendVia)?.Trim(), "Linked", StringComparison.OrdinalIgnoreCase);
            bool fallback = !string.Equals(v.GetValueOrDefault(KeyFallback)?.Trim(), "No", StringComparison.OrdinalIgnoreCase);
            int gap = int.TryParse(v.GetValueOrDefault(KeyGap), out int g) ? Math.Clamp(g, 0, 60) : 3;
            return new WhatsAppSystemSettings(linked, fallback, gap);
        }
    }
}
