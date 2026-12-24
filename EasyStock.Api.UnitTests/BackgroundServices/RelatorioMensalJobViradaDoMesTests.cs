using System.Reflection;
using EasyStock.Api.BackgroundServices;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Domain.Entities;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Api.UnitTests.BackgroundServices;

/// <summary>#3809: o relatório mensal vira o mês à meia-noite de Brasília, não à meia-noite UTC (21h do dia anterior).</summary>
public sealed class RelatorioMensalJobViradaDoMesTests
{
    [Theory]
    [InlineData("2026-12-23T15:00:00Z", "2027-01-01T03:00:00Z")]
    [InlineData("2027-01-01T00:00:00Z", "2027-01-01T03:00:00Z")] // 21h de 31/12 em Brasilia
    [InlineData("2027-01-01T03:00:00Z", "2027-02-01T03:00:00Z")]
    public void Proxima_execucao_e_a_meia_noite_de_Brasilia_do_dia_1(string agora, string esperado)
    {
        var proxima = (DateTime)typeof(RelatorioMensalJob)
            .GetMethod("ProximaExecucaoUtc", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [Utc(agora)])!;

        proxima.Should().Be(Utc(esperado));
    }

    [Fact]
    public async Task Relatorio_da_virada_traz_o_mes_que_acabou_e_a_linha_de_receita_dele()
    {
        var empresa = Empresa.Criar("Loja teste", null);
        var empresas = Substitute.For<IEmpresaRepository>();
        empresas.StreamAllAsync(Arg.Any<CancellationToken>()).Returns(new[] { empresa }.ToAsyncEnumerable());
        empresas.GetByIdAsync(empresa.Id).Returns(empresa);
        var analytics = Substitute.For<IAnalyticsRepository>();
        analytics.GetReceitaPorPeriodoAsync(empresa.Id, 1).Returns(Task.FromResult<IReadOnlyList<ReceitaPorPeriodo>>(
        [
            new(2026, 11, 11m, 1, 1m, 11m),
            new(2026, 12, 22m, 1, 1m, 22m),
            new(2027, 1, 33m, 1, 1m, 33m)
        ]));
        analytics.GetMargemPorProdutoAsync(empresa.Id, 30, 1, 50)
            .Returns((Array.Empty<MargemPorProduto>(), 0));
        analytics.GetDashboardResumoAsync(empresa.Id, 30)
            .Returns(new DashboardResumo(empresa.Id, 30, 0, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0, 0));
        var html = "";
        var storage = Substitute.For<IStorageService>();
        storage.UploadAsync("relatorios", $"relatorio-{empresa.Id}-2026-12.html", Arg.Any<Stream>(), "text/html").Returns(chamada =>
        {
            html = new StreamReader(chamada.ArgAt<Stream>(2)).ReadToEnd();
            return Task.FromResult("memoria://relatorio");
        });
        var services = new ServiceCollection();
        services.AddSingleton(empresas);
        services.AddSingleton(analytics);
        services.AddSingleton(storage);
        services.AddSingleton(Substitute.For<ITenantContextAccessor>());
        using var provedor = services.BuildServiceProvider();

        await (Task)typeof(RelatorioMensalJob)
            .GetMethod("GerarRelatoriosMensaisAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(new RelatorioMensalJob(provedor, NullLogger<RelatorioMensalJob>.Instance),
                [Utc("2027-01-01T03:00:00Z"), CancellationToken.None])!;

        html.Should().Contain("Período: 2026/12").And.Contain("Receita Bruta:</strong> R$ 22,00</div>");
    }

    private static DateTime Utc(string iso) => DateTimeOffset.Parse(iso, System.Globalization.CultureInfo.InvariantCulture).UtcDateTime;
}
