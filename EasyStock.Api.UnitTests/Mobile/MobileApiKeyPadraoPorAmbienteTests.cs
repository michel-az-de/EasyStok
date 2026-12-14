using EasyStock.Api.Mobile.Security;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Mobile;

/// <summary>
/// #3762 (seguranca-sessao-16): sem <c>Mobile:RequireApiKey</c> configurado o padrão era "não exige", então um
/// Production sem a configuração deixava a rota passar sem aparelho. Agora o padrão é falha fechada em Production.
/// </summary>
public sealed class MobileApiKeyPadraoPorAmbienteTests
{
    private static IConfiguration Config(string? valor) => new ConfigurationBuilder()
        .AddInMemoryCollection(valor is null ? [] : new Dictionary<string, string?> { ["Mobile:RequireApiKey"] = valor }).Build();

    private static IHostEnvironment Ambiente(string nome)
    {
        var env = Substitute.For<IHostEnvironment>();
        env.EnvironmentName.Returns(nome);
        return env;
    }

    [Theory]
    [InlineData(null, "Production", true)]
    [InlineData("", "Production", true)]
    [InlineData("false", "Production", false)]
    [InlineData("true", "Production", true)]
    [InlineData(null, "Development", false)]
    [InlineData(null, "Staging", false)]
    [InlineData("true", "Development", true)]
    public void Exige_valorConfiguradoVale_SemValorSoProducaoExige(string? configurado, string ambiente, bool esperado) =>
        MobileApiKeyPolicy.Exige(Config(configurado), Ambiente(ambiente)).Should().Be(esperado);

    [Theory]
    [InlineData(null, "Production", true)]
    [InlineData("false", "Production", false)]
    [InlineData(null, "Development", false)]
    public async Task Filtro_semHeader_RecusaSoQuandoExige(string? configurado, string ambiente, bool recusa)
    {
        var tipoDoFiltro = new MobileApiKeyAttribute().ImplementationType;
        var servicos = new Servicos
        {
            [typeof(EasyStockDbContext)] = new EasyStockDbContext(
                new DbContextOptionsBuilder<EasyStockDbContext>().UseInMemoryDatabase($"apikey-padrao-{Guid.NewGuid()}").Options,
                Substitute.For<EasyStock.Application.Ports.Output.ICurrentUserAccessor>()),
            [typeof(IServiceScopeFactory)] = Substitute.For<IServiceScopeFactory>(),
            [typeof(IConfiguration)] = Config(configurado),
            [typeof(IHostEnvironment)] = Ambiente(ambiente),
            [typeof(ILogger<>).MakeGenericType(tipoDoFiltro)] = Activator.CreateInstance(typeof(NullLogger<>).MakeGenericType(tipoDoFiltro))!,
        };
        var filtro = (IAsyncActionFilter)new MobileApiKeyAttribute().CreateInstance(servicos);
        var acao = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor());
        var contexto = new ActionExecutingContext(acao, [], new Dictionary<string, object?>(), controller: new object());

        await filtro.OnActionExecutionAsync(contexto,
            () => Task.FromResult(new ActionExecutedContext(acao, [], controller: new object())));

        if (recusa) contexto.Result.Should().BeOfType<UnauthorizedResult>();
        else contexto.Result.Should().BeNull();
    }

    [Theory]
    [InlineData("Production", true)]
    [InlineData("Development", false)]
    public void AppsettingsBaseReal_semAChave_SoProducaoExige(string ambiente, bool esperado)
    {
        // O appsettings.json base sempre carrega: se ele fixar a chave em false, o padrão de Production nunca entra.
        var raiz = new DirectoryInfo(AppContext.BaseDirectory);
        while (raiz is not null && !File.Exists(Path.Combine(raiz.FullName, "EasyStok.CI.slnf")))
            raiz = raiz.Parent;
        raiz.Should().NotBeNull("o teste lê o appsettings da API a partir da raiz do repositório");
        var config = new ConfigurationBuilder().AddJsonFile(Path.Combine(raiz!.FullName, "EasyStock.Api", "appsettings.json")).Build();

        MobileApiKeyPolicy.Exige(config, Ambiente(ambiente)).Should().Be(esperado);
    }

    private sealed class Servicos : Dictionary<Type, object>, IServiceProvider
    {
        public object? GetService(Type serviceType) => TryGetValue(serviceType, out var s) ? s : null;
    }
}
