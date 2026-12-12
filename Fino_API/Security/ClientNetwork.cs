using System.Net;
using System.Net.Sockets;

namespace FintechApp.Security
{
    /// <summary>An IP address or CIDR block ("203.0.113.7", "10.0.0.0/8", "2400:cb00::/32").</summary>
    public sealed class IpRange
    {
        private readonly byte[] _network;
        private readonly int _prefix;

        private IpRange(byte[] network, int prefix) { _network = network; _prefix = prefix; }

        public static bool TryParse(string? text, out IpRange range)
        {
            range = null!;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var parts = text.Trim().Split('/');
            if (parts.Length > 2 || !IPAddress.TryParse(parts[0], out var ip)) return false;
            ip = ClientNetwork.Normalize(ip);
            var bytes = ip.GetAddressBytes();
            int prefix = bytes.Length * 8;
            if (parts.Length == 2 && (!int.TryParse(parts[1], out prefix) || prefix < 0 || prefix > bytes.Length * 8)) return false;
            range = new IpRange(bytes, prefix);
            return true;
        }

        public bool Contains(IPAddress ip)
        {
            var bytes = ClientNetwork.Normalize(ip).GetAddressBytes();
            if (bytes.Length != _network.Length) return false;
            int full = _prefix / 8, rest = _prefix % 8;
            for (int i = 0; i < full; i++) if (bytes[i] != _network[i]) return false;
            if (rest == 0) return true;
            int mask = (0xFF << (8 - rest)) & 0xFF;
            return (bytes[full] & mask) == (_network[full] & mask);
        }

        public static List<IpRange> ParseAll(IEnumerable<string>? items)
        {
            var list = new List<IpRange>();
            if (items == null) return list;
            foreach (var item in items) if (TryParse(item, out var r)) list.Add(r);
            return list;
        }
    }

    /// <summary>
    /// Who is really on the other end of a request.
    ///
    /// X-Forwarded-For is a header, and anyone can send a header. It was being believed from every
    /// caller, which let a client choose the address its sign-ins, its rate limits and an API
    /// user's IP allow-list were judged by. It is now believed only when the socket peer is a
    /// proxy this installation trusts: loopback (IIS/ARR or nginx on the same machine), a private
    /// network peer, a Cloudflare edge, or an address listed in Security:TrustedProxies.
    /// </summary>
    public static class ClientNetwork
    {
        // https://www.cloudflare.com/ips/ - stable for years; anything else goes in Security:TrustedProxies.
        private static readonly string[] CloudflareRanges =
        {
            "173.245.48.0/20","103.21.244.0/22","103.22.200.0/22","103.31.4.0/22","141.101.64.0/18",
            "108.162.192.0/18","190.93.240.0/20","188.114.96.0/20","197.234.240.0/22","198.41.128.0/17",
            "162.158.0.0/15","104.16.0.0/13","104.24.0.0/14","172.64.0.0/13","131.0.72.0/22",
            "2400:cb00::/32","2606:4700::/32","2803:f800::/32","2405:b500::/32","2405:8100::/32",
            "2a06:98c0::/29","2c0f:f248::/32",
        };
        private static readonly List<IpRange> PrivateRanges = IpRange.ParseAll(new[]
        {
            "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7", "fe80::/10", "169.254.0.0/16",
        });
        private static readonly List<IpRange> Cloudflare = IpRange.ParseAll(CloudflareRanges);

        private static List<IpRange> _trusted = new();
        private static bool _trustPrivate = true;
        private static bool _trustCloudflare = true;

        /// <summary>
        /// HttpContext.Items key under which the socket peer is kept. The ForwardedHeaders
        /// middleware overwrites Connection.RemoteIpAddress with whatever X-Forwarded-For claimed,
        /// so the real peer is captured before it runs.
        /// </summary>
        public const string SocketPeerItem = "Security.SocketPeer";

        public static void Configure(SecurityOptions options)
        {
            _trusted = IpRange.ParseAll(options.TrustedProxies);
            _trustPrivate = options.TrustPrivateNetworkProxies;
            _trustCloudflare = options.TrustCloudflare;
        }

        public static IPAddress Normalize(IPAddress ip) => ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;

        public static bool IsPrivateOrLoopback(IPAddress ip)
        {
            ip = Normalize(ip);
            return IPAddress.IsLoopback(ip) || PrivateRanges.Any(r => r.Contains(ip));
        }

        private static bool IsTrustedProxy(IPAddress ip)
        {
            ip = Normalize(ip);
            if (IPAddress.IsLoopback(ip)) return true;
            if (_trustPrivate && PrivateRanges.Any(r => r.Contains(ip))) return true;
            if (_trustCloudflare && Cloudflare.Any(r => r.Contains(ip))) return true;
            return _trusted.Any(r => r.Contains(ip));
        }

        /// <summary>
        /// The client address: the socket peer, unless that peer is a trusted proxy - then the
        /// right-most forwarded address that is not itself a trusted proxy (the left-most entries
        /// are whatever the client chose to claim).
        /// </summary>
        public static string ResolveClientIp(HttpContext context)
        {
            try
            {
                var peer = context.Items[SocketPeerItem] as IPAddress ?? context.Connection.RemoteIpAddress;
                if (peer == null) return "Unknown";
                peer = Normalize(peer);
                if (!IsTrustedProxy(peer)) return peer.ToString();

                var candidates = new List<string>();
                // ForwardedHeaders moves what it consumed into X-Original-For / keeps the rest in
                // X-Forwarded-For; the copy taken before it ran is the complete header.
                var forwarded = context.Items[SocketPeerItem + ".Xff"] as string
                                ?? string.Join(",", context.Request.Headers["X-Forwarded-For"].ToArray());
                if (!string.IsNullOrEmpty(forwarded)) candidates.AddRange(forwarded.Split(','));
                // Single-value headers from nginx / Cloudflare, most specific last so they win.
                var realIp = context.Request.Headers["X-Real-IP"].FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(realIp)) candidates.Add(realIp);
                var cf = context.Request.Headers["CF-Connecting-IP"].FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(cf)) candidates.Add(cf);

                IPAddress? last = null;
                for (int i = candidates.Count - 1; i >= 0; i--)
                {
                    if (!TryParseEndpoint(candidates[i], out var hop)) continue;
                    hop = Normalize(hop);
                    last ??= hop;
                    if (!IsTrustedProxy(hop)) return hop.ToString();
                }
                // Every hop was a proxy of ours (or there was no header): a request from inside.
                return (last ?? peer).ToString();
            }
            catch
            {
                return "Unknown";
            }
        }

        /// <summary>"1.2.3.4", "1.2.3.4:5678", "[::1]:5678" - proxies write all three.</summary>
        private static bool TryParseEndpoint(string text, out IPAddress ip)
        {
            text = text.Trim();
            if (IPAddress.TryParse(text, out ip!)) return true;
            if (IPEndPoint.TryParse(text, out var ep)) { ip = ep.Address; return true; }
            ip = IPAddress.None;
            return false;
        }

        public static string UserAgent(HttpContext? context)
        {
            if (context == null) return string.Empty;
            var ua = context.Request.Headers.UserAgent.ToString();
            return ua.Length > 500 ? ua[..500] : ua;
        }

        /// <summary>The device id the app or browser sent, stripped to id characters and cut to the column.</summary>
        public static string DeviceId(HttpContext? context, string? fromBody = null)
        {
            var id = !string.IsNullOrWhiteSpace(fromBody) ? fromBody : context?.Request.Headers["X-Device-Id"].ToString();
            id = new string((id ?? string.Empty).Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.' || c == ':').ToArray());
            return id.Length > 150 ? id[..150] : id;
        }

        public static bool IsInternetAddress(string ip) =>
            IPAddress.TryParse(ip, out var parsed) && !IsPrivateOrLoopback(parsed) &&
            (parsed.AddressFamily == AddressFamily.InterNetwork || parsed.AddressFamily == AddressFamily.InterNetworkV6);
    }
}
