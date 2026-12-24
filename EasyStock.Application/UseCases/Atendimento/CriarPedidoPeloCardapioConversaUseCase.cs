using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Endereco;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.Services.Storefront;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Exceptions.Storefront;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.UseCases.Atendimento;

/// <param name="Token">O <c>?c=</c> do link enviado na conversa.</param>
/// <param name="EnderecoId">Opcional: sem ele vale o endereço padrão (ou o único) do cliente.</param>
/// <param name="Forma"><c>online</c> (padrão, link do Mercado Pago) ou <c>na_entrega</c>.</param>
public sealed record CriarPedidoPeloCardapioConversaInput(
    string? Token,
    IReadOnlyList<ItemPedidoCheckout> Itens,
    Guid JanelaId,
    DateOnly DataEntrega,
    Guid? EnderecoId = null,
    string? Forma = null,
    string? Observacoes = null,
    EnderecoCheckout? Endereco = null,
    bool SemCobranca = false,
    decimal? SubtotalItensVisto = null,
    decimal? FreteVisto = null,
    int TetoPorItem = CheckoutCoreService.QuantidadeMaximaPorItem);

/// <param name="LinkPagamento">Nulo na entrega. Mercado Pago fora: <see cref="MercadoPagoIndisponivelException"/> com o pedido desfeito e o link do cardápio devolvido (#1301).</param>
public sealed record PedidoPeloCardapioConversaResult(
    Guid PedidoId,
    decimal Total,
    string Forma,
    string? LinkPagamento,
    DateTime? PagamentoExpiraEm);

/// <summary>
/// Pedido que o cliente monta no cardápio do site a partir do link da conversa (S48). O token amarra o
/// carrinho à <see cref="Conversa"/>: o pedido nasce pelo caminho da conversa (S10,
/// <see cref="CriarPedidoAtendimentoUseCase"/>, que grava <c>Conversa.PedidoEmAndamentoId</c>), o resumo
/// fica como <c>Mensagem(Sistema)</c> sem id externo (nota para a operadora, não sai
/// para o cliente) e a cobrança segue pela S11 na forma escolhida. Depois do commit, o console é avisado
/// pelo SSE (S18) com <see cref="EventosOperacao.ConversaPedidoPelaPagina"/> e
/// <see cref="EventosOperacao.ConversaMensagemRecebida"/> (a mensagem de resumo).
///
/// <para>
/// A requisição é anônima: o link encontrado pelo hash do token liga o tenant (RLS). O uso é marcado
/// de forma atômica antes de criar o pedido, então dois envios simultâneos não criam dois pedidos; se o
/// carrinho for recusado (janela, CEP, item), o uso é devolvido para o cliente corrigir e reenviar.
/// </para>
/// </summary>
public sealed class CriarPedidoPeloCardapioConversaUseCase(
    LinkCardapioConversaService linkService,
    ITenantContextAccessor tenantContext,
    IConversaRepository conversaRepository,
    IClienteRepository clienteRepository,
    CriarPedidoAtendimentoUseCase criarPedido,
    GerarCobrancaPedidoUseCase gerarCobranca,
    TrocarFormaPagamentoPedidoUseCase trocarForma,
    IOperacaoEventPublisher eventPublisher,
    IUnitOfWork unitOfWork,
    TimeProvider relogio,
    ILogger<CriarPedidoPeloCardapioConversaUseCase> logger,
    ConfirmarEnderecoClienteUseCase confirmarEndereco)
{
    private const string ClienteNaoIdentificado =
        "Não identificamos o cliente desta conversa. Conclua o pedido pela conversa.";

    public async Task<PedidoPeloCardapioConversaResult> ExecuteAsync(
        CriarPedidoPeloCardapioConversaInput input, CancellationToken ct = default, decimal? freteCombinado = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        var link = await linkService.ValidarAsync(input.Token, relogio.GetUtcNow().UtcDateTime, ct);
        return await ExecuteComLinkAsync(input, link, ct, freteCombinado);
    }

    // A comanda autenticada já conferiu empresa, conversa, revisão e bloqueou o link.
    internal async Task<PedidoPeloCardapioConversaResult> ExecuteComLinkAsync(
        CriarPedidoPeloCardapioConversaInput input, LinkCardapioConversa link, CancellationToken ct,
        decimal? freteCombinado = null, bool peloAtendimento = false)
    {
        ArgumentNullException.ThrowIfNull(input);
        var forma = CobrancaDoPedidoReservado.NormalizarForma(input.Forma);

        var agora = relogio.GetUtcNow().UtcDateTime;
        if (!link.EstaValido(agora)) throw new LinkCardapioConversaIndisponivelException();
        tenantContext.SetCurrentTenant(link.EmpresaId);

        var conversa = await conversaRepository.ObterPorIdAsync(link.EmpresaId, link.ConversaId, ct);
        if (conversa is null || !conversa.EstaAberta)
            throw new LinkCardapioConversaIndisponivelException();
        if (conversa.ClienteId is not { } clienteId)
            throw new RegraDeDominioVioladaException(ClienteNaoIdentificado);

        var cliente = await clienteRepository.GetByIdWithDetailsAsync(link.EmpresaId, clienteId)
            ?? throw new RegraDeDominioVioladaException(ClienteNaoIdentificado);
        if (cliente.EmpresaId != link.EmpresaId) throw new RegraDeDominioVioladaException(ClienteNaoIdentificado);
        var endereco = input.Endereco?.Validar();
        var enderecoId = input.EnderecoId ?? CriarPedidoAtendimentoUseCase.EnderecoPadrao(cliente);
        if (endereco is null && enderecoId is null)
            throw new RegraDeDominioVioladaException("Informe o endereço de entrega na conversa antes de enviar o pedido.");

        await linkService.ConsumirAsync(link, agora, ct);
        PedidoReservado reservado;
        Mensagem? resumo = null;
        try
        {
            // #2368: pedido e resumo na mesma transação. Com dois commits, uma falha no segundo deixava o pedido
            // criado sem o resumo na conversa; agora tudo se desfaz e o link volta para o cliente reenviar.
            reservado = await unitOfWork.ExecuteInTransactionSemRetryAsync(async token =>
            {
                if (endereco is not null)
                    enderecoId = await confirmarEndereco.ExecuteAsync(new ConfirmarEnderecoClienteCommand(
                        link.EmpresaId, clienteId, endereco.Normalizado()), token)
                        ?? throw new RegraDeDominioVioladaException("Não foi possível confirmar o endereço de entrega.");
                var criado = await criarPedido.ExecuteAsync(new CriarPedidoAtendimentoInput(
                    link.EmpresaId, conversa.Id, clienteId, input.Itens, input.JanelaId, input.DataEntrega, enderecoId!.Value,
                    endereco?.Snapshot(input.Observacoes) ?? input.Observacoes, FreteCombinado: freteCombinado,
                    SubtotalItensVisto: input.SubtotalItensVisto, FreteVisto: input.FreteVisto, TetoPorItem: input.TetoPorItem,
                    LancadoPelaEquipe: peloAtendimento ? new LancamentoDaEquipe(null, "atendimento") : null), token);

                conversa.RegistrarSaida(agora);
                resumo = Mensagem.Saida(link.EmpresaId, conversa.Id, AutorMensagem.Sistema, agora, TipoConteudoMensagem.Texto,
                    // #2007: aqui a encomenda na entrega ainda cobra o sinal pelo link (CobrancaDoPedidoReservado); o resumo diz o mesmo.
                    ResumoPedidoConversa.Texto(criado, input.DataEntrega,
                        CobrancaDoPedidoReservado.FormaEfetiva(forma, criado.Pedido, QuemCobra.ClientePeloLink),
                        peloAtendimento ? "Pedido confirmado pelo atendimento a partir da seleção compartilhada:" : "Pedido montado pelo cliente no cardápio do site:"));
                await conversaRepository.AddMensagemAsync(resumo, token);
                await unitOfWork.CommitAsync();
                return criado;
            }, ct);
        }
        catch
        {
            await linkService.LiberarAsync(link, CancellationToken.None);
            throw;
        }

        // #3478: daqui em diante o pedido já existe; a página fechada não interrompe o aviso nem a cobrança.
        if (!input.SemCobranca) await AvisarConsoleAsync(reservado, resumo!);

        if (input.SemCobranca)
            return new PedidoPeloCardapioConversaResult(reservado.Pedido.Id, reservado.Total, forma, null, null);

        CobrancaPedidoResult? cobranca;
        try
        {
            cobranca = await CobrancaDoPedidoReservado.CobrarAsync(gerarCobranca, trocarForma, reservado, conversa.Id, forma,
                QuemCobra.ClientePeloLink, "cardápio da conversa");
        }
        catch (Exception ex) when (reservado.ReservaDesfeita)
        {
            // #1301 e #3478: com o pedido e a vaga desfeitos, o cliente reenvia o carrinho pelo mesmo link. Se o desfazer
            // falhou, o pedido segue vivo e o link fica usado: devolvê-lo deixaria nascer um segundo.
            logger.LogWarning(ex, "Cardapio da conversa: pedido {PedidoId} desfeito sem link de pagamento.", reservado.Pedido.Id);
            await linkService.LiberarAsync(link, CancellationToken.None);
            throw;
        }
        return new PedidoPeloCardapioConversaResult(
            reservado.Pedido.Id, reservado.Total, forma, cobranca?.LinkPagamento, cobranca?.ExpiraEm);
    }

    /// <summary>Evento de UI depois do commit: se o aviso falhar, o pedido já gravado segue (a inbox vê ao recarregar).</summary>
    private async Task AvisarConsoleAsync(PedidoReservado reservado, Mensagem resumo)
    {
        var pedido = reservado.Pedido;
        try
        {
            await eventPublisher.PublicarAsync(EventosOperacao.ConversaPedidoPelaPagina, pedido.EmpresaId,
                new ConversaPedidoPelaPaginaOperacao(resumo.ConversaId, pedido.Id,
                    CodigoCurto.De(pedido.Id), reservado.Total), CancellationToken.None);
            await eventPublisher.PublicarAsync(EventosOperacao.ConversaMensagemRecebida, pedido.EmpresaId,
                new { conversaId = resumo.ConversaId, mensagemId = resumo.Id }, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Cardapio da conversa: pedido {PedidoId} gravado, aviso ao console falhou.", pedido.Id);
        }
    }
}
