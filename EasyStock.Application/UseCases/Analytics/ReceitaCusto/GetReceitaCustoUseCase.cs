namespace EasyStock.Application.UseCases.Analytics.ReceitaCusto;

public class GetReceitaCustoUseCase(IAnalyticsRepository analyticsRepository)
{
    public async Task<IReadOnlyList<ReceitaCustoDia>> ExecuteAsync(GetReceitaCustoCommand cmd)
    {
        UseCaseGuards.EnsureEmpresaId(cmd.EmpresaId);

        // Janela em instantes UTC, a mesma dos KPIs (#3792); o fuso (tz) só agrupa no repositório (#2561).
        var (de, ate) = HorarioBrasil.JanelaUltimosDiasUtc(cmd.PeriodoDias);

        return await analyticsRepository.GetReceitaCustoSerieAsync(cmd.EmpresaId, de, ate, cmd.LojaId, cmd.TimezoneOffsetMinutes);
    }
}
