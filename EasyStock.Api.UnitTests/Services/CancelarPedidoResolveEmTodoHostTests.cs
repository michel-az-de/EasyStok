using EasyStock.Application.DependencyInjection;
using EasyStock.Application.Ports.Output.Integration.Logistica;
using EasyStock.Application.UseCases.Atendimento.Entregas;
using FluentAssertions;
using NSubstitute;
using EasyStock.Application.UseCases.CancelarPedido;
using EasyStock.Infra.Postgre.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Api.UnitTests.Services;

/// <summary>
/// entregas-3: cancelar pedido cancela a corrida junto e depende do gateway de logística. Todo conteiner que monta a
/// aplicação sobre o Postgres (Worker, testes de integração) tem de resolver o caso de uso, sem a Lalamove da API.
/// </summary>
public class CancelarPedidoResolveEmTodoHostTests
{
    [Fact]
    public void Conteiner_com_aplicacao_e_postgres_resolve_o_CancelarPedidoUseCase()
    {
        using var provider = MontarAplicacaoComPostgres();
        using var scope = provider.CreateScope();

        var act = () => scope.ServiceProvider.GetRequiredService<CancelarPedidoUseCase>();

        act.Should().NotThrow();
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
    public void Conteiner_com_aplicacao_e_postgres_resolve_quem_exige_o_saldo_do_pedido(Type tipo)
    {
        using var provider = MontarAplicacaoComPostgres(ProvedoresDePagamento);
        using var scope = provider.CreateScope();

        var act = () => scope.ServiceProvider.GetRequiredService(tipo);

        act.Should().NotThrow();
    }

    /// <summary>Portas de provedor externo que o host registra fora destas extensões.</summary>
    private static void ProvedoresDePagamento(IServiceCollection services)
    {
        services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.IEfiPixService>());
        services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.Pagamentos.IMercadoPagoClient>());
        services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.Pagamentos.IEstornoPedidoGateway>());
        services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.Lookup.IRotaClient>());
    }

    private static ServiceProvider MontarAplicacaoComPostgres(Action<IServiceCollection>? extra = null)
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMemoryCache();
        services.AddHttpContextAccessor();
        services.AddSingleton<IConfiguration>(configuration);
        // O que o host de verdade fornece (mesmo conjunto dos testes de Workflows): nada de logística.
        services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.ICurrentUserAccessor>());
        services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.ICacheService>());
        services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.Notifications.IRendererTemplate>());
        services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.Lookup.ICepLookupClient>());
        services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.Lookup.IGeocodingClient>());
        services.AddEasyStockPostgreInfrastructure("Host=localhost;Database=nao_utilizado;Username=postgres", configuration);
        services.AddEasyStockApplication();
        extra?.Invoke(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Gateway_real_registrado_antes_ou_depois_da_aplicacao_vence_o_indisponivel(bool antes)
    {
        var real = Substitute.For<ILogisticaGateway>();
        var services = new ServiceCollection();
        if (antes) services.AddScoped(_ => real);
        services.AddEasyStockApplication();
        if (!antes) services.AddScoped(_ => real);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetRequiredService<ILogisticaGateway>().Should().BeSameAs(real);
    }

    [Fact]
    public void Sem_gateway_real_o_padrao_e_o_indisponivel()
    {
        var services = new ServiceCollection();
        services.AddEasyStockApplication();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetRequiredService<ILogisticaGateway>().Should().BeOfType<GatewayLogisticaIndisponivel>();
    }
}
