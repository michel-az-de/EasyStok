using System.Diagnostics;
using EasyStock.Application.Configuration;

namespace EasyStock.Application.UseCases.Inteligencia.ProximoVencimento;

public class ObterProximoVencimentoUseCase(
    IItemEstoqueRepository itemEstoqueRepository,
    IConfiguracaoLojaRepository configuracaoRepository,
    IEasyStockConfiguracoes config,
    ILogger<ObterProximoVencimentoUseCase> logger)
{
    public async Task<(IEnumerable<ProximoVencimentoResult> Items, int Total)> ExecuteAsync(ObterProximoVencimentoCommand cmd)
    {
        UseCaseGuards.EnsureEmpresaId(cmd.EmpresaId);

        var stopwatch = Stopwatch.StartNew();

        var configuracao = cmd.LojaId.HasValue
            ? await configuracaoRepository.GetDaLojaAsync(cmd.EmpresaId, cmd.LojaId.Value).ConfigureAwait(false)
            : null;

        var diasEfetivos = cmd.Dias
            ?? configuracao?.DiasAlertaValidade
            ?? config.DiasAlertaVencimento;

        var (items, totalCount) = await itemEstoqueRepository.GetProximoVencimentoAsync(
            cmd.EmpresaId, diasEfetivos, cmd.Page, cmd.PageSize, cmd.LojaId, incluirVencidos: false).ConfigureAwait(false);

        stopwatch.Stop();

        var hoje = HorarioBrasil.Hoje();
        var resultados = items.Select(item => new ProximoVencimentoResult(
            item.Id,
            item.ProdutoId,
            item.Produto?.Nome ?? item.CodigoInterno,
            item.CodigoInterno,
            item.QuantidadeAtual.Value,
            item.ValidadeEm!.DataValidade,
            item.ValidadeEm.DiasAteVencimento(hoje),
            item.CustoUnitario.Valor)).ToList();

        logger.LogInformation(
            "Próximo vencimento obtido em {Ms}ms para empresa {EmpresaId} | "
            + "Dias: {Dias}, Loja: {LojaId}, Total: {Total}",
            stopwatch.ElapsedMilliseconds,
            cmd.EmpresaId,
            diasEfetivos,
            cmd.LojaId ?? Guid.Empty,
            totalCount);

        return (resultados, totalCount);
    }
}
