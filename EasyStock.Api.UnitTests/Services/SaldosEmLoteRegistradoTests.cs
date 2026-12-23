using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Infra.Postgre.DependencyInjection;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Api.UnitTests.Services;

/// <summary>#3802: sem o lote registrado o sync do app cai na leitura por pedido sem avisar; este teste trava o registro da infraestrutura.</summary>
public class SaldosEmLoteRegistradoTests
{
    [Fact]
    public void Infraestrutura_postgre_registra_o_saldo_em_lote_do_sync()
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        services.AddEasyStockPostgreInfrastructure("Host=localhost;Database=nao_utilizado;Username=postgres", configuration);

        services.Should().ContainSingle(d => d.ServiceType == typeof(ISaldosFinanceirosEmLote))
            .Which.ImplementationType.Should().Be(typeof(SaldosFinanceirosPedidosEmLote));
    }
}
