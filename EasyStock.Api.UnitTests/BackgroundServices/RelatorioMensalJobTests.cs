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

    /// <summary>#3905: a quantidade em estoque vem decimal com escala 3; em pt-BR "12.000" leria doze mil.</summary>
    [Theory]
    [InlineData("12.000", "12")]
    [InlineData("0.800", "0,8")]
    [InlineData("1234.500", "1234,5")]
    public void Relatorio_mostra_a_quantidade_em_estoque_sem_zeros_de_escala(string quantidade, string esperado)
    {
        var dashboard = new DashboardResumo(Guid.NewGuid(), 30, 4, decimal.Parse(quantidade, System.Globalization.CultureInfo.InvariantCulture),
            10m, 5m, 1m, 1m, 1m, 0, 0, 0);

        var html = (string)typeof(RelatorioMensalJob)
            .GetMethod("GerarHtmlRelatorio", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [Empresa.Criar("Loja teste", null), dashboard, null, new List<MargemPorProduto>(), 2026, 11])!;

        html.Should().Contain($"<strong>Quantidade em Estoque:</strong> {esperado}</div>");
    }

    /// <summary>#3923: os numeros do relatorio seguem pt-BR mesmo com o processo em cultura invariante.</summary>
    [Fact]
    public void Relatorio_formata_valores_em_ptBR_com_cultura_invariante()
    {
        var culturaAnterior = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            var dashboard = new DashboardResumo(Guid.NewGuid(), 30, 4, 12.5m, 1234.56m, 5m, 1m, 1m, 2345.67m, 0, 0, 0);
            var receita = new ReceitaPorPeriodo(2026, 11, 3456.78m, 10, 2.5m, 345.68m);
            var margem = new List<MargemPorProduto> { new(Guid.NewGuid(), "Bolo", 1234.56m, 2345.67m, 1m, 12.34m, 0.4m) };

            var html = (string)typeof(RelatorioMensalJob)
                .GetMethod("GerarHtmlRelatorio", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, [Empresa.Criar("Loja teste", null), dashboard, receita, margem, 2026, 11])!;

            html.Should().Contain("Valor Total do Estoque:</strong> R$ 1.234,56</div>");
            html.Should().Contain("Receita Estimada (30 dias):</strong> R$ 2.345,67</div>");
            html.Should().Contain("Receita Bruta:</strong> R$ 3.456,78</div>");
            html.Should().Contain("Total de Itens Vendidos:</strong> 2,5</div>");
            html.Should().Contain("<td>R$ 1.234,56</td>");
            html.Should().Contain("<td>12,3%</td>");
            html.Should().Contain("<td>0,4</td>");
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = culturaAnterior; }
    }

    private bool? bypassNaLeitura;
}
