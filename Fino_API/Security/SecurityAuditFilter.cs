using System.Text.RegularExpressions;
using FintechApp.Responses;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace FintechApp.Security
{
    /// <summary>
    /// Records the security-relevant ACTS - sign-out, password change, a change to roles,
    /// permissions or settings, a fund approval - in the security audit log, with who did it, from
    /// where and whether it went through.
    ///
    /// One global filter, driven by the table below, rather than a line in each of the fifty
    /// services these acts live in: a new settings screen is covered the day it is added (anything
    /// named *Setting* with a write verb), and nobody can forget the call. Sign-in itself is
    /// recorded by the sign-in guard, which knows why an attempt was refused.
    ///
    /// The request body is AES-encrypted and is deliberately not recorded: the row says that
    /// "SettingMaster/Update" happened and how it ended, not the values - those are in the
    /// screen's own history where it keeps one.
    /// </summary>
    public class SecurityAuditFilter : IAsyncActionFilter
    {
        private static readonly Regex WriteVerb = new(
            @"^(Create|Update|Delete|Insert|Add|Remove|Save|Edit|Bulk|Approve|Reject|Accept|Activate|Deactivate|Assign|Upload|Import|Reset|Set|Change|Enable|Disable|Hold|Release|Map|Unmap|Restore|Revert|Transfer|Reverse|Generate|Send|Unlock|Clear|Is|Token|LoginAs|ReKyc|Supersede)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly HashSet<string> RoleControllers = new(StringComparer.OrdinalIgnoreCase)
        {
            "MenuMaster", "MenuActionMapping", "MenuVisibility", "SidebarMenu", "AndroidMenuMaster", "UserType",
            "AuthorizationMaster", "SupportUserAccessDetail", "SupportUserAccessMaster", "LinkedProfile",
        };

        private static readonly HashSet<string> SettingControllers = new(StringComparer.OrdinalIgnoreCase)
        {
            "ResponseMessageRule", "SystemDown", "Company", "ProviderMaster", "CallbackMaster", "TrustableDevice",
            "CommissionTaxProfile", "TdsRule", "TaxRule",
        };

        private static readonly HashSet<string> PasswordActions = new(StringComparer.OrdinalIgnoreCase)
        {
            "UpdatePassword", "SendPassword", "UpdatePin", "ChangePasswordAfterExpiry", "InitialChangePassword", "SetMpin",
        };

        private static readonly HashSet<string> PasswordResetActions = new(StringComparer.OrdinalIgnoreCase)
        {
            "ForgotPasswordVerifyOTP", "VerifyForgotPasswordOTP", "ForgotPassword",
        };

        // On the Users controller: the acts that change what somebody may do or who they are.
        private static readonly HashSet<string> UserAccessActions = new(StringComparer.OrdinalIgnoreCase)
        {
            "Insert", "Activate", "Deactivate", "Delete", "Restore", "UserRevert", "TransferUsers", "LoginAsUser",
            "BulkUpdate", "IsAppActivate", "IsWebActivate", "TokenGeneration", "UpdateIsSecureIP", "TwoFAActivate",
            "Deactivate2FAWithOTP", "LoginOTPActivate", "LinkedProfileAdd", "ReKyc",
        };

        /// <summary>The event an action is recorded as, or null when it is not a security event.</summary>
        public static string? Classify(string controller, string action)
        {
            if (controller.Equals("Auth", StringComparison.OrdinalIgnoreCase) || controller.Equals("Credential", StringComparison.OrdinalIgnoreCase))
            {
                if (action.Equals("logout", StringComparison.OrdinalIgnoreCase)) return SecurityEvents.Logout;
                if (PasswordActions.Contains(action)) return SecurityEvents.PasswordChange;
                if (PasswordResetActions.Contains(action)) return SecurityEvents.PasswordReset;
                return null;
            }
            if (controller.Equals("Users", StringComparison.OrdinalIgnoreCase))
            {
                if (PasswordActions.Contains(action)) return SecurityEvents.PasswordChange;
                if (UserAccessActions.Contains(action)) return SecurityEvents.RolePermissionChange;
                return null;
            }
            if (controller.Equals("Fund", StringComparison.OrdinalIgnoreCase))
                return action.Equals("AcceptReject", StringComparison.OrdinalIgnoreCase) ||
                       action.StartsWith("Reverse", StringComparison.OrdinalIgnoreCase) && !action.EndsWith("Report", StringComparison.OrdinalIgnoreCase) ||
                       action.Equals("Transfer", StringComparison.OrdinalIgnoreCase)
                    ? SecurityEvents.FundApproval : null;
            if (controller.Equals("KYC", StringComparison.OrdinalIgnoreCase) || controller.Equals("PendingRegistration", StringComparison.OrdinalIgnoreCase))
                return action.Equals("Approve", StringComparison.OrdinalIgnoreCase) || action.Equals("Reject", StringComparison.OrdinalIgnoreCase)
                    ? SecurityEvents.RolePermissionChange : null;

            if (!WriteVerb.IsMatch(action)) return null;
            if (controller.Equals("Security", StringComparison.OrdinalIgnoreCase)) return SecurityEvents.SecurityRuleChange;
            if (controller.Equals("TwoFactor", StringComparison.OrdinalIgnoreCase)) return SecurityEvents.RolePermissionChange;
            if (RoleControllers.Contains(controller)) return SecurityEvents.RolePermissionChange;
            if (SettingControllers.Contains(controller) || controller.Contains("Setting", StringComparison.OrdinalIgnoreCase))
                return SecurityEvents.SettingsChange;
            return null;
        }

        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            var executed = await next();

            try
            {
                if (context.ActionDescriptor is not ControllerActionDescriptor descriptor) return;
                string? eventType = Classify(descriptor.ControllerName, descriptor.ActionName);
                if (eventType == null) return;

                var audit = context.HttpContext.RequestServices.GetService<ISecurityAuditService>();
                if (audit == null) return;

                string outcome = SecurityEvents.Failed, detail = string.Empty;
                if (executed.Exception != null && !executed.ExceptionHandled)
                {
                    detail = "Unhandled error";
                }
                else if ((executed.Result ?? context.Result) is ObjectResult { Value: APIResponse api })
                {
                    bool ok = string.Equals(api.Status, "SUCCESS", StringComparison.OrdinalIgnoreCase);
                    outcome = ok ? SecurityEvents.Success : (api.StatusCode is 401 or 403 ? SecurityEvents.Blocked : SecurityEvents.Failed);
                    detail = api.Message ?? string.Empty;
                }
                else if ((executed.Result ?? context.Result) is IStatusCodeActionResult { StatusCode: >= 400 } status)
                {
                    outcome = status.StatusCode is 401 or 403 ? SecurityEvents.Blocked : SecurityEvents.Failed;
                    detail = "HTTP " + status.StatusCode;
                }
                else
                {
                    outcome = SecurityEvents.Success;
                }

                await audit.RecordForRequest(context.HttpContext, eventType, outcome,
                    descriptor.ControllerName + "/" + descriptor.ActionName, detail);
            }
            catch
            {
                // The audit trail must never be the reason an action fails.
            }
        }
    }
}
