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

        // #3931/#3933: o painel mostra os primeiros PageSize, entao divide por cota. O a vencer garante ao menos
        // metade das vagas (um excesso de vencidos nao o esconde) e os vencidos ficam com o resto, na frente.
        // Sempre a primeira pagina: a cota nao se pagina.
        var n = cmd.PageSize;
        var hoje = HorarioBrasil.Hoje();
        var (aVencer, totalAVencer) = await itemEstoqueRepository.GetProximoVencimentoAsync(
            cmd.EmpresaId, diasEfetivos, 1, n, cmd.LojaId, incluirVencidos: false).ConfigureAwait(false);
        var (comVencidos, totalComVencidos) = await itemEstoqueRepository.GetProximoVencimentoAsync(
            cmd.EmpresaId, diasEfetivos, 1, n, cmd.LojaId, incluirVencidos: true).ConfigureAwait(false);

        var totalVencidos = totalComVencidos - totalAVencer;
        var vencidosTake = Math.Min(totalVencidos, n - Math.Min(totalAVencer, n / 2));
        var aVencerTake = Math.Min(totalAVencer, n - vencidosTake);
        var items = comVencidos.Where(i => i.ValidadeEm!.DiasAteVencimento(hoje) < 0).Take(vencidosTake)
            .Concat(aVencer.Take(aVencerTake)).ToList();
        var totalCount = totalVencidos + totalAVencer;

        stopwatch.Stop();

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
