namespace EasyStock.Application.UseCases.Financeiro.Pagamentos;

/// <summary>#3759: a regra unica de "tirar do ar" a cobranca Pix da Efi de uma parcela (gerar de novo, limpar, ajustar a conta).</summary>
public static class CobrancaPixEfi
{
    /// <summary>
    /// Confere a cobranca e remove a ativa. Paga: recusa (UseCaseValidationException), o dinheiro ja entrou. Estado que a
    /// Efi nao confirmou: InvalidOperationException. O chamador decide se a falha barra ou so registra.
    /// </summary>
    public static async Task GarantirInativaAsync(IEfiPixService pix, string txid, CancellationToken ct)
    {
        var status = (await pix.ConsultarCobrancaAsync(txid, ct)).Status;
        switch (status)
        {
            case EfiCobrancaStatus.Concluida:
                throw new UseCaseValidationException(
                    "O Pix anterior desta parcela ja foi pago: aguarde a conciliacao em vez de gerar outro QR.");
            case EfiCobrancaStatus.Ativa:
                await pix.CancelarCobrancaAsync(txid, ct);
                break;
            case EfiCobrancaStatus.RemovidaPeloUsuario or EfiCobrancaStatus.RemovidaPeloPsp:
                break;
            default:
                throw new InvalidOperationException($"Efi nao confirmou o estado da cobranca {txid}.");
        }
    }
}

/// <summary>
/// #3759: remove na Efi, DEPOIS do commit, as cobrancas Pix de parcelas que o pedido deixou obsoletas (conta cancelada ou
/// parcela ajustada). A transacao do pedido nao espera o provedor; a falha so registra, com o txid, e nao desfaz a operacao.
/// </summary>
public sealed class RemocaoCobrancaPix(IEfiPixService pix, ILogger<RemocaoCobrancaPix> logger)
{
    public async Task RemoverAsync(IReadOnlyCollection<string> txids, CancellationToken ct)
    {
        foreach (var txid in txids)
        {
            try { await CobrancaPixEfi.GarantirInativaAsync(pix, txid, ct); }
            catch (UseCaseValidationException)
            {
                logger.LogWarning("Pix {Txid} de conta a receber ajustada pelo pedido ja foi pago: confira se a baixa entrou na conta.", txid);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) // o prazo do HttpClient chega como TaskCanceledException
            {
                logger.LogError(ex, "Pix {Txid} de conta a receber ajustada pelo pedido nao foi removido na Efi: remova na Efi, o QR segue pagavel.", txid);
            }
        }
    }
}
