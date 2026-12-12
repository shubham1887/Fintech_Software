using Fino.EkoApi.Configuration;
using FintechApp.Entities;

namespace FintechApp.Providers
{
    /// <summary>
    /// Recognises an Eko (EPS) provider row and turns it into Fino.EkoApi credentials. Everything
    /// lives on the "Add API" (ProviderMaster) row, so a non-technical installer sets Eko up from
    /// the panel and one build serves every client:
    ///
    ///   ProviderName      must contain "Eko"           (match key)
    ///   LoginID           initiator_id                 (the account's registered mobile)
    ///                     optional "|user_code" suffix (the account's own user_code, e.g. 9962981729|20810200)
    ///   Token             access_key                   (signs every request; never sent)
    ///   ProviderUniqueID  developer_key                (sent as a header)
    ///   ProviderUrl       blank = production; https://staging.eko.in/ekoapi/v3 = UAT
    ///
    /// The DMT rail is chosen by the name too: a row whose name contains "Levin" uses Eko's
    /// DMT-Levin endpoints, every other Eko row DMT-Fino. "Recharge" in the name makes the row
    /// the mobile/DTH recharge adapter instead of the BBPS one (see the coded providers).
    ///
    /// Fingpay's Aadhaar RSA key is NOT here — it belongs to the AePS gateway, so it is read off
    /// the "AEPS Setting" row whose Name contains "Eko" (its PublicKey column).
    /// </summary>
    public static class EkoProviderResolver
    {
        public const string Marker = "EKO";

        public static bool IsEko(string? name) =>
            !string.IsNullOrWhiteSpace(name) &&
            System.Text.RegularExpressions.Regex.IsMatch(name, @"(^|[^A-Za-z])eko([^A-Za-z]|$)|^eko",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        public static bool IsLevin(string? name) =>
            !string.IsNullOrWhiteSpace(name) && name.Contains("levin", StringComparison.OrdinalIgnoreCase);

        public static bool IsRecharge(string? name) =>
            !string.IsNullOrWhiteSpace(name) && name.Contains("recharge", StringComparison.OrdinalIgnoreCase);

        public static EkoCredentials CredentialsFrom(ProviderMaster provider, string aadhaarPublicKey = "")
        {
            string login = provider.LoginID?.Trim() ?? string.Empty;
            string initiator = login, userCode = string.Empty;
            int bar = login.IndexOf('|');
            if (bar >= 0)
            {
                initiator = login[..bar].Trim();
                userCode = login[(bar + 1)..].Trim();
            }

            return new EkoCredentials
            {
                BaseUrl = provider.ProviderUrl?.Trim() ?? string.Empty,
                InitiatorId = initiator,
                DefaultUserCode = userCode,
                AccessKey = provider.Token?.Trim() ?? string.Empty,
                DeveloperKey = provider.ProviderUniqueID?.Trim() ?? string.Empty,
                AadhaarPublicKey = aadhaarPublicKey?.Trim() ?? string.Empty,
            };
        }

        /// <summary>
        /// Eko's client_ref_id is 10–20 characters; our ProviderRequestID is up to 30. The last 20
        /// characters are the random part, so they are unique on their own, and being a pure
        /// function of the stored id means a status enquiry can always rebuild the reference the
        /// transaction was sent with.
        /// </summary>
        public static string ClientRef(string providerRequestID)
        {
            string id = new string((providerRequestID ?? string.Empty).Where(char.IsLetterOrDigit).ToArray());
            if (id.Length <= 20) return id.PadLeft(10, '0');
            return id[^20..];
        }
    }
}
