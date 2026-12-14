using EasyStock.Application.Common;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.Analytics.DashboardExtras;
using EasyStock.Application.UseCases.Analytics.DashboardFull;
using EasyStock.Application.UseCases.Analytics.ReceitaCusto;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Application.Tests.UseCases.Analytics;

/// <summary>
/// Issue #2561: o fuso do cliente (tz = getTimezoneOffset, BRT = 180) só serve para agrupar.
/// A janela é de instantes UTC e precisa terminar AGORA; com <c>UtcNow.AddMinutes(-tz)</c> ela
/// fechava 3h antes e cortava as vendas mais recentes.
/// </summary>
public class JanelaDoDashboardComFusoTests
{
    private readonly IAnalyticsRepository _repository = Substitute.For<IAnalyticsRepository>();

    private static bool EhAgora(DateTime ate) => Math.Abs((DateTime.UtcNow - ate).TotalMinutes) < 5;

    /// <summary>#3792: o período são N dias civis de Brasília, hoje incluído.</summary>
    private static bool EhInicioDoPeriodo(DateTime de, int dias) => de == HorarioBrasil.InicioRealDoDiaUtc(HorarioBrasil.Hoje().AddDays(1 - dias));

    [Fact]
    public async Task ReceitaCusto_com_fuso_de_brasilia_termina_a_janela_agora()
    {
        var empresaId = Guid.NewGuid();

        await new GetReceitaCustoUseCase(_repository)
            .ExecuteAsync(new GetReceitaCustoCommand(empresaId, 30, null, 180));

        await _repository.Received(1).GetReceitaCustoSerieAsync(
            empresaId, Arg.Is<DateTime>(de => EhInicioDoPeriodo(de, 30)), Arg.Is<DateTime>(ate => EhAgora(ate)), null, 180);
    }

    /// <summary>#3792: o período anterior vai até a mesma hora, N dias antes; com hoje inteiro ou pela metade, a variação compara partes iguais.</summary>
    [Fact]
    public async Task DashboardFull_compara_com_os_mesmos_dias_ate_a_mesma_hora()
    {
        var empresaId = Guid.NewGuid();
        var janelas = new List<(DateTime De, DateTime Ate)>();
        _repository.GetDashboardKpisAsync(empresaId, Arg.Do<DateTime>(de => janelas.Add((de, default))), Arg.Do<DateTime>(ate => janelas[^1] = (janelas[^1].De, ate)))
            .Returns(new DashboardKpis(0m, 0m, 0, 0, 0, 0, 0m, null, 0, 0, 0m, 0));
        _repository.GetEstoqueStatusDistribuicaoAsync(empresaId).Returns(new EstoqueStatusDistribuicao(0, 0, 0, 0, 0));
        _repository.GetAlertasValidadeAsync(empresaId, 30, 1, 10).Returns(((IReadOnlyList<ValidadeAlerta>)[], 0));
        _repository.GetItensParadosDetalhadosAsync(empresaId, 30, 1, 10).Returns(((IReadOnlyList<ItemParadoDetalhe>)[], 0));
        _repository.GetFornecedoresResumoAsync(empresaId).Returns(new FornecedoresResumo(0, 0, []));

        await new GetDashboardFullUseCase(_repository, NullLogger<GetDashboardFullUseCase>.Instance)
            .ExecuteAsync(new GetDashboardFullCommand(empresaId, 7, null, 180));

        janelas.Should().HaveCount(2);
        EhAgora(janelas[0].Ate).Should().BeTrue();
        EhInicioDoPeriodo(janelas[0].De, 7).Should().BeTrue();
        janelas[1].Should().Be((janelas[0].De.AddDays(-7), janelas[0].Ate.AddDays(-7)));
    }

    [Fact]
    public async Task DashboardExtras_com_fuso_de_brasilia_termina_a_janela_agora()
    {
        var empresaId = Guid.NewGuid();

        await new GetDashboardExtrasUseCase(_repository)
            .ExecuteAsync(new GetDashboardExtrasCommand(empresaId, 30, null, 180));

        await _repository.Received(1).GetTopProdutosAsync(
            empresaId, Arg.Any<DateTime>(), Arg.Is<DateTime>(ate => EhAgora(ate)), 5, null);
    }
}
