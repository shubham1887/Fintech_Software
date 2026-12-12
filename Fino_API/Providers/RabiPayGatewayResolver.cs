using FintechApp.Interfaces.Providers;
using FintechApp.Interfaces.Repositories;

namespace FintechApp.Providers
{
    // See IRabiPayGatewayResolver.
    //   An active DMTSetting row whose ProviderCode names an active RabiPay provider in "Add API"
    //   -> credentials come from that ProviderMaster row (LoginID/Token/ProviderUniqueID/ProviderUrl)
    //   via RabiPayProviderResolver.
    //
    // There is deliberately no legacy "credentials on the DMT row itself" path here, the way JaiJui
    // has one. JaiJui predates the "Add API" screen and its rows exist in live databases; RabiPay
    // does not, so every RabiPay gateway is a provider row from the start and there is no second
    // shape to keep working.
    public class RabiPayGatewayResolver : IRabiPayGatewayResolver
    {
        private readonly IDMTSettingRepository _dmtRepo;
        private readonly IProviderMasterRepository _providerRepo;

        public RabiPayGatewayResolver(IDMTSettingRepository dmtRepo, IProviderMasterRepository providerRepo)
        {
            _dmtRepo = dmtRepo;
            _providerRepo = providerRepo;
        }

        public async Task<RabiPayGatewayInfo?> ResolveActiveGateway()
        {
            var active = (await _dmtRepo.GetAll())
                .Where(s => s.IsActive)
                .OrderBy(s => s.Sequence)
                .ToList();

            foreach (var row in active)
            {
                if (string.IsNullOrWhiteSpace(row.ProviderCode)) continue;

                var provider = await _providerRepo.GetByName(row.ProviderCode);
                if (provider != null && provider.IsActive && !provider.IsDelete &&
                    RabiPayProviderResolver.IsRabiPay(provider.ProviderName))
                    return new RabiPayGatewayInfo
                    {
                        Credentials = RabiPayProviderResolver.CredentialsFrom(provider),
                        ProviderID = provider.ProviderID,
                        ProviderName = provider.ProviderName,
                        Sequence = row.Sequence
                    };
            }

            return null;
        }
    }
}
