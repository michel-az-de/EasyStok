using EasyStock.Application.DependencyInjection;
using EasyStock.Application.Ports.Output;
using EasyStock.Infra.Async.Atendimento;
using EasyStock.Infra.Async.DependencyInjection;
using EasyStock.Infra.Integrations.DependencyInjection;
using EasyStock.Infra.Notifications.DependencyInjection;
using EasyStock.Infra.Postgre.DependencyInjection;
using EasyStock.Worker.DependencyInjection;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Infra.Async.UnitTests.Atendimento;

/// <summary>
/// #3900: o grafo REAL do turno da assistente no Worker. Mesmas chamadas de registro do <c>Program.cs</c> do Worker de que o
/// turno depende, nenhum substituto para as portas de CEP, geocodificação e rota. Resolver não abre conexão com o banco.
/// </summary>
public class GrafoDoWorkerDaAssistenteTests
{
    private static ServiceProvider MontarComoOWorker(bool comExtensaoDaAssistente = true)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        services.AddEasyStockPostgreInfrastructure("Host=localhost;Database=ficticio;Username=u;Password=p", configuration);
        services.AddEasyStockEmail(configuration);
        services.AddNotificationsInfra(configuration);
        services.AddEasyStockApplication();
        services.AddReportingWorker(); // ICurrentUserAccessor do Worker, que o interceptor do DbContext exige
        services.AddMemoryCache();
        services.AddDistributedMemoryCache();
        services.AddSingleton<ICacheService, RedisCacheService>();
        services.AddEasyStockIntegrationResilience();
        services.AddEasyStockWhatsAppCloudClient(configuration);
        services.AddEasyStockMetaMensageria(configuration);
        services.AddEasyStockAgenteLlm(configuration);
        services.AddEasyStockDataProtection();
        if (comExtensaoDaAssistente) services.AddEasyStockAssistenteAtendimentoNoWorker(configuration);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    [Fact]
    public void TurnoEFalhaDaAssistenteResolvemNoGrafoRealDoWorker()
    {
        using var provider = MontarComoOWorker();
        using var escopo = provider.CreateScope();
        escopo.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetCurrentTenant(Guid.NewGuid());

        escopo.ServiceProvider.GetRequiredService<IExecucaoDoTurnoAssistente>().Should().NotBeNull();
        escopo.ServiceProvider.GetRequiredService<IFalhaDoTurnoAssistente>().Should().NotBeNull();
        provider.GetRequiredService<RodadaDeTurnosAssistente>().VerificarGrafo().Should().BeNull();
    }
}
