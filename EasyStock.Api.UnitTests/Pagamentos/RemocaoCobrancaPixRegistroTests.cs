using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence;
using NSubstitute;
using EasyStock.Application.DependencyInjection;
using EasyStock.Application.UseCases.Financeiro.Pagamentos;
using EasyStock.Infra.Async.DependencyInjection;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Api.UnitTests.Pagamentos;

/// <summary>
/// #3759: <see cref="RemocaoCobrancaPix"/> depende de <c>IEfiPixService</c>, que so a Infra.Async registra. O host que registra a
/// aplicacao e resolve quitacao e estorno (a API) precisa chegar a ela; o Worker nao resolve esses servicos (jobs de notificacao).
/// </summary>
public class RemocaoCobrancaPixRegistroTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("true")]
    public void Host_da_API_resolve_a_remocao_da_cobranca_pix(string? useStub)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Development",
            ["Efi:UseStub"] = useStub,
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddEasyStockApplication();
        services.AddEasyStockAsyncInfrastructure(configuration);
        // #3784: o aviso de Pix pago sem registro passa pelo notificador e grava pelo banco; no host real os repositorios
        // vem do Infra.Postgre, que este teste nao monta.
        services.AddScoped(_ => Substitute.For<IUnitOfWork>());
        services.AddScoped(_ => Substitute.For<IEventoNotificacaoRepository>());
        services.AddScoped(_ => Substitute.For<INotificadorService>());
        using var provider = services.BuildServiceProvider();
        using var escopo = provider.CreateScope();

        escopo.ServiceProvider.GetRequiredService<RemocaoCobrancaPix>().Should().NotBeNull();
        escopo.ServiceProvider.GetRequiredService<Lazy<RemocaoCobrancaPix>>().Value.Should().NotBeNull(); // #3783: a entrega do pedido
    }
}
