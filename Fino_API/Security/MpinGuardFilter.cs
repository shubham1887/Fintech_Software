using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using FintechApp.Responses;
using FintechApp.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;

namespace FintechApp.Security
{
    /// <summary>
    /// Asks for the MPIN on every money-moving action, for every user the MPIN is in force for
    /// (see <see cref="MpinGuardService"/>), and for nobody else.
    ///
    /// One global filter instead of a PIN field on each screen: the panel's API client answers an
    /// <c>MPIN_*</c> status by showing one shared MPIN prompt and re-sending the same request with
    /// the PIN in the <c>X-Mpin</c> header. So a new transaction screen is covered by adding its
    /// endpoint below, and when MPIN is off no screen shows a PIN box at all.
    ///
    /// The reply is an ordinary 200 envelope (StatusCode 428) so every client reads the message.
    /// </summary>
    public class MpinGuardFilter : IAsyncActionFilter
    {
        public const string HeaderName = "X-Mpin";

        public const string StatusRequired = "MPIN_REQUIRED";
        public const string StatusNotSet = "MPIN_NOT_SET";
        public const string StatusInvalid = "MPIN_INVALID";
        public const string StatusLocked = "MPIN_LOCKED";

        /// <summary>Controller/Action pairs that move money or settle a transaction.</summary>
        public static readonly HashSet<string> Guarded = new(StringComparer.OrdinalIgnoreCase)
        {
            // Retailer services
            "TransactionProcessing/Recharge",      // recharge + bill payment
            "TransactionProcessing/Payout",
            "YesBankDMT/MoneyTransfer",            // DMT
            "WalletToWalletTransfer/AEPSToOther",
            // Wallet / fund movement
            "Fund/Transfer",
            "Fund/RequestInsert",
            "Fund/AcceptReject",
            "Fund/Reverse",
            "Fund/ReverseRequest",
            // Credit / outstanding
            "CashCollection/Add",
            "CashCollection/Reverse",
            // Admin settlement of transactions
            "TransactionProcessing/UpdateStatusManually",
            "TransactionProcessing/SuccessAll",
            "TransactionProcessing/RefundAll",
            "TdsReport/SettleToWallet",
        };

        public static bool IsGuarded(string controller, string action) => Guarded.Contains(controller + "/" + action);

        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            if (context.ActionDescriptor is not ControllerActionDescriptor d || !IsGuarded(d.ControllerName, d.ActionName))
            {
                await next();
                return;
            }

            var http = context.HttpContext;
            string? sub = http.User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value
                          ?? http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (!int.TryParse(sub, out int userId) || userId <= 0)
            {
                // Not a signed-in panel user; the action's own auth decides.
                await next();
                return;
            }

            var guard = http.RequestServices.GetRequiredService<IMpinGuardService>();
            string? pin = http.Request.Headers[HeaderName].ToString();
            var (result, message) = await guard.Check(userId, pin);

            string? status = result switch
            {
                MpinCheckResult.Missing => StatusRequired,
                MpinCheckResult.NotSet => StatusNotSet,
                MpinCheckResult.Invalid => StatusInvalid,
                MpinCheckResult.Locked => StatusLocked,
                _ => null,
            };
            if (status == null)
            {
                await next();
                return;
            }

            context.Result = new OkObjectResult(new APIResponse(428, status, message));
        }
    }
}
