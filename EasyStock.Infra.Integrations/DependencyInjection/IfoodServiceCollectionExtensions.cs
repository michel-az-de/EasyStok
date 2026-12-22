using EasyStock.Infra.Integrations.Marketplace.Ifood;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Infra.Integrations.DependencyInjection;

public static class IfoodServiceCollectionExtensions
{
    /// <summary>
    /// Registra <see cref="IIfoodApi"/> (F1.2, #3858). Sem <c>Ifood:ClientId</c> e <c>Ifood:ClientSecret</c> entra o
    /// <see cref="IfoodDesligado"/>, que avisa e não derruba o host. Exige um <c>ICacheService</c> no host (API e Worker).
    /// </summary>
    public static IServiceCollection AddIfoodClient(this IServiceCollection services, IConfiguration configuration)
    {
        var secao = configuration.GetSection(IfoodOptions.Section);
        var opcoes = secao.Get<IfoodOptions>() ?? new IfoodOptions();

        if (!opcoes.Configurado)
        {
            services.AddSingleton<IIfoodApi, IfoodDesligado>();
            return services;
        }

        services.Configure<IfoodOptions>(secao);
        services.AddEasyStockIntegrationResilience();
        services.AddHttpClient<IfoodApiClient>(client =>
        {
            client.BaseAddress = new Uri(opcoes.BaseUrl.TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(15);
        });
        services.AddTransient<IIfoodApi>(sp => sp.GetRequiredService<IfoodApiClient>());
        return services;
    }
}
