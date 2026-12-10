using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Pdf;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Ports.Output.Storage;
using EasyStock.Application.Services.Atendimento.Ferramentas;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;
using Microsoft.Extensions.Configuration;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// #2544 (S73) e #3449: o resumo do pedido sai ao cliente como imagem com a legenda de <see cref="ResumoPedidoAtendimento"/>
/// (WhatsApp) ou como texto (chat do site). Serve à ferramenta <c>enviar_resumo_pedido</c> e ao código, que o manda quando
/// <c>criar_pedido</c> monta o pedido no turno. Envio que falha não é gravado como enviado.
/// </summary>
public sealed class EnvioResumoPedido(
    IPedidoRepository pedidoRepository,
    IStorefrontRepository storefrontRepository,
    IConversaRepository conversaRepository,
    IWhatsAppCloudClient cloudClient,
    IConfiguration configuration,
    IRenderizadorResumoPedido? renderizador = null,
    IFileStorage? armazenamento = null,
    TimeProvider? relogio = null)
{
    public enum Estado { Enviado, JaEnviado, Indisponivel, FalhouNoEnvio }

    /// <summary>#3449: o pedido que <c>criar_pedido</c> montou neste turno. Pedido finalizado ou ausente não sai.</summary>
    public async Task<bool> EnviarDoPedidoCriadoAsync(ContextoTurnoAgente contexto, CancellationToken ct)
    {
        if (contexto.PedidoCriadoNoTurno is not { } pedidoId) return false;
        var pedido = await pedidoRepository.GetByIdWithDetailsAsync(contexto.EmpresaId, pedidoId);
        if (pedido is null || PedidoStateMachine.EstaFinalizado(pedido.StatusEnum)) return false;
        return await EnviarAsync(contexto, pedido, ct) == Estado.Enviado;
    }

    public async Task<Estado> EnviarAsync(ContextoTurnoAgente contexto, Pedido pedido, CancellationToken ct)
    {
        var noSite = SaidaDoChatSite.Eh(contexto.Conversa);
        if (!noSite && (renderizador is null || armazenamento is null)) return Estado.Indisponivel;

        // #3340 (R2I-09): o mesmo resumo do mesmo pedido, nesta conversa, não sai duas vezes.
        var mensagens = await conversaRepository.ListarMensagensDepoisAsync(contexto.EmpresaId, contexto.Conversa.Id, null, 500, ct);
        if (mensagens.Any(m => m.Direcao == DirecaoMensagem.Saida && m.Status != StatusMensagem.Falhou
            && ResumoPedidoAtendimento.EhResumo(m.Texto, pedido.Id)))
            return Estado.JaEnviado;

        var storefront = await storefrontRepository.GetByEmpresaAsync(contexto.EmpresaId, ct);
        var resumo = ResumoPedidoAtendimento.Montar(pedido, storefront?.TituloPublico);

        if (noSite)
        {
            // Sem imagem no site: o mesmo resumo em texto. Começa pelo código do pedido, que enviar_link_pagamento procura.
            var enviadaEmSite = HoraDoEnvio();
            await SaidaDoChatSite.GravarTextoAsync(contexto, conversaRepository, ResumoPedidoAtendimento.TextoCompleto(resumo, pedido.Id), ct, enviadaEmSite);
            contexto.RegistrarEnvio(enviadaEmSite);
            return Estado.Enviado;
        }

        var legenda = ResumoPedidoAtendimento.Legenda(pedido.Id);
        var conversa = contexto.Conversa;
        EnvioWhatsAppResult envio;
        try
        {
            var imagem = await renderizador!.RenderizarAsync(resumo, ct);
            // Nome aleatório: a URL é pública porque o WhatsApp baixa a mídia por ela. Guid no formato D é o
            // que o /files serve em atendimento/* (PublicUploadFileProvider).
            var salvo = await armazenamento!.UploadAsync(new FileUploadRequest(
                $"atendimento/resumos/{contexto.EmpresaId:N}", $"{Guid.NewGuid():D}.{imagem.Extensao}",
                imagem.ContentType, imagem.Conteudo), ct);
            var url = MidiaPublica.Url(salvo.Url, configuration)
                ?? throw new InvalidOperationException("O resumo não ficou em URL HTTPS pública.");
            envio = await cloudClient.EnviarImagemAsync(conversa.ContatoIdExterno, url, legenda, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            contexto.RegistrarFalhaDeFerramenta();
            return Estado.FalhouNoEnvio;
        }

        // A hora real do envio: enviar_link_pagamento procura o resumo depois de Pedido.CriadoEm (que nasce depois do início
        // do turno, com a chamada ao LLM), e a entrada do cliente gravada durante o turno é anterior ao resumo.
        // O texto do modelo sai depois dele (FinalizacaoDoTurno), então o histórico não empata.
        var enviadaEm = HoraDoEnvio();
        contexto.RegistrarEnvio(enviadaEm);
        if (conversa.EstaAberta) conversa.RegistrarSaida(enviadaEm);
        await conversaRepository.AddMensagemAsync(
            Mensagem.Saida(contexto.EmpresaId, conversa.Id, AutorMensagem.Agente, enviadaEm,
                TipoConteudoMensagem.Imagem, legenda, envio.Wamid), ct);
        await contexto.GravarSaidaAsync(ct);
        return Estado.Enviado;
    }

    private DateTime HoraDoEnvio() => (relogio ?? TimeProvider.System).GetUtcNow().UtcDateTime;
}
