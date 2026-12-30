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
using NSubstitute;

namespace EasyStock.Infra.Async.UnitTests.Atendimento;

/// <summary>
/// #3900: o grafo REAL do turno da assistente no Worker. Mesmas chamadas de registro do <c>Program.cs</c> do Worker de que o
/// turno depende, nenhum substituto para as portas de CEP, geocodificação e rota. Resolver não abre conexão com o banco.
/// </summary>
public class GrafoDoWorkerDaAssistenteTests
{
    private static ServiceProvider MontarComoOWorker(bool comExtensaoDaAssistente = true, Action<IServiceCollection>? extra = null)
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
        extra?.Invoke(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    /// <summary>Portas de provedor externo que o host registra fora destas extensões.</summary>
    private static void ProvedoresDePagamento(IServiceCollection services)
    {
        services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.IEfiPixService>());
        services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.Pagamentos.IMercadoPagoClient>());
        services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.Pagamentos.IEstornoPedidoGateway>());
        services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.Lookup.IRotaClient>());
    }

    /// <summary>#4142: quem exige o saldo financeiro do pedido (o estorno online entra pela interface).</summary>
    public static TheoryData<Type> ComSaldoObrigatorio => new()
    {
        typeof(EasyStock.Application.Services.Pedidos.EfeitosCancelamentoPedido),
        typeof(EasyStock.Application.Services.Pedidos.QuitacaoPedido),
        typeof(EasyStock.Application.UseCases.Pedidos.Cobranca.IEstornosOnlineService),
        typeof(EasyStock.Application.UseCases.AtualizarStatusPedido.AtualizarStatusPedidoUseCase),
        typeof(EasyStock.Application.UseCases.CancelarPedido.CancelarPedidoUseCase),
        typeof(EasyStock.Application.UseCases.Financeiro.Integracao.GerarContaReceberDePedidoUseCase),
        typeof(EasyStock.Application.UseCases.Financeiro.Pagamentos.EstornarPagamentoParcelaReceberUseCase),
        typeof(EasyStock.Application.UseCases.ObterPedidoDetalhes.ObterPedidoDetalhesUseCase),
        typeof(EasyStock.Application.UseCases.RegistrarPagamentoPedido.RegistrarPagamentoPedidoUseCase),
        typeof(EasyStock.Application.UseCases.RemoverItemPedido.RemoverItemPedidoUseCase),
        typeof(EasyStock.Application.UseCases.Atendimento.Comanda.ObterPedidoConversaUseCase),
        typeof(EasyStock.Application.UseCases.Pedidos.Cobranca.ConfirmarPagamentoPedidoUseCase),
        typeof(EasyStock.Application.UseCases.Pedidos.Cobranca.ConsultarEstornosManuaisUseCase),
        typeof(EasyStock.Application.UseCases.Pedidos.Cobranca.GerarCobrancaPedidoUseCase),
        typeof(EasyStock.Application.UseCases.Pedidos.Cobranca.ProcessarCobrancaVencidaUseCase),
        typeof(EasyStock.Application.UseCases.Pedidos.Cobranca.RegistrarEstornoManualUseCase),
        typeof(EasyStock.Application.UseCases.Pedidos.Cobranca.TrocarFormaPagamentoPedidoUseCase),
        typeof(EasyStock.Application.UseCases.Storefront.Aprovacao.RecusarPedidoStorefrontUseCase),
    };

    [Theory]
    [MemberData(nameof(ComSaldoObrigatorio))]
    public void Worker_resolve_quem_exige_o_saldo_do_pedido(Type tipo)
    {
        using var provider = MontarComoOWorker(extra: ProvedoresDePagamento);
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
