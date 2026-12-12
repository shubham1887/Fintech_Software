using Fino.RabiPayApi.Interfaces;
using Fino.RabiPayApi.Repositories;
using Fino.RabiPayApi.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Fino.RabiPayApi.Extensions
{
    // One-call DI registration for the RabiPay payout API library:  builder.Services.AddRabiPayApi();
    public static class RabiPayApiServiceCollectionExtensions
    {
        public static IServiceCollection AddRabiPayApi(this IServiceCollection services)
        {
            services.AddHttpClient();
            services.AddScoped<IRabiPayApiClient, RabiPayApiClient>();
            services.AddScoped<IRabiPayApiService, RabiPayApiService>();
            return services;
        }
    }
}
