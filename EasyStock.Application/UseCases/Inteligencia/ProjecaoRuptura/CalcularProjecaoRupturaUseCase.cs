using System.Diagnostics;
using EasyStock.Application.UseCases.Analytics.Reposicao;

namespace EasyStock.Application.UseCases.Inteligencia.ProjecaoRuptura;

/// <summary>
/// Projeção de ruptura por produto (#3931), da fonte única de reposição (ADR-0039): saldo somado dos lotes e
/// velocidade de venda do produto, na empresa inteira (sem loja). Ordena pelo que acaba primeiro e só então pagina.
/// </summary>
public class CalcularProjecaoRupturaUseCase(
    ObterReposicaoUseCase obterReposicao,
    ILogger<CalcularProjecaoRupturaUseCase> logger)
{
    public async Task<(IEnumerable<ProjecaoRupturaResult> Items, int Total)> ExecuteAsync(CalcularProjecaoRupturaCommand cmd)
    {
        UseCaseGuards.EnsureEmpresaId(cmd.EmpresaId);

        var stopwatch = Stopwatch.StartNew();
        var agora = DateTime.UtcNow;

        var produtos = await obterReposicao.ExecuteAsync(new ObterReposicaoCommand(cmd.EmpresaId)).ConfigureAwait(false);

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
