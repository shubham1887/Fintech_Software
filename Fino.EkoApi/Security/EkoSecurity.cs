using System.Security.Cryptography;
using System.Text;

namespace Fino.EkoApi.Security
{
    /// <summary>
    /// Eko's per-request signature:
    ///   secret-key = base64( HMAC-SHA256( message = timestamp, key = base64(access_key) ) )
    /// The HMAC key is the Base64 STRING's bytes — decoding it back to the raw key gives a
    /// different signature and a 401 (status 2484).
    /// </summary>
    public static class EkoSigner
    {
        public static string Timestamp() =>
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();

        public static string SecretKey(string accessKey, string timestamp)
        {
            string encodedKey = Convert.ToBase64String(Encoding.UTF8.GetBytes(accessKey));
            using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(encodedKey));
            return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(timestamp)));
        }
    }

    /// <summary>
    /// Fingpay AePS wants the Aadhaar number RSA-encrypted (PKCS#1 v1.5) with Fingpay's public key
    /// and Base64-encoded. Padding is randomised, so the same number encrypts differently each time.
    /// </summary>
    public static class EkoAadhaar
    {
        /// <summary>Returns the ciphertext, or empty with a reason when it cannot be produced.</summary>
        public static (string Cipher, string Error) Encrypt(string aadhaar, string publicKeyBase64)
        {
            string digits = new string((aadhaar ?? string.Empty).Where(char.IsDigit).ToArray());
            if (digits.Length != 12) return (string.Empty, "Aadhaar must be exactly 12 digits.");
            if (string.IsNullOrWhiteSpace(publicKeyBase64))
                return (string.Empty, "Fingpay Aadhaar public key is not configured on the AePS setting.");

            try
            {
                string key = new string(publicKeyBase64.Where(c => !char.IsWhiteSpace(c)).ToArray())
                    .Replace("-----BEGINPUBLICKEY-----", string.Empty)
                    .Replace("-----ENDPUBLICKEY-----", string.Empty);
                using var rsa = RSA.Create();
                rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
                byte[] cipher = rsa.Encrypt(Encoding.UTF8.GetBytes(digits), RSAEncryptionPadding.Pkcs1);
                return (Convert.ToBase64String(cipher), string.Empty);
            }
            catch (Exception ex)
            {
                return (string.Empty, "Fingpay Aadhaar public key could not be read: " + ex.Message);
            }
        }

        /// <summary>"XXXX XXXX 1234" — the only form an Aadhaar number may be logged in.</summary>
        public static string Mask(string aadhaar)
        {
            string d = new string((aadhaar ?? string.Empty).Where(char.IsDigit).ToArray());
            return d.Length >= 4 ? "XXXX XXXX " + d[^4..] : "XXXX";
        }
    }
}
