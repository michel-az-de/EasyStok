using EasyStock.Application.Ports.Output.Integration.Conexao;
using EasyStock.Infra.Integrations.Marketplace.Ifood;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace EasyStock.Infra.Integrations.DependencyInjection;

public static class IfoodServiceCollectionExtensions
{
    /// <summary>
    /// Registra <see cref="IIfoodApi"/> (F1.2, #3858). Sem <c>Ifood:ClientId</c> e <c>Ifood:ClientSecret</c> entra o
    /// <see cref="IfoodDesligado"/>, que avisa e não derruba o host. O token fica na memória de cada host (ADR-0075 D3).
    /// </summary>
    public static IServiceCollection AddIfoodClient(this IServiceCollection services, IConfiguration configuration)
    {
        var secao = configuration.GetSection(IfoodOptions.Section);
        var opcoes = secao.Get<IfoodOptions>() ?? new IfoodOptions();
        services.AddTransient<ILojasDoMarketplace, LojasDoIfood>();

        Uri? baseAddress = null;
        var baseUrlInvalida = opcoes.Configurado && !opcoes.ModoSoWorker && !TentarBaseAddress(opcoes.BaseUrl, out baseAddress);
        if (!opcoes.Configurado || opcoes.ModoSoWorker || baseUrlInvalida)
        {
            services.AddSingleton<IIfoodApi, IfoodDesligado>();
            services.AddHostedService(sp => new IfoodAvisoDesligado(sp.GetRequiredService<ILogger<IfoodAvisoDesligado>>(), baseUrlInvalida));
            return services;
        }

        services.Configure<IfoodOptions>(secao);
        services.AddEasyStockIntegrationResilience();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IfoodTokenArmazem>();
        services.AddHttpClient<IfoodApiClient>(client =>
        {
            client.BaseAddress = baseAddress;
            // Teto de cada tentativa (inclusive o pedido de token). O timeout de 30 s do pipeline é só rede de segurança (A-4).
            client.Timeout = TimeSpan.FromSeconds(15);
        });
        services.AddTransient<IIfoodApi>(sp => sp.GetRequiredService<IfoodApiClient>());
        return services;
    }

    /// <summary>A BaseUrl leva o clientSecret no pedido de token: exige https absoluto (http só em loopback, para teste).</summary>
    private static bool TentarBaseAddress(string baseUrl, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Uri? uri) =>
        Uri.TryCreate(baseUrl.TrimEnd('/') + "/", UriKind.Absolute, out uri)
        && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback));
}
