using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Pdf;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Ports.Output.Storage;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;
using Microsoft.Extensions.Configuration;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>O fato do pedido que dispara o canhoto em imagem (#2937) ou o comprovante em PDF (#2962).</summary>
public enum GatilhoCanhoto
{
    /// <summary><c>pedido.pago</c>: o pedido ficou quitado. A imagem leva o selo "Pago".</summary>
    Pagamento = 1,

    /// <summary><c>pedido.mudou_status</c> para "Preparando": só para quem paga na entrega, ou já quitou sem receber.</summary>
    EmPreparo = 2,
}

/// <summary>
/// #2937: canhoto do pedido em imagem, mandado à cliente uma vez por pedido. Sai no pagamento, com "Pago"; pedido
/// com cobrança na entrega recebe ao entrar em preparo, sem o selo. Só dentro da janela de 24 h do WhatsApp: fora
/// dela nada sai e nada é marcado, e a cliente segue com o aviso em texto.
///
/// <para>
/// O envio é direto, sem a fila de notificações. Por isso o marco <see cref="Marco"/> é gravado e commitado logo
/// depois do envio que deu certo: a falha de outro handler do mesmo evento não repete a imagem. Falha de envio
/// não sobe ao outbox, para não repetir os outros avisos do evento.
/// </para>
/// </summary>
public sealed class CanhotoPedidoCliente(
    IPedidoRepository pedidos,
    IClienteRepository clientes,
    IConversaRepository conversas,
    ICobrancaPedidoRepository cobrancas,
    IStorefrontRepository storefronts,
    IConfiguracaoAtendimentoRepository configuracoes,
    PoliticaEnvioCliente politica,
    IWhatsAppCloudClient cloudClient,
    IConfiguration configuration,
    IUnitOfWork unitOfWork,
    TimeProvider relogio,
    ITenantContextAccessor tenant,
    ILogger<CanhotoPedidoCliente> logger,
    IRenderizadorResumoPedido? renderizador = null,
    IFileStorage? armazenamento = null,
    EasyStock.Application.UseCases.Atendimento.Entregas.ConfiguracaoLogistica? logistica = null,
    PublicadorDocumentoPedido? documentos = null,
    IOperacaoEventPublisher? eventos = null)
{
    /// <summary>Tipo do <see cref="PedidoEvento"/> que registra o envio; um por pedido.</summary>
    public const string Marco = "canhoto_enviado";

    public static string Legenda(Guid pedidoId) => $"Canhoto do pedido {ResumoPedidoAtendimento.Codigo(pedidoId)}.";

    /// <summary>#2962: o PDF "Pago" que substitui a imagem no pagamento.</summary>
    public static string LegendaComprovante(Guid pedidoId) => $"Comprovante do pedido {ResumoPedidoAtendimento.Codigo(pedidoId)}.";

    /// <summary>Envia o canhoto se couber. Retorna se a imagem saiu. Nunca lança por regra ou por falha do canal.</summary>
    public async Task<bool> EnviarAsync(
        Guid empresaId, Guid pedidoId, GatilhoCanhoto gatilho, Guid? conversaId, CancellationToken ct)
    {
        try
        {
            return await DecidirEEnviarAsync(empresaId, pedidoId, gatilho, conversaId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Falha de leitura antes do envio: o canhoto não pode derrubar os outros avisos do evento.
            logger.LogError(ex, "Canhoto do pedido {PedidoId} não foi avaliado", pedidoId);
            unitOfWork.DescartarAlteracoesPendentes();
            return false;
        }
    }

    private async Task<bool> DecidirEEnviarAsync(
        Guid empresaId, Guid pedidoId, GatilhoCanhoto gatilho, Guid? conversaId, CancellationToken ct)
    {
        var temImagem = renderizador is not null && armazenamento is not null;
        if (!temImagem && documentos is null) return false;
        if (logistica is not null && logistica.EmpresaDemonstracaoId != Guid.Empty && empresaId == logistica.EmpresaDemonstracaoId)
            return false;
        // O dispatcher de integração roda sem claim JWT: sem o tenant, o filtro global e a RLS zeram a busca.
        tenant.SetCurrentTenant(empresaId);

        var pedido = await pedidos.GetByIdWithDetailsAsync(empresaId, pedidoId);
        if (pedido is null || pedido.EmpresaId != empresaId || !GatilhoValeParaOStatus(gatilho, pedido.StatusEnum)) return false;
        if (pedido.StatusEnum == StatusPedido.Entregue && !await QuitadoPelaContaAsync(pedido.Id)) return false;
        if (await pedidos.ExisteEventoAsync(empresaId, pedidoId, Marco, ct)) return false;
        if (await PagoAsync(pedido, gatilho, ct) is not { } pago) return false;

        var cliente = pedido.ClienteId is { } clienteId ? await clientes.GetByIdAsync(empresaId, clienteId) : null;
        if (cliente is null || cliente.EmpresaId != empresaId || cliente.Bloqueado) return false;
        // O aviso de preparo respeita quem desligou os avisos (S24); a confirmação do pagamento sai sempre.
        if (gatilho == GatilhoCanhoto.EmPreparo && !cliente.AvisosStatusAtivos) return false;
        if (!await politica.PodeEnviarAsync(empresaId, cliente.Id, CanalConversa.WhatsApp, FinalidadeContato.Transacional, ct))
            return false;

        var agora = relogio.GetUtcNow().UtcDateTime;
        var conversa = await ConversaAsync(empresaId, pedido, cliente.Id, conversaId, ct);
        if (conversa is null || conversa.Canal != CanalConversa.WhatsApp || !conversa.DentroDaJanela(agora))
        {
            logger.LogInformation("Canhoto do pedido {PedidoId} não enviado: sem conversa de WhatsApp na janela", pedidoId);
            return false;
        }

        var storefront = await storefronts.GetByEmpresaAsync(empresaId, ct);
        var fecho = (await configuracoes.GetOrDefaultAsync(empresaId)).FraseFechoCanhoto;
        var resumo = ResumoPedidoAtendimento.Montar(pedido, storefront?.TituloPublico, pago, fecho);
        var legenda = Legenda(pedido.Id);
        var tipo = TipoConteudoMensagem.Imagem;

        EnvioWhatsAppResult? envio = null;
        try
        {
            // #2962: no pagamento sai o comprovante em PDF (link assinado); falhou, a imagem de antes ainda cobre.
            if (pago && documentos is not null && PublicadorDocumentoPedido.PdfLigado(configuration))
            {
                try
                {
                    var comprovante = await documentos.PublicarComprovanteAsync(empresaId, resumo, agora, ct);
                    legenda = LegendaComprovante(pedido.Id);
                    envio = await cloudClient.EnviarDocumentoAsync(
                        conversa.ContatoIdExterno, comprovante.Url, comprovante.NomeArquivo, legenda, ct);
                    tipo = TipoConteudoMensagem.Documento;
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or TimeoutException))
                {
                    logger.LogWarning(ex, "Comprovante em PDF do pedido {PedidoId} não saiu; segue a imagem", pedidoId);
                    legenda = Legenda(pedido.Id);
                }
            }

            if (envio is null)
            {
                if (!temImagem) return false;
                var imagem = await renderizador!.RenderizarAsync(resumo, ct);
                // Nome aleatório em atendimento/*: a URL é pública porque o WhatsApp baixa a mídia por ela.
                var salvo = await armazenamento!.UploadAsync(new FileUploadRequest(
                    $"atendimento/resumos/{empresaId:N}", $"{Guid.NewGuid():D}.{imagem.Extensao}",
                    imagem.ContentType, imagem.Conteudo), ct);
                var url = MidiaPublica.Url(salvo.Url, configuration)
                    ?? throw new InvalidOperationException("O canhoto não ficou em URL HTTPS pública.");
                envio = await cloudClient.EnviarImagemAsync(conversa.ContatoIdExterno, url, legenda, ct);
            }
        }
        catch (TimeoutException ex)
        {
            // Envio incerto: a imagem pode ter saído. Marca o pedido para o outro gatilho não mandar a segunda.
            logger.LogWarning(ex, "Canhoto do pedido {PedidoId} com envio incerto: não será repetido", pedidoId);
            await MarcarAsync(pedido.Id, agora, "Canhoto em imagem com envio incerto (o canal não respondeu a tempo).", CancellationToken.None);
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Canhoto do pedido {PedidoId} não chegou à cliente", pedidoId);
            return false;
        }

        await MarcarAsync(pedido.Id, agora,
            tipo == TipoConteudoMensagem.Documento ? "Comprovante em PDF enviado à cliente, com o selo de pago."
                : pago ? "Canhoto em imagem enviado à cliente, com o selo de pago." : "Canhoto em imagem enviado à cliente.",
            // O canhoto já saiu: cancelar a requisição não pode descartar o registro.
            CancellationToken.None, conversa, Mensagem.Saida(empresaId, conversa.Id, AutorMensagem.Sistema, agora, tipo, legenda, envio.Wamid));
        return true;
    }

    /// <summary>
    /// Grava e commita o marco na hora, sozinho, antes da saída (#2280, #3838): se a gravação da saída falhar, o marco fica e o
    /// outro gatilho não manda o canhoto de novo. Não lança: a imagem já pode ter saído. A saída vai depois, com a conversa
    /// travada e o eco que chegou antes completado (#3815).
    /// </summary>
    private async Task MarcarAsync(Guid pedidoId, DateTime agora, string detalhes, CancellationToken ct,
        Conversa? conversa = null, Mensagem? saida = null)
    {
        try
        {
            await pedidos.AddEventoAsync(new PedidoEvento
            {
                Id = Guid.NewGuid(), PedidoId = pedidoId, Tipo = Marco, OcorridoEm = agora, Origem = "sistema", Detalhes = detalhes,
            });
            await unitOfWork.CommitAsync();
        }
        catch (Exception ex)
        {
            // A imagem já saiu: lançar faria o outbox repetir o evento e mandar a segunda.
            logger.LogError(ex, "Canhoto do pedido {PedidoId} enviado, mas o marco não foi gravado", pedidoId);
            unitOfWork.DescartarAlteracoesPendentes();
        }

        if (conversa is null || saida is null) return;
        try
        {
            await unitOfWork.GravarSaidasAposEnvioAsync(conversas, conversa, [saida], agora, ct, eventos: eventos);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Canhoto do pedido {PedidoId} enviado e marcado, mas a mensagem não foi gravada na conversa", pedidoId);
            unitOfWork.DescartarAlteracoesPendentes();
        }
    }

    /// <summary>
    /// #4044: o fiado é quitado pela baixa da conta depois da entrega, e o "Pago" ainda sai (só por esse caminho, ver
    /// <see cref="QuitadoPelaContaAsync"/>). Cancelado nunca recebe; o preparo não vale para pedido já finalizado.
    /// </summary>
    private static bool GatilhoValeParaOStatus(GatilhoCanhoto gatilho, StatusPedido status) =>
        gatilho == GatilhoCanhoto.Pagamento
            ? status != StatusPedido.Cancelado
            : !PedidoStateMachine.EstaFinalizado(status);

    /// <summary>
    /// #4044: no pedido entregue, o "Pago" só sai quando foi a baixa da conta a receber que o quitou. Pago na entrega,
    /// pelo Mercado Pago ou à mão, a cliente já recebeu a comida e não recebe canhoto depois.
    /// </summary>
    private async Task<bool> QuitadoPelaContaAsync(Guid pedidoId) =>
        (await pedidos.GetEventosAsync(pedidoId)).Any(e =>
            e.Tipo == QuitacaoPedido.Marco && e.Origem == QuitacaoPedido.OrigemContaReceber);

    /// <summary>Nulo quando o gatilho não vale para o pedido; senão, se a imagem leva o selo "Pago".</summary>
    private async Task<bool?> PagoAsync(Pedido pedido, GatilhoCanhoto gatilho, CancellationToken ct)
    {
        if (gatilho == GatilhoCanhoto.Pagamento) return true;
        if (await pedidos.ExisteEventoAsync(pedido.EmpresaId, pedido.Id, QuitacaoPedido.Marco, ct)) return true;
        var lista = await cobrancas.ListarDoPedidoAsync(pedido.EmpresaId, pedido.Id, ct);
        return lista.Any(c => c.EstaPendente && c.Provedor == CobrancaPedido.ProvedorNaEntrega) ? false : null;
    }

    private async Task<Conversa?> ConversaAsync(Guid empresaId, Pedido pedido, Guid clienteId, Guid? conversaId, CancellationToken ct)
    {
        var id = conversaId ?? await conversas.ObterIdPorPedidoAsync(empresaId, pedido.Id, ct);
        var conversa = id is { } achado ? await conversas.ObterPorIdAsync(empresaId, achado, ct) : null;
        // O número de destino sai da conversa: ela tem de ser da cliente do pedido, a mesma do consentimento.
        if (conversa is not null && conversa.ClienteId != clienteId) conversa = null;
        // Pedido lançado pela equipe não tem conversa própria: vale a conversa aberta da cliente no WhatsApp.
        return conversa is { Canal: CanalConversa.WhatsApp }
            ? conversa
            : await conversas.ObterAbertaPorClienteNoCanalAsync(empresaId, clienteId, CanalConversa.WhatsApp, ct) ?? conversa;
    }
}
