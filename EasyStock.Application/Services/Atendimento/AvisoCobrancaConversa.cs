using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// Avisos da cobrança do pedido na conversa de origem (S11): link novo depois da expiração, link da
/// troca de forma e cancelamento por falta de pagamento. Sai pela porta do canal da conversa
/// (<see cref="ResolvedorCanal"/>, S34) e fica gravado como <c>Mensagem(Saida, Sistema)</c>.
///
/// <para>
/// Best-effort: conversa encerrada, fora da janela de atendimento ou falha do canal não derruba a
/// operação de cobrança (que já foi gravada) e devolve <c>false</c>. Com a conversa aberta, o aviso que não
/// saiu fica gravado como mensagem com falha (#1724): aparece no console e segue a regra de reenvio das
/// demais mensagens, em vez de sumir no log. Aviso transacional: não depende de consentimento de marketing (S38).
/// </para>
/// </summary>
public sealed class AvisoCobrancaConversa(
    IConversaRepository conversaRepository,
    ResolvedorCanal resolvedorCanal,
    IUnitOfWork unitOfWork,
    ILogger<AvisoCobrancaConversa> logger,
    IOperacaoEventPublisher? eventos = null)
{
    public static string TextoNovoLink(string link) =>
        $"O link de pagamento anterior expirou. Aqui está um novo, válido por 30 minutos (Pix ou cartão, como preferir): {link}";

    /// <summary>
    /// #2233: Pix direto para a chave da loja. <paramref name="restanteNaEntrega"/> maior que zero é a encomenda que paga
    /// o sinal agora. O texto leva a chave dentro do copia e cola: nunca vai para log.
    /// </summary>
    public static string TextoPixDireto(decimal valorDoPix, decimal restanteNaEntrega, string copiaCola, string nomeRecebedor) =>
        (restanteNaEntrega > 0m
            ? $"Sinal de {valorDoPix.ToString("C", Cultura.PtBr)} pelo Pix para {nomeRecebedor}. Restante na entrega: {restanteNaEntrega.ToString("C", Cultura.PtBr)}."
            : $"Pagamento de {valorDoPix.ToString("C", Cultura.PtBr)} pelo Pix para {nomeRecebedor}.")
        + $" Copie o código abaixo no app do seu banco (Pix copia e cola). Assim que a equipe conferir, confirmamos por aqui.\n\n{copiaCola}";

    public static string TextoLinkTrocado(string link) =>
        $"Aqui está o link para pagar seu pedido, válido por 30 minutos (Pix ou cartão, como preferir): {link}";

    /// <summary>S32: o Mercado Pago recusou o pagamento; o mesmo link continua valendo.</summary>
    public static string TextoPagamentoRecusado(string? link) => link is null
        ? "O pagamento não foi aprovado. Você pode tentar de novo com outro cartão ou pelo Pix."
        : $"O pagamento não foi aprovado. Você pode tentar de novo com outro cartão ou pelo Pix, no mesmo link: {link}";

    /// <summary>O pagamento chegou depois do cancelamento e foi devolvido automaticamente.</summary>
    public const string TextoPagamentoTardioEstornado =
        "Recebemos seu pagamento, mas o pedido já tinha sido cancelado. " +
        "Já devolvemos o valor pelo Mercado Pago. Se ainda quiser, é só pedir de novo por aqui.";

    /// <summary>#1289: segundo pagamento do mesmo pedido, devolvido automaticamente.</summary>
    public const string TextoPagamentoDuplicadoEstornado =
        "Recebemos um segundo pagamento para o mesmo pedido e já devolvemos esse valor pelo Mercado Pago. " +
        "Seu pedido segue normalmente.";

    /// <summary>#1289: a dona recusou o pedido já pago; o valor foi devolvido na hora.</summary>
    public static string TextoPedidoRecusadoEstornado(string? mensagemDaLoja) =>
        "Não vamos conseguir atender seu pedido desta vez e já devolvemos o valor pelo Mercado Pago." +
        (string.IsNullOrWhiteSpace(mensagemDaLoja) ? string.Empty : $" {mensagemDaLoja.Trim()}");

    /// <summary>#4072: o código é o de 8 letras, o mesmo que o cliente viu no site ao fechar o pedido.</summary>
    public static string TextoPedidoCancelado(Guid pedidoId) =>
        $"Seu pedido #{CodigoCurto.De(pedidoId)} foi cancelado porque o pagamento não foi confirmado a tempo. Se ainda quiser, é só pedir de novo por aqui.";

    /// <summary>#1717-3: o link venceu de novo; o pedido fica guardado e a atendente manda outro link ou combina o pagamento.</summary>
    public const string TextoLinkVencidoAguardandoAtendente =
        "O link de pagamento venceu de novo, mas seu pedido continua guardado. Em instantes alguém da equipe te manda um novo link ou combina o pagamento por aqui.";

    /// <param name="enviadaPorUsuarioId">
    /// #1991-7: quem disparou pelo console (resumo do pedido, link trocado). A mensagem é dele (autor humano e
    /// <c>EnviadaPorUsuarioId</c>), não automática; nulo para o que o sistema manda sozinho (expiração, webhook).
    /// </param>
    /// <param name="mesmoEncerrada">#4072: aviso de dinheiro devolvido sai também com a conversa encerrada, que continua assim.</param>
    public async Task<bool> EnviarAsync(Guid empresaId, Guid conversaId, string texto, DateTime agora, CancellationToken ct = default,
        Guid? enviadaPorUsuarioId = null, bool mesmoEncerrada = false)
    {
        try
        {
            var conversa = await conversaRepository.ObterPorIdAsync(empresaId, conversaId, ct);
            if (conversa is null || (!conversa.EstaAberta && !mesmoEncerrada))
            {
                logger.LogInformation(
                    "Aviso de cobranca nao enviado conversaId={ConversaId}: conversa ausente ou encerrada",
                    conversaId);
                return false;
            }
            if (!conversa.DentroDaJanela(agora))
            {
                await RegistrarFalhaAsync(conversa, texto, "Fora da janela de 24 h: o aviso não foi enviado.",
                    TipoFalhaEnvio.Permanente, agora, enviadaPorUsuarioId, ct);
                return false;
            }

            string externoId;
            try
            {
                externoId = await resolvedorCanal.Obter(conversa.Canal).EnviarTextoAsync(conversa.ContatoIdExterno, texto, ct);
            }
            // #4072: o tempo esgotado do canal chega como cancelamento sem ninguém ter cancelado; é envio que falhou.
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Falha ao enviar aviso de cobranca conversaId={ConversaId}", conversaId);
                // #1765-11: grava o código estável (o console traduz); o texto do provedor fica no log acima.
                await RegistrarFalhaAsync(conversa, texto, ClassificadorFalhaEnvio.Motivo(ex), ClassificadorFalhaEnvio.Classificar(ex), agora, enviadaPorUsuarioId, ct);
                return false;
            }

            var mensagem = Assinada(Mensagem.Saida(empresaId, conversa.Id, AutorDe(enviadaPorUsuarioId), agora,
                TipoConteudoMensagem.Texto, texto, externoId), enviadaPorUsuarioId);
            // #3815: grava depois do envio, com a conversa travada; o eco que chegou antes completa a linha.
            // Já saiu: cancelar a requisição não pode descartar o registro.
            await unitOfWork.GravarSaidasAposEnvioAsync(conversaRepository, conversa, [mensagem], agora, CancellationToken.None, eventos: eventos);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Falha ao enviar aviso de cobranca conversaId={ConversaId}", conversaId);
            return false;
        }
    }

    internal static AutorMensagem AutorDe(Guid? usuarioId) => usuarioId is null ? AutorMensagem.Sistema : AutorMensagem.Dona;

    internal static Mensagem Assinada(Mensagem mensagem, Guid? usuarioId)
    {
        if (usuarioId is { } quem) mensagem.RegistrarEnviadaPor(quem);
        return mensagem;
    }

    private async Task RegistrarFalhaAsync(Conversa conversa, string texto, string erro, TipoFalhaEnvio tipo, DateTime agora,
        Guid? enviadaPorUsuarioId, CancellationToken ct)
    {
        var falhou = Assinada(Mensagem.Saida(conversa.EmpresaId, conversa.Id, AutorDe(enviadaPorUsuarioId), agora,
            TipoConteudoMensagem.Texto, texto), enviadaPorUsuarioId);
        // #1933: o reenvio automático repetiria o aviso sem conferir pedido nem cobrança (link vencido, pedido já pago).
        falhou.RegistrarFalhaEnvio(erro, tipo, agora, reenvioAutomatico: false);
        await conversaRepository.AddMensagemAsync(falhou, ct);
        await unitOfWork.CommitAsync();
    }
}
