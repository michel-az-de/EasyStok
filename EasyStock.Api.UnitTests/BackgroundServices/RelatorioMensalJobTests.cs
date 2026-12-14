using System.Reflection;
using EasyStock.Api.BackgroundServices;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Domain.Entities;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Api.UnitTests.BackgroundServices;

public class RelatorioMensalJobTests
{
    /// <summary>#3768 assincrono-5: job sem usuario le Analytics sob RLS; sem o bypass a policy zera as linhas.</summary>
    [Fact]
    public async Task Rodada_LeAnalyticsComBypassDeRls()
    {
        var empresa = Empresa.Criar("Loja teste", null);
        var empresas = Substitute.For<IEmpresaRepository>();
        empresas.GetAllAsync().Returns(new[] { empresa });
        var options = new DbContextOptionsBuilder<EasyStockDbContext>().UseInMemoryDatabase($"relatorio-{Guid.NewGuid()}").Options;
        var services = new ServiceCollection();
        services.AddScoped(_ => new EasyStockDbContext(options));
        services.AddScoped(_ => empresas);
        services.AddScoped(_ => Substitute.For<IStorageService>());
        services.AddScoped(sp =>
        {
            var db = sp.GetRequiredService<EasyStockDbContext>();
            var analytics = Substitute.For<IAnalyticsRepository>();
            analytics.GetReceitaPorPeriodoAsync(empresa.Id, 1).Returns(_ =>
            {
                bypassNaLeitura = db.BypassRowLevelSecurity;
                return Task.FromResult<IReadOnlyList<ReceitaPorPeriodo>>([]);
            });
            return analytics;
        });
        using var provedor = services.BuildServiceProvider();
        var job = new RelatorioMensalJob(provedor, NullLogger<RelatorioMensalJob>.Instance);

        var rodada = (Task)typeof(RelatorioMensalJob)
            .GetMethod("GerarRelatoriosMensaisAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(job, [CancellationToken.None])!;
        await rodada;

        bypassNaLeitura.Should().BeTrue();
    }

    private bool? bypassNaLeitura;
}
