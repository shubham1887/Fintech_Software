using Microsoft.AspNetCore.Http;

namespace FintechApp.Helpers
{
    public static class IPAddressHelper
    {
        /// <summary>
        /// The caller's address. Forwarded headers are honoured only when the request arrived
        /// through a proxy this installation trusts - see <see cref="FintechApp.Security.ClientNetwork"/>.
        /// </summary>
        public static string GetClientIPAddress(HttpContext context) =>
            FintechApp.Security.ClientNetwork.ResolveClientIp(context);
    }
}
