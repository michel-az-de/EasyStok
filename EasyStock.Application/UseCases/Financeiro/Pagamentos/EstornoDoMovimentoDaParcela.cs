using EasyStock.Application.UseCases.Caixa;
using EasyStock.Domain.Entities.Financeiro;

namespace EasyStock.Application.UseCases.Financeiro.Pagamentos;

internal static class EstornoDoMovimentoDaParcela
{
    /// <summary>
    /// Marca como estornado o movimento que a baixa da parcela lançou no Caixa, sem compensatório. O que o fechamento
    /// já retratou fica intocado: a reversão fica só no razão (conta, parcela e pagamento). Chame dentro da transação
    /// que já tomou <c>TravarSaidasAsync</c>, senão o fechamento em curso escapa desta leitura (#378).
    /// </summary>
    public static async Task EstornarMovimentoDaParcelaAsync(this ICaixaRepository caixa, Guid empresaId,
        PagamentoParcela pagamento, Guid? usuarioId, string? usuarioNome, string motivo)
    {
        if (pagamento.MovimentoCaixaId is not { } movimentoId) return;
        var mov = await caixa.GetMovimentoAsync(empresaId, movimentoId);
        if (mov is null || mov.EstornadoEm is not null) return;
        if (await CaixaFechadoGuard.RetratadoAsync(caixa, empresaId, mov.DataMovimento, mov.LojaId)) return;
        mov.Estornar(usuarioId, usuarioNome, motivo);
        await caixa.UpdateMovimentoAsync(mov);
    }
}
