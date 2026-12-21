using System.Diagnostics;
using EasyStock.Domain.Defaults;

namespace EasyStock.Application.UseCases.Inteligencia.ProjecaoRuptura;

/// <summary>
/// Projeção de ruptura por produto (#3931), do snapshot da fonte única de reposição (ADR-0039): saldo somado dos
/// lotes e velocidade de venda do produto, na empresa inteira (sem loja). Lê o snapshot inteiro, sem o filtro de
/// elegibilidade da reposição: o produto acima do mínimo que acaba em poucos dias também entra. Ordena pelo que
/// acaba primeiro e só então pagina.
/// </summary>
public class CalcularProjecaoRupturaUseCase(
    IAnalyticsRepository analyticsRepository,
    ILogger<CalcularProjecaoRupturaUseCase> logger)
{
    private const int DiasHistorico = 30; // janela da velocidade, a mesma da reposição

    public async Task<(IEnumerable<ProjecaoRupturaResult> Items, int Total)> ExecuteAsync(CalcularProjecaoRupturaCommand cmd)
    {
        UseCaseGuards.EnsureEmpresaId(cmd.EmpresaId);

        var stopwatch = Stopwatch.StartNew();
        var agora = DateTime.UtcNow;

        var snapshot = await analyticsRepository.GetSnapshotReposicaoAsync(
            cmd.EmpresaId, null, DiasHistorico, OperacionalDefaults.LeadTimePadraoDias, null, null).ConfigureAwait(false);

        var produtos = snapshot
            .Where(p => p.QuantidadeVigente > 0m)
            .Select(p => (p.ProdutoId, p.Nome, p.QuantidadeVigente, p.VelocidadeMediaDia,
                DiasAteRuptura: p.VelocidadeMediaDia > 0m ? (int?)Math.Floor(p.QuantidadeVigente / p.VelocidadeMediaDia) : null))
            .ToList();

        var pagina = produtos
            .OrderBy(p => p.DiasAteRuptura ?? int.MaxValue)
            .ThenBy(p => p.Nome, StringComparer.OrdinalIgnoreCase)
            .Skip((cmd.Page - 1) * cmd.PageSize)
            .Take(cmd.PageSize)
            .Select(p => new ProjecaoRupturaResult(
                Guid.Empty, // a projeção é do produto, que soma vários lotes: não há lote de referência
                p.ProdutoId,
                p.Nome,
                null,
                p.QuantidadeVigente,
                Math.Round(p.VelocidadeMediaDia, 2),
                p.DiasAteRuptura,
                p.DiasAteRuptura.HasValue ? agora.AddDays(p.DiasAteRuptura.Value) : null))
            .ToList();

        logger.LogInformation(
            "Projeção de ruptura calculada em {Ms}ms para {Count} produtos da empresa {EmpresaId}",
            stopwatch.ElapsedMilliseconds, produtos.Count, cmd.EmpresaId);

        return (pagina, produtos.Count);
    }
}
