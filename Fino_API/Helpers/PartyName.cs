using FintechApp.Entities;
using FintechApp.StaticModels;

namespace FintechApp.Helpers
{
    /// <summary>
    /// How one user is named when another user sees them: an upline, "payable to", a report row.
    ///
    /// The admin account is the company itself, so it is shown as "Admin", not by its own name.
    /// Everyone else is shown by firm name, then person name, then mobile number.
    /// </summary>
    public static class PartyName
    {
        public const string AdminLabel = "Admin";

        public static bool IsAdmin(UserMaster? u) => u?.UserTypeID == UserTypeCode.Admin;

        public static string Of(UserMaster? u)
        {
            if (u == null) return string.Empty;
            if (IsAdmin(u)) return AdminLabel;
            if (!string.IsNullOrWhiteSpace(u.FirmName)) return u.FirmName;
            if (!string.IsNullOrWhiteSpace(u.PersonName)) return u.PersonName;
            return u.MobileNumber ?? string.Empty;
        }
    }
}
