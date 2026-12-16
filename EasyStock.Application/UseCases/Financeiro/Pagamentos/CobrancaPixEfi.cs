using System.Security.Cryptography;
using System.Text;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Services.Notifications;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Financeiro;
using Microsoft.Extensions.Options;

namespace EasyStock.Application.UseCases.Financeiro.Pagamentos;

/// <summary>#3759: a regra unica de "tirar do ar" a cobranca Pix da Efi de uma parcela (gerar de novo, limpar, ajustar a conta).</summary>
public static class CobrancaPixEfi
{
    /// <summary>#3784: vale para gerar outro QR e para limpar o Pix; o recebimento entra pela conciliação.</summary>
    public const string MensagemJaPago = "O Pix desta parcela já foi pago na Efí: aguarde a conciliação registrar o recebimento.";

    /// <summary>
    /// #3833: o txid da parcela ja virou pagamento (qualquer status, inclusive estornado; o estorno mantem o txid na parcela).
    /// A cobranca dele esta encerrada na Efi: nao se consulta nem se devolve o QR, e o gerar/limpar seguem.
    /// </summary>
    public static bool TxidJaEncerradoNaParcela(ParcelaReceber parcela) =>
        !string.IsNullOrWhiteSpace(parcela.EfiTxid) &&
        parcela.Pagamentos.Any(p => p.GatewayProvedor == "EfiPix" && p.GatewayTransactionId == parcela.EfiTxid);

    /// <summary>
    /// Confere a cobranca e remove a ativa. Paga: recusa (UseCaseValidationException), o dinheiro ja entrou. Estado que a
    /// Efi nao confirmou: InvalidOperationException. O chamador decide se a falha barra ou so registra.
    /// </summary>
    public static async Task GarantirInativaAsync(IEfiPixService pix, string txid, CancellationToken ct, ILogger? logger = null)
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
            case EfiCobrancaStatus.NaoEncontrada:
                // #3833: a Efi nao conhece o txid (404): nao ha o que cancelar. Vale tambem para a remocao pos-commit.
                logger?.LogWarning("Efi nao encontrou a cobranca Pix {Txid} (404); tratada como inativa.", txid);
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
            try { await CobrancaPixEfi.GarantirInativaAsync(pix, cobranca.Txid, CancellationToken.None, logger); }
            catch (UseCaseValidationException)
            {
                logger.LogWarning("Pix {Txid} de conta a receber ajustada pelo pedido ja foi pago: o valor nao entrou em parcela.", cobranca.Txid);
                await AvisarAsync(cobranca, "pago-" + SufixoDoTxid(cobranca.Txid),
                    titulo: "Pix pago sem registro",
                    resumoCurto: "Um Pix foi pago depois de sair da conta a receber",
                    texto: $"O Pix {cobranca.Txid} já estava pago na Efí quando a conta a receber foi ajustada pelo pedido, e o valor "
                        + "não entrou em parcela nenhuma. Confira o extrato da Efí e registre ou devolva o valor.");
            }
            catch (Exception ex) // o prazo do HttpClient chega como TaskCanceledException
            {
                logger.LogError(ex, "Pix {Txid} de conta a receber ajustada pelo pedido nao foi removido na Efi: remova na Efi, o QR segue pagavel.", cobranca.Txid);
                // #3784: pago depois, o webhook nao acha parcela com esse txid; a operacao fica sabendo agora, com o txid.
                await AvisarAsync(cobranca, "aberto-" + SufixoDoTxid(cobranca.Txid),
                    titulo: "Pix não cancelado na Efí",
                    resumoCurto: "Um Pix fora da conta a receber segue pagável",
                    texto: $"O Pix {cobranca.Txid} saiu da conta a receber quando ela foi ajustada pelo pedido, mas a Efí não confirmou o "
                        + "cancelamento e o QR segue pagável. Cancele na Efí; se já foi pago, registre ou devolva o valor.");
            }
        }
    }

    /// <summary>O sufixo leva o hash do txid: dois Pix da mesma parcela, ou os dois avisos do mesmo Pix, nao se suprimem.</summary>
    private async Task AvisarAsync(CobrancaPixObsoleta cobranca, string sufixo, string titulo, string resumoCurto, string texto)
    {
        try
        {
            if (await AlertaOperacaoEvento.EnfileirarAsync(notificador, eventos, prazos.Value, CodigosAviso.PixPagoSemRegistro,
                    cobranca.EmpresaId, cobranca.ParcelaId, titulo, resumoCurto, texto, CancellationToken.None, sufixo: sufixo))
                await uow.CommitAsync();
        }
        catch (Exception ex)
        {
            uow.DescartarAlteracoesPendentes(); // o aviso que nao gravou nao fica rastreado para outro commit
            logger.LogError(ex, "Pix {Txid} fora da conta a receber: o aviso a operacao nao foi gravado.", cobranca.Txid);
        }
    }

    /// <summary>A correlacao do aviso tem ate 64 caracteres e o txid da Efi chega a 35: doze hexadecimais do hash bastam.</summary>
    private static string SufixoDoTxid(string txid) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(txid)))[..12].ToLowerInvariant();
}
