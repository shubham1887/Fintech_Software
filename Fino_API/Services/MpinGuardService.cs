using FintechApp.Helpers;
using FintechApp.Interfaces.Repositories;
using FintechApp.Responses.Credential;
using Microsoft.Extensions.Caching.Memory;

namespace FintechApp.Services
{
    /// <summary>Outcome of checking an MPIN for one request.</summary>
    public enum MpinCheckResult
    {
        /// <summary>MPIN is off for this user (Key Setting off and the user has not opted in).</summary>
        NotRequired,
        Ok,
        /// <summary>Required but the request carried no MPIN — the client must ask for it.</summary>
        Missing,
        /// <summary>Required but the user has never set one — the client must send them to set it.</summary>
        NotSet,
        Invalid,
        /// <summary>Too many wrong attempts; refused until the lock expires.</summary>
        Locked,
    }

    public interface IMpinGuardService
    {
        Task<MpinStatusResponse> GetStatus(int userId);
        Task<bool> IsRequired(int userId);
        Task<(MpinCheckResult result, string message)> Check(int userId, string? mpin);
    }

    /// <summary>
    /// The one place that decides whether a user's MPIN is in force and whether a given PIN is right.
    ///
    /// The rule (Key Setting <c>IsMpinEnabled</c> = the admin's switch for everybody):
    ///   - admin switch ON  → every user must have an MPIN and enter it on app open and on every
    ///     money-moving action; they cannot opt out.
    ///   - admin switch OFF → nobody is asked, unless that one user turned it on for themself from
    ///     Account security; then it is mandatory for that user alone.
    /// The app-open gate, the per-transaction filter and the Account security screen all read this,
    /// so the three can never disagree again (the cash-collection form used to compare against the
    /// legacy int <c>Mpin</c> column and refused every correct PIN).
    ///
    /// Wrong guesses are counted per user: 5 in a row locks MPIN entry for 15 minutes.
    /// </summary>
    public class MpinGuardService : IMpinGuardService
    {
        public const string SettingKey = "IsMpinEnabled";
        private const int MaxAttempts = 5;
        private static readonly TimeSpan LockFor = TimeSpan.FromMinutes(15);

        private readonly IUserRepository _userRepo;
        private readonly ISettingMasterRepository _settingRepo;
        private readonly IMemoryCache _cache;
        private static readonly EncryptDecrypt Hasher = new();

        public MpinGuardService(IUserRepository userRepo, ISettingMasterRepository settingRepo, IMemoryCache cache)
        {
            _userRepo = userRepo;
            _settingRepo = settingRepo;
            _cache = cache;
        }

        public static string Hash(string mpin) => Hasher.HashPassword(mpin);

        private async Task<bool> GlobalOn()
        {
            var s = await _settingRepo.GetByKey(SettingKey);
            return s != null && s.IsOn;
        }

        public async Task<MpinStatusResponse> GetStatus(int userId)
        {
            bool globalOn = await GlobalOn();
            var user = await _userRepo.GetUserById(userId);
            bool userOn = user != null && user.IsMpinEnabled;
            bool isSet = user != null && !string.IsNullOrWhiteSpace(user.MpinHash);
            return new MpinStatusResponse
            {
                GlobalEnabled = globalOn,
                UserEnabled = userOn,
                Required = globalOn || userOn,
                IsSet = isSet,
            };
        }

        public async Task<bool> IsRequired(int userId) => (await GetStatus(userId)).Required;

        private static string FailKey(int userId) => "mpin-fail:" + userId;

        public async Task<(MpinCheckResult result, string message)> Check(int userId, string? mpin)
        {
            var status = await GetStatus(userId);
            if (!status.Required) return (MpinCheckResult.NotRequired, string.Empty);
            if (!status.IsSet) return (MpinCheckResult.NotSet, "Please set your MPIN from Account security first.");

            var fails = _cache.Get<FailCounter>(FailKey(userId));
            if (fails != null && fails.LockedUntil > DateTime.UtcNow)
            {
                int mins = (int)Math.Ceiling((fails.LockedUntil - DateTime.UtcNow).TotalMinutes);
                return (MpinCheckResult.Locked, $"Too many wrong MPIN attempts. Try again in {mins} minute(s).");
            }

            if (string.IsNullOrWhiteSpace(mpin)) return (MpinCheckResult.Missing, "Enter your MPIN to continue.");

            var user = await _userRepo.GetUserById(userId);
            if (user != null && Hash(mpin.Trim()).Equals(user.MpinHash, StringComparison.OrdinalIgnoreCase))
            {
                _cache.Remove(FailKey(userId));
                return (MpinCheckResult.Ok, string.Empty);
            }

            fails ??= new FailCounter();
            fails.Count++;
            if (fails.Count >= MaxAttempts)
            {
                fails.Count = 0;
                fails.LockedUntil = DateTime.UtcNow.Add(LockFor);
                _cache.Set(FailKey(userId), fails, LockFor);
                return (MpinCheckResult.Locked, $"Too many wrong MPIN attempts. Try again in {(int)LockFor.TotalMinutes} minutes.");
            }
            _cache.Set(FailKey(userId), fails, LockFor);
            int left = MaxAttempts - fails.Count;
            return (MpinCheckResult.Invalid, $"Incorrect MPIN. {left} attempt(s) left.");
        }

        private sealed class FailCounter
        {
            public int Count;
            public DateTime LockedUntil;
        }
    }
}
