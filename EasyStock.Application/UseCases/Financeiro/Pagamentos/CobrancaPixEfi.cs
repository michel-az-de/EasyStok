using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Services.Notifications;
using EasyStock.Domain.Entities.Atendimento;
using Microsoft.Extensions.Options;

namespace EasyStock.Application.UseCases.Financeiro.Pagamentos;

/// <summary>#3759: a regra unica de "tirar do ar" a cobranca Pix da Efi de uma parcela (gerar de novo, limpar, ajustar a conta).</summary>
public static class CobrancaPixEfi
{
    /// <summary>#3784: vale para gerar outro QR e para limpar o Pix; o recebimento entra pela conciliação.</summary>
    public const string MensagemJaPago = "O Pix desta parcela já foi pago na Efí: aguarde a conciliação registrar o recebimento.";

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
                throw new UseCaseValidationException(MensagemJaPago);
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

/// <summary>#3784: cobrança Pix que a operação tirou de uma parcela, com o dono, para o aviso de pago sem registro.</summary>
public sealed record CobrancaPixObsoleta(Guid EmpresaId, Guid ParcelaId, string Txid);

/// <summary>
/// #3759: remove na Efi, DEPOIS do commit, as cobrancas Pix de parcelas que o pedido deixou obsoletas (conta cancelada ou
/// parcela ajustada). A transacao do pedido nao espera o provedor; a falha so registra, com o txid, e nao desfaz a operacao.
/// #3784: vai até o fim sem o token da requisição (o prazo é o do HttpClient). A cobrança que a Efí já recebeu vira aviso à
/// operação: a parcela perdeu o txid, então a conciliação não acha onde lançar o dinheiro.
/// </summary>
public sealed class RemocaoCobrancaPix(
    IEfiPixService pix, INotificadorService notificador, IEventoNotificacaoRepository eventos, IOptions<PrazosOptions> prazos,
    IUnitOfWork uow, ILogger<RemocaoCobrancaPix> logger)
{
    public async Task RemoverAsync(IReadOnlyCollection<CobrancaPixObsoleta> cobrancas)
    {
        foreach (var cobranca in cobrancas)
        {
            try { await CobrancaPixEfi.GarantirInativaAsync(pix, cobranca.Txid, CancellationToken.None); }
            catch (UseCaseValidationException)
            {
                logger.LogWarning("Pix {Txid} de conta a receber ajustada pelo pedido ja foi pago: o valor nao entrou em parcela.", cobranca.Txid);
                await AvisarPagoSemRegistroAsync(cobranca);
            }
            catch (Exception ex) // o prazo do HttpClient chega como TaskCanceledException
            {
                logger.LogError(ex, "Pix {Txid} de conta a receber ajustada pelo pedido nao foi removido na Efi: remova na Efi, o QR segue pagavel.", cobranca.Txid);
            }
        }
    }

    private async Task AvisarPagoSemRegistroAsync(CobrancaPixObsoleta cobranca)
    {
        try
        {
            if (await AlertaOperacaoEvento.EnfileirarAsync(notificador, eventos, prazos.Value, CodigosAviso.PixPagoSemRegistro,
                    cobranca.EmpresaId, cobranca.ParcelaId,
                    titulo: "Pix pago sem registro",
                    resumoCurto: "Um Pix foi pago depois de sair da conta a receber",
                    texto: $"O Pix {cobranca.Txid} já estava pago na Efí quando a conta a receber foi ajustada pelo pedido, e o valor "
                        + "não entrou em parcela nenhuma. Confira o extrato da Efí e registre ou devolva o valor.",
                    CancellationToken.None))
                await uow.CommitAsync();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Pix {Txid} pago sem registro: o aviso a operacao nao foi gravado.", cobranca.Txid);
        }
    }
}
