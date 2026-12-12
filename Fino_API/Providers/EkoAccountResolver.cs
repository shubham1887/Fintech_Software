using Fino.EkoApi.Configuration;
using FintechApp.Entities;
using FintechApp.Interfaces.Repositories;
using FintechApp.Helpers;

namespace FintechApp.Providers
{
    /// <summary>One usable Eko account: the provider row it came from and the credentials to call with.</summary>
    public sealed class EkoAccount
    {
        public ProviderMaster Provider { get; init; } = new();
        public EkoCredentials Credentials { get; init; } = new();
        public bool IsLevin => EkoProviderResolver.IsLevin(Provider.ProviderName);
        public int Sequence { get; init; }

        /// <summary>The AePS setting row this account runs AePS under (null outside AePS).</summary>
        public AEPSSetting? AepsSetting { get; init; }
    }

    public interface IEkoAccountResolver
    {
        /// <summary>The DMT gateway in force when it is Eko: active DMT Settings row → active Eko provider.</summary>
        Task<EkoAccount?> ForDmt();

        /// <summary>The Eko account behind an active "Eko" AEPS Setting row.</summary>
        Task<EkoAccount?> ForAeps();

        /// <summary>Any active Eko row — for lookups, UPI cash withdrawal and the admin utilities.</summary>
        Task<EkoAccount?> Any(int providerID = 0);

        Task<string> GetUserCode(int userID);
        Task SetUserCode(int userID, int providerID, string userCode);
    }

    /// <summary>
    /// Finds the Eko provider row for a rail. Nothing is cached here on purpose: the repositories
    /// already sit behind the settings cache, and activating a row must take effect on the next call.
    /// </summary>
    public class EkoAccountResolver : IEkoAccountResolver
    {
        // ProviderUserMappings.Key under which a retailer's Eko user_code is kept.
        public const string UserCodeKey = "EkoUserCode";

        private readonly IProviderMasterRepository _providers;
        private readonly IDMTSettingRepository _dmt;
        private readonly IAEPSSettingRepository _aeps;
        private readonly IProviderUserMappingRepository _mappings;
        private readonly Logger _logger = new();

        public EkoAccountResolver(IProviderMasterRepository providers, IDMTSettingRepository dmt,
            IAEPSSettingRepository aeps, IProviderUserMappingRepository mappings)
        {
            _providers = providers;
            _dmt = dmt;
            _aeps = aeps;
            _mappings = mappings;
        }

        public async Task<EkoAccount?> ForDmt()
        {
            var rows = (await _dmt.GetAll()).Where(s => s.IsActive).OrderBy(s => s.Sequence).ToList();
            foreach (var row in rows)
            {
                if (string.IsNullOrWhiteSpace(row.ProviderCode)) continue;
                var p = await _providers.GetByName(row.ProviderCode);
                if (p != null && p.IsActive && !p.IsDelete && EkoProviderResolver.IsEko(p.ProviderName) &&
                    !EkoProviderResolver.IsRecharge(p.ProviderName))
                    return new EkoAccount { Provider = p, Credentials = EkoProviderResolver.CredentialsFrom(p), Sequence = row.Sequence };
            }
            return null;
        }

        public async Task<EkoAccount?> ForAeps()
        {
            var setting = (await _aeps.GetAll())
                .Where(a => a.IsActive && !a.IsDeleted && EkoProviderResolver.IsEko(a.Name))
                .OrderBy(a => a.Sequence)
                .FirstOrDefault();
            if (setting == null) return null;

            // The setting names its provider row in MerchantID when there are several Eko rows;
            // otherwise the first active Eko row that is not the recharge one.
            var all = await ActiveEkoRows();
            var p = all.FirstOrDefault(x => x.ProviderName.Equals(setting.MerchantID?.Trim(), StringComparison.OrdinalIgnoreCase))
                    ?? all.FirstOrDefault(x => x.ProviderName.Contains("aeps", StringComparison.OrdinalIgnoreCase))
                    ?? all.FirstOrDefault(x => !EkoProviderResolver.IsRecharge(x.ProviderName))
                    ?? all.FirstOrDefault();
            if (p == null) return null;

            return new EkoAccount
            {
                Provider = p,
                Credentials = EkoProviderResolver.CredentialsFrom(p, setting.PublicKey),
                AepsSetting = setting,
                Sequence = setting.Sequence
            };
        }

        public async Task<EkoAccount?> Any(int providerID = 0)
        {
            var all = await ActiveEkoRows();
            var p = providerID > 0
                ? all.FirstOrDefault(x => x.ProviderID == providerID)
                : all.FirstOrDefault(x => !EkoProviderResolver.IsRecharge(x.ProviderName)) ?? all.FirstOrDefault();
            if (p == null) return null;

            string key = string.Empty;
            try
            {
                key = (await _aeps.GetAll()).FirstOrDefault(a => a.IsActive && !a.IsDeleted && EkoProviderResolver.IsEko(a.Name))?.PublicKey ?? string.Empty;
            }
            catch (Exception ex) { _logger.Write(ex); }

            return new EkoAccount { Provider = p, Credentials = EkoProviderResolver.CredentialsFrom(p, key) };
        }

        public async Task<string> GetUserCode(int userID)
        {
            if (userID <= 0) return string.Empty;
            var rows = await _mappings.GetByUserID(userID);
            return rows.Where(r => !r.IsDeleted && r.Key == UserCodeKey)
                       .OrderByDescending(r => r.ProviderUserMappingID)
                       .Select(r => r.Value?.Trim() ?? string.Empty)
                       .FirstOrDefault(v => v.Length > 0) ?? string.Empty;
        }

        public async Task SetUserCode(int userID, int providerID, string userCode)
        {
            if (userID <= 0 || string.IsNullOrWhiteSpace(userCode)) return;
            var existing = (await _mappings.GetByUserID(userID)).FirstOrDefault(r => !r.IsDeleted && r.Key == UserCodeKey);
            if (existing != null)
            {
                if (existing.Value == userCode.Trim()) return;
                existing.Value = userCode.Trim();
                existing.ProviderID = providerID;
                existing.UpdatedateTime = DateTime.Now;
                await _mappings.Update(existing);
                return;
            }
            await _mappings.Insert(new ProviderUserMapping
            {
                Key = UserCodeKey,
                Value = userCode.Trim(),
                ProviderID = providerID,
                UserID = userID,
                DateTime = DateTime.Now,
                UpdatedateTime = DateTime.Now,
                IsDeleted = false
            });
        }

        private async Task<List<ProviderMaster>> ActiveEkoRows() =>
            (await _providers.GetAll())
                .Where(p => p.IsActive && !p.IsDelete && EkoProviderResolver.IsEko(p.ProviderName))
                .OrderBy(p => p.ProviderID)
                .ToList();
    }
}
