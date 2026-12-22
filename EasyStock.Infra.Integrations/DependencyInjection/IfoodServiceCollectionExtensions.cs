using EasyStock.Application.Ports.Output.Integration.Conexao;
using EasyStock.Infra.Integrations.Marketplace.Ifood;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace EasyStock.Infra.Integrations.DependencyInjection;

public static class IfoodServiceCollectionExtensions
{
    /// <summary>
    /// Registra <see cref="IIfoodApi"/> (F1.2, #3858). Sem <c>Ifood:ClientId</c> e <c>Ifood:ClientSecret</c> entra o
    /// <see cref="IfoodDesligado"/>, que avisa e não derruba o host. O token fica na memória de cada host (ADR-0075 D2).
    /// </summary>
    public static IServiceCollection AddIfoodClient(this IServiceCollection services, IConfiguration configuration)
    {
        var secao = configuration.GetSection(IfoodOptions.Section);
        var opcoes = secao.Get<IfoodOptions>() ?? new IfoodOptions();
        services.AddTransient<ILojasDoMarketplace, LojasDoIfood>();

        if (!opcoes.Configurado)
        {
            services.AddSingleton<IIfoodApi, IfoodDesligado>();
            services.AddHostedService<IfoodAvisoDesligado>();
            return services;
        }

        services.Configure<IfoodOptions>(secao);
        services.AddEasyStockIntegrationResilience();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IfoodTokenArmazem>();
        services.AddHttpClient<IfoodApiClient>(client =>
        {
            client.BaseAddress = new Uri(opcoes.BaseUrl.TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(15);
        });
        services.AddTransient<IIfoodApi>(sp => sp.GetRequiredService<IfoodApiClient>());
        return services;
    }
}
