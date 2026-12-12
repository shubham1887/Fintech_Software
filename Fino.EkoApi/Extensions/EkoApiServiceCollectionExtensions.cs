using Fino.EkoApi.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Fino.EkoApi.Extensions
{
    // One-call DI registration:  builder.Services.AddEkoApi();
    public static class EkoApiServiceCollectionExtensions
    {
        public static IServiceCollection AddEkoApi(this IServiceCollection services)
        {
            services.AddHttpClient("Fino.EkoApi");
            services.AddScoped<IEkoApiService, EkoApiService>();
            return services;
        }
    }
}
