using System.Diagnostics;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.UseCases.Inteligencia.Board;

public class GetBoardUseCase(
    IMovimentacaoEstoqueRepository movimentacaoRepository,
    IItemEstoqueRepository itemEstoqueRepository,
    ILogger<GetBoardUseCase> logger)
{
    public async Task<GetBoardResult> ExecuteAsync(GetBoardCommand cmd)
    {
        UseCaseGuards.EnsureEmpresaId(cmd.EmpresaId);

        var stopwatch = Stopwatch.StartNew();

        var ate = DateTime.UtcNow;
        var de = ate.AddDays(-cmd.Periodo);

        // Uma por vez: os dois repositórios usam o mesmo DbContext, que recusa consultas simultâneas (#3916).
        var taxaDiaria = await movimentacaoRepository.GetTaxaSaidaDiariaAsync(cmd.EmpresaId, null, de, ate).ConfigureAwait(false);
        var resumoEstoque = await itemEstoqueRepository.GetResumoEstoqueAsync(cmd.EmpresaId).ConfigureAwait(false);

        stopwatch.Stop();

        var projecaoVendas = Math.Round(taxaDiaria * cmd.Periodo, 0);
        var projecaoReceita = Dinheiro.Arredondar(taxaDiaria * cmd.Periodo * resumoEstoque.TicketMedioSugerido);

        logger.LogInformation(
            "Board retrieved in {Ms}ms for empresa {EmpresaId} | "
            + "Estoque: {Quantidade} un, "
            + "Média: {TaxaDiaria}/dia, "
            + "Projeção {Periodo}d: {ProjecaoVendas} un, R${ProjecaoReceita}",
            stopwatch.ElapsedMilliseconds,
            cmd.EmpresaId,
            resumoEstoque.QuantidadeEmEstoque,
            Math.Round(taxaDiaria, 2),
            cmd.Periodo,
            projecaoVendas,
            projecaoReceita);

        return new GetBoardResult(
            cmd.EmpresaId,
            cmd.Periodo,
            resumoEstoque.QuantidadeEmEstoque,
            Dinheiro.Arredondar(resumoEstoque.ValorTotalEstoque),
            Math.Round(taxaDiaria, 2),
            projecaoVendas,
            projecaoReceita);
    }
}
