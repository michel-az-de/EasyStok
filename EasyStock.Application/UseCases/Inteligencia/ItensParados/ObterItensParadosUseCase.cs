using System.Diagnostics;
using EasyStock.Application.Configuration;

namespace EasyStock.Application.UseCases.Inteligencia.ItensParados;

public class ObterItensParadosUseCase(
    IItemEstoqueRepository itemEstoqueRepository,
    IConfiguracaoLojaRepository configuracaoRepository,
    IEasyStockConfiguracoes config,
    ILogger<ObterItensParadosUseCase> logger)
{
    public async Task<(IEnumerable<ItensParadosResult> Items, int Total)> ExecuteAsync(ObterItensParadosCommand cmd)
    {
        UseCaseGuards.EnsureEmpresaId(cmd.EmpresaId);

        var stopwatch = Stopwatch.StartNew();

        var configuracao = cmd.LojaId.HasValue
            ? await configuracaoRepository.GetDaLojaAsync(cmd.EmpresaId, cmd.LojaId.Value).ConfigureAwait(false)
            : null;

        var diasEfetivos = cmd.DiasSemMovimento
            ?? configuracao?.DiasAlertaParado
            ?? config.DiasItemParado;

        var (items, totalCount) = await itemEstoqueRepository.GetItensParadosAsync(
            cmd.EmpresaId, diasEfetivos, cmd.Page, cmd.PageSize, cmd.LojaId).ConfigureAwait(false);

        stopwatch.Stop();

        var agora = DateTime.UtcNow;
        var resultados = items.Select(item =>
        {
            // Lote que nunca se moveu está parado desde a entrada, o mesmo critério da consulta.
            var paradoDesde = item.UltimaMovimentacaoEm ?? item.EntradaEm;
            return new ItensParadosResult(
                item.Id,
                item.ProdutoId,
                item.Produto?.Nome ?? item.CodigoInterno,
                item.CodigoInterno,
                item.QuantidadeAtual.Value,
                paradoDesde,
                (int)(agora - paradoDesde).TotalDays,
                item.CustoUnitario.Valor);
        }).ToList();

        logger.LogInformation(
            "Itens parados obtidos em {Ms}ms para empresa {EmpresaId} | "
            + "Dias: {Dias}, Loja: {LojaId}, Total: {Total}",
            stopwatch.ElapsedMilliseconds,
            cmd.EmpresaId,
            diasEfetivos,
            cmd.LojaId ?? Guid.Empty,
            totalCount);

        return (resultados, totalCount);
    }
}
