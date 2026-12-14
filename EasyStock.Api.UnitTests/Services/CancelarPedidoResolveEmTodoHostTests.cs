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
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        var act = () => scope.ServiceProvider.GetRequiredService<CancelarPedidoUseCase>();

        act.Should().NotThrow();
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
