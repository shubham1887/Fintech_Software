using System.Text.RegularExpressions;

namespace FintechApp.Security
{
    /// <summary>
    /// Takes the things nobody should be able to read back out of a log: passwords, PINs, OTPs,
    /// tokens and provider auth keys, and the identity numbers (Aadhaar, PAN, card) that turn a
    /// leaked log file into an identity-theft kit.
    ///
    /// It works on free text - a URL, a form body, JSON, XML, a stack trace - because that is what
    /// a log line is. Two passes: by NAME (the value of anything called password / token / authkey
    /// ... is replaced whatever it looks like) and by SHAPE (a 12-digit Aadhaar, a PAN, a card
    /// number that passes the Luhn check are masked wherever they appear).
    ///
    /// Never throws: a masking failure returns the text with the by-name pass skipped rather than
    /// losing the log line.
    /// </summary>
    public static class SensitiveDataMasker
    {
        public enum Level { Off, Secrets, Full }

        private const RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant;
        private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(250);

        // Names whose value is a credential: replaced outright.
        private const string SecretNames =
            @"pass(?:word|wd)?|pwd|m?pin|tpin|otp|cvv2?|cvc|secret(?:[_-]?key)?|client[_-]?secret|" +
            @"auth[_-]?key|api[_-]?key|access[_-]?key|private[_-]?key|salt|hash[_-]?code|checksum|signature|" +
            @"(?:access|refresh|session|auth|bearer|id|api|fcm|device)?[_-]?token|authorization|" +
            @"member[_-]?(?:pin|pass(?:word)?)|login[_-]?pass(?:word)?|key";

        // Names whose value identifies a person or an account: last four kept.
        private const string IdentityNames =
            @"aa?dhaa?r(?:[_-]?(?:no|number|card))?|uid(?:ai)?|pan(?:[_-]?(?:no|number|card))?|" +
            @"card[_-]?(?:no|number)|cardnum(?:ber)?";

        private const string AccountMobileNames =
            @"(?:bank[_-]?)?acc(?:ount)?[_-]?(?:no|num|number)?|account|bene(?:ficiary)?[_-]?acc(?:ount)?(?:[_-]?(?:no|number))?|" +
            @"mobile(?:[_-]?(?:no|number))?|phone(?:[_-]?(?:no|number))?|msisdn|customer[_-]?mobile|sender[_-]?mobile|remitter[_-]?mobile";

        // "name":"value" / "name": 123  (JSON, also with escaped quotes inside a logged JSON string)
        private static Regex Json(string names) => new(
            $@"(?<k>\\?""(?:{names})\\?""\s*:\s*)(?:(?<q>\\?"")(?<v>(?:[^""\\]|\\(?!""))*)\k<q>|(?<v>[^\s,}}\]""]+))", Opts, Timeout);

        // name=value in a query string, a form body or a "k=v; k=v" log line
        private static Regex Pair(string names) => new(
            $@"(?<k>(?:^|[?&;\s,({{|])(?:{names})\s*=\s*)(?<v>[^&;\s,""'<>|)}}]+)", Opts, Timeout);

        // <name>value</name>
        private static Regex Xml(string names) => new(
            $@"(?<k><(?<t>(?:\w+:)?(?:{names}))(?:\s[^>]*)?>)(?<v>[^<]+)(?=</\k<t>>)", Opts, Timeout);

        private static readonly Regex[] SecretPatterns = { Json(SecretNames), Pair(SecretNames), Xml(SecretNames) };
        private static readonly Regex[] IdentityPatterns = { Json(IdentityNames), Pair(IdentityNames), Xml(IdentityNames) };
        private static readonly Regex[] AccountMobilePatterns = { Json(AccountMobileNames), Pair(AccountMobileNames), Xml(AccountMobileNames) };

        private static readonly Regex BearerHeader = new(@"(?<k>\b(?:Bearer|Basic)\s+)(?<v>[A-Za-z0-9\-._~+/=]{12,})", Opts, Timeout);
        private static readonly Regex JwtShape = new(@"\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\b", RegexOptions.Compiled, Timeout);
        // Aadhaar: 12 digits, first 2-9, optionally grouped in fours. Not part of a longer number.
        private static readonly Regex AadhaarShape = new(@"(?<![\d.])[2-9]\d{3}[ -]?\d{4}[ -]?\d{4}(?![\d.])", RegexOptions.Compiled, Timeout);
        private static readonly Regex PanShape = new(@"\b[A-Z]{3}[ABCFGHLJPT][A-Z]\d{4}[A-Z]\b", RegexOptions.Compiled, Timeout);
        private static readonly Regex CardShape = new(@"(?<![\d.])(?:\d[ -]?){13,19}(?![\d.])", RegexOptions.Compiled, Timeout);

        public static Level ParseLevel(string? value) =>
            Enum.TryParse<Level>(value, ignoreCase: true, out var level) ? level : Level.Secrets;

        /// <summary>Mask a log line, a URL or a request/response body.</summary>
        /// <param name="digitShapes">
        /// Also mask bare Aadhaar-shaped and card-shaped numbers that carry no name. Right for
        /// application logs; OFF for the provider log, where a bank RRN is twelve digits too and an
        /// order id is often sixteen - masking those would cost support the reference they search
        /// by. Both are checksum-validated (Verhoeff / Luhn) to keep false matches to about one in ten.
        /// </param>
        public static string Mask(string? text, Level level = Level.Secrets, bool digitShapes = false)
        {
            if (string.IsNullOrEmpty(text) || level == Level.Off) return text ?? string.Empty;
            try
            {
                foreach (var p in SecretPatterns) text = p.Replace(text, m => m.Groups["k"].Value + Quote(m, "***"));
                text = BearerHeader.Replace(text, m => m.Groups["k"].Value + "***");
                text = JwtShape.Replace(text, "***jwt***");
                foreach (var p in IdentityPatterns) text = p.Replace(text, m => m.Groups["k"].Value + Quote(m, KeepLast(m.Groups["v"].Value)));
                if (digitShapes)
                {
                    text = CardShape.Replace(text, m => IsCard(m.Value) ? KeepLast(m.Value) : m.Value);
                    text = AadhaarShape.Replace(text, m => IsAadhaar(m.Value) ? KeepLast(m.Value) : m.Value);
                }
                text = PanShape.Replace(text, m => KeepLast(m.Value));
                if (level == Level.Full)
                    foreach (var p in AccountMobilePatterns) text = p.Replace(text, m => m.Groups["k"].Value + Quote(m, KeepLast(m.Groups["v"].Value)));
                return text;
            }
            catch
            {
                return text;
            }
        }

        private static string Quote(Match m, string value) => m.Groups["q"].Success ? m.Groups["q"].Value + value + m.Groups["q"].Value : value;

        /// <summary>"XXXXXXXX1234" - enough left to tell two records apart, not enough to use.</summary>
        public static string KeepLast(string? value, int keep = 4)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            var chars = value.ToCharArray();
            int significant = chars.Count(char.IsLetterOrDigit);
            if (significant <= keep) return new string('X', value.Length);
            int toMask = significant - keep;
            for (int i = 0; i < chars.Length && toMask > 0; i++)
            {
                if (!char.IsLetterOrDigit(chars[i])) continue;
                chars[i] = 'X';
                toMask--;
            }
            return new string(chars);
        }

        public static string MaskMobile(string? value) => KeepLast(value, 4);
        public static string MaskAccount(string? value) => KeepLast(value, 4);

        /// <summary>A password as it may be recorded: that one was tried, and how long - never what it was.</summary>
        public static string MaskPassword(string? value) =>
            string.IsNullOrEmpty(value) ? string.Empty : $"*** ({value.Length} chars)";

        // Verhoeff - the checksum every real Aadhaar number carries.
        private static readonly int[,] VerhoeffD =
        {
            {0,1,2,3,4,5,6,7,8,9},{1,2,3,4,0,6,7,8,9,5},{2,3,4,0,1,7,8,9,5,6},{3,4,0,1,2,8,9,5,6,7},{4,0,1,2,3,9,5,6,7,8},
            {5,9,8,7,6,0,4,3,2,1},{6,5,9,8,7,1,0,4,3,2},{7,6,5,9,8,2,1,0,4,3},{8,7,6,5,9,3,2,1,0,4},{9,8,7,6,5,4,3,2,1,0},
        };
        private static readonly int[,] VerhoeffP =
        {
            {0,1,2,3,4,5,6,7,8,9},{1,5,7,6,2,8,3,0,9,4},{5,8,0,3,7,9,6,1,4,2},{8,9,1,6,0,4,3,5,2,7},
            {9,4,5,3,1,2,6,8,7,0},{4,2,8,6,5,7,3,9,0,1},{2,7,9,3,8,0,6,4,1,5},{7,0,4,6,9,1,3,2,5,8},
        };

        public static bool IsAadhaar(string candidate)
        {
            int c = 0, i = 0, count = 0;
            for (int n = candidate.Length - 1; n >= 0; n--)
            {
                if (!char.IsDigit(candidate[n])) continue;
                c = VerhoeffD[c, VerhoeffP[i % 8, candidate[n] - '0']];
                i++; count++;
            }
            return count == 12 && c == 0;
        }

        private static bool IsCard(string candidate)
        {
            int sum = 0, count = 0; bool alt = false;
            for (int i = candidate.Length - 1; i >= 0; i--)
            {
                char c = candidate[i];
                if (c is ' ' or '-') continue;
                int d = c - '0';
                if (alt) { d *= 2; if (d > 9) d -= 9; }
                sum += d; alt = !alt; count++;
            }
            // 13-19 digits, Luhn-valid, and starting like a card (not a timestamp or a reference number).
            char first = candidate.TrimStart()[0];
            return count is >= 13 and <= 19 && sum % 10 == 0 && first is >= '2' and <= '6';
        }
    }
}
