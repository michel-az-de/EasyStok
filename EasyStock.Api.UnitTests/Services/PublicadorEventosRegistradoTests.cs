using EasyStock.Application.Ports.Output.Events;
using EasyStock.Infra.Postgre.DependencyInjection;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Api.UnitTests.Services;

/// <summary>
/// assincrono-3 (#3768): os casos de uso de estoque e financeiro exigem <see cref="IPublicadorEventos"/> e lancam se vier
/// nulo. O registro vive em AddEasyStockPostgreInfrastructure, chamado por API, Worker e testes de integracao; este teste
/// trava que a resolucao nao depende do Program.cs de nenhum host.
/// </summary>
public class PublicadorEventosRegistradoTests
{
    [Fact]
    public void Infraestrutura_postgre_resolve_o_publicador_de_eventos_sem_outro_registro()
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        services.AddEasyStockPostgreInfrastructure("Host=localhost;Database=nao_utilizado;Username=postgres", configuration);

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetService<IPublicadorEventos>().Should().NotBeNull();
    }
}
