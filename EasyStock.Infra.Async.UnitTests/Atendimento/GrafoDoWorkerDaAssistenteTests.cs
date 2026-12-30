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

    /// <summary>
    /// #4142: quem exige o saldo financeiro do pedido e roda no Worker. Os outros dez dependem de provedor de pagamento,
    /// que só a API registra; a prova deles é a <c>CancelarPedidoResolveEmTodoHostTests</c>.
    /// </summary>
    public static TheoryData<Type> ComSaldoObrigatorio => new()
    {
        typeof(EasyStock.Application.Services.Pedidos.EfeitosCancelamentoPedido),
        typeof(EasyStock.Application.UseCases.AtualizarStatusPedido.AtualizarStatusPedidoUseCase),
        typeof(EasyStock.Application.UseCases.CancelarPedido.CancelarPedidoUseCase),
        typeof(EasyStock.Application.UseCases.Financeiro.Integracao.GerarContaReceberDePedidoUseCase),
        typeof(EasyStock.Application.UseCases.ObterPedidoDetalhes.ObterPedidoDetalhesUseCase),
        typeof(EasyStock.Application.UseCases.RemoverItemPedido.RemoverItemPedidoUseCase),
        typeof(EasyStock.Application.UseCases.Atendimento.Comanda.ObterPedidoConversaUseCase),
        typeof(EasyStock.Application.UseCases.Pedidos.Cobranca.ConsultarEstornosManuaisUseCase),
    };

    [Theory]
    [MemberData(nameof(ComSaldoObrigatorio))]
    public void Worker_resolve_quem_exige_o_saldo_do_pedido(Type tipo)
    {
        using var provider = MontarComoOWorker();
        using var escopo = provider.CreateScope();
        escopo.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetCurrentTenant(Guid.NewGuid());

        var act = () => escopo.ServiceProvider.GetRequiredService(tipo);

        act.Should().NotThrow();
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
