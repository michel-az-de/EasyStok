using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Notifications;
using Microsoft.Extensions.Options;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Storefront;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.UseCases.Atendimento.Inbox;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Exceptions.Storefront;
using MensagemConversa = EasyStock.Domain.Entities.Atendimento.Mensagem;

using EasyStock.Domain.Entities.Pagamentos;

namespace EasyStock.Application.UseCases.Atendimento.Comanda;

/// <param name="EnderecoId">Opcional: sem ele vale o endereço padrão (ou o único) do cliente.</param>
/// <param name="EnviarAoCliente">False cria a cobrança para copiar, sem mensagem ou falsa falha de envio (#1847).</param>
/// <param name="Forma"><c>online</c> (padrão, link do Mercado Pago) ou <c>na_entrega</c>.</param>
/// <param name="UsuarioId">Quem gerou pelo console (#1991-7): o resumo ao cliente sai em nome dele, não como automática.</param>
/// <param name="FreteCombinado">#2219: frete em reais combinado pela equipe com o cliente (CEP fora da área). Nulo usa a cotação.</param>
public sealed record GerarPedidoConversaInput(
    Guid EmpresaId,
    Guid ConversaId,
    Guid ClienteId,
    long VinculoRevisao,
    IReadOnlyList<ItemPedidoCheckout> Itens,
    Guid JanelaId,
    DateOnly DataEntrega,
    Guid? EnderecoId = null,
    string? Forma = null,
    string? Observacoes = null,
    string? UsuarioNome = null,
    bool EnviarAoCliente = true,
    Guid? UsuarioId = null,
    decimal? FreteCombinado = null);

/// <param name="Cobranca">Cobrança da forma escolhida. Mercado Pago fora: <see cref="MercadoPagoIndisponivelException"/> com o pedido já desfeito (#1301).</param>
/// <param name="EnviadoAoCliente">O resumo saiu pelo canal da conversa (falso fora da janela ou com o canal fora).</param>
/// <param name="ResumoNaFila">#2871: fora da janela do WhatsApp o resumo foi para a fila de avisos e sai pelo modelo aprovado.</param>
public sealed record PedidoConversaGeradoResult(
    Guid PedidoId,
    decimal Total,
    string Forma,
    CobrancaPedidoResult? Cobranca,
    bool EnviadoAoCliente,
    bool ResumoNaFila = false);

/// <summary>
/// F03 do console: a operadora fecha a comanda da conversa. O pedido nasce pelo caminho da conversa
/// (S10, <see cref="CriarPedidoAtendimentoUseCase"/>), a cobrança pela S11 na forma escolhida e o resumo,
/// com o link quando houver, sai ao cliente pela porta do canal (<see cref="AvisoCobrancaConversa"/>). Fora da janela
/// do WhatsApp, pela fila de avisos (<see cref="ResumoPedidoForaDaJanela"/>, #2871).
///
/// <para>
/// Um pedido por vez: com pedido em andamento ainda não finalizado na conversa, recusa (clique duplo
/// não cria dois pedidos nem ocupa duas vagas). A regra vive no núcleo, com a conversa travada (#1238).
/// </para>
/// </summary>
public sealed class GerarPedidoConversaUseCase(
    IConversaRepository conversaRepository,
    IClienteRepository clienteRepository,
    CriarPedidoAtendimentoUseCase criarPedido,
    GerarCobrancaPedidoUseCase gerarCobranca,
    TrocarFormaPagamentoPedidoUseCase trocarForma,
    AvisoCobrancaConversa aviso,
    TimeProvider relogio,
    ResumoPedidoForaDaJanela? foraDaJanela = null,
    INotificadorService? notificador = null,
    IUnitOfWork? unitOfWork = null,
    IOptions<PrazosOptions>? prazos = null,
    ILogger<GerarPedidoConversaUseCase>? logger = null)
{
    public const string CabecalhoResumo = "Resumo do seu pedido:";
    public const string Agradecimento = "Obrigado pelo pedido!";
    private const string Separador = "\n\n";

    public async Task<PedidoConversaGeradoResult> ExecuteAsync(GerarPedidoConversaInput input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        UseCaseGuards.EnsureEmpresaId(input.EmpresaId);
        UseCaseGuards.EnsureNotEmpty(input.ClienteId, "ClienteId");
        if (input.VinculoRevisao < 0) throw new UseCaseValidationException("Informe a revisão da pessoa conferida na comanda.");
        var forma = CobrancaDoPedidoReservado.NormalizarForma(input.Forma);
        if (input.Itens is null || input.Itens.Count == 0)
            throw new UseCaseValidationException("A comanda está vazia.");

        var conversa = await conversaRepository.ObterPorIdAsync(input.EmpresaId, input.ConversaId, ct)
            ?? throw new ConversaNaoEncontradaException(input.ConversaId);
        if (!conversa.EstaAberta)
            throw new RegraDeDominioVioladaException("A conversa está encerrada.");

        if (conversa.VinculoEmRevisao || conversa.VinculoRevisao != input.VinculoRevisao
            || conversa.ClienteId != input.ClienteId)
            throw new ContextoPedidoAtendimentoAlteradoException("A identidade mudou. Confira a pessoa e a comanda antes de gerar o pedido.");
        var cliente = await clienteRepository.GetByIdWithDetailsAsync(input.EmpresaId, input.ClienteId)
            ?? throw new RegraDeDominioVioladaException("Cadastre o cliente desta conversa antes de gerar o pedido.");
        var enderecoId = input.EnderecoId ?? CriarPedidoAtendimentoUseCase.EnderecoPadrao(cliente)
            ?? throw new RegraDeDominioVioladaException("Cadastre o endereço de entrega do cliente antes de gerar o pedido.");

        var reservado = await criarPedido.ExecuteAsync(new CriarPedidoAtendimentoInput(
            input.EmpresaId, conversa.Id, input.ClienteId, input.Itens, input.JanelaId, input.DataEntrega, enderecoId,
            input.Observacoes, input.FreteCombinado, VinculoRevisaoEsperada: input.VinculoRevisao,
            TetoPorItem: CheckoutCoreService.QuantidadeMaximaPorItemDaEquipe), ct);

        // #3539: com o aviso do registro ligado, o canhoto da entrega nasce sem o aviso antigo, que repetiria os dados.
        var cobranca = await CobrancaDoPedidoReservado.CobrarAsync(gerarCobranca, trocarForma, reservado, conversa.Id, forma,
            QuemCobra.Atendente, input.UsuarioNome ?? "console", avisarEquipeNoCanhoto: notificador is null || unitOfWork is null);
        await AvisarEquipeDoRegistroAsync(reservado, input.DataEntrega, forma, cobranca);
        var texto = TextoAoCliente(reservado, input.DataEntrega, forma, cobranca);
        var agora = relogio.GetUtcNow().UtcDateTime;
        var naFila = input.EnviarAoCliente && foraDaJanela is not null && ResumoPedidoForaDaJanela.Atende(conversa, agora)
            && await foraDaJanela.EnfileirarAsync(input.EmpresaId, reservado.Pedido.Id, texto, ct);
        // Sem a fila (sem celular, WhatsApp revogado), o envio direto registra a falha na conversa, como antes.
        var enviado = input.EnviarAoCliente && !naFila
            && await aviso.EnviarAsync(input.EmpresaId, conversa.Id, texto, agora, ct, input.UsuarioId);

        return new PedidoConversaGeradoResult(reservado.Pedido.Id, reservado.Total, forma, cobranca, enviado, naFila);
    }

    /// <summary>
    /// #3539: o pedido já está gravado; o aviso grava à parte e a falha dele fica só no log, sem dado pessoal (só a pilha).
    /// Na entrega o aviso antigo do canhoto foi suprimido; se o do registro não grava, ele sai como reserva.
    /// </summary>
    private async Task AvisarEquipeDoRegistroAsync(
        PedidoReservado reservado, DateOnly dataEntrega, string forma, CobrancaPedidoResult? cobranca)
    {
        if (notificador is null || unitOfWork is null) return;
        var pedidoId = reservado.Pedido.Id;
        var naEntrega = cobranca is { Provedor: CobrancaPedido.ProvedorNaEntrega };
        try
        {
            await new PublicadorAvisoEquipe(notificador).PedidoRegistradoAsync(reservado, dataEntrega,
                naEntrega ? TrocarFormaPagamentoPedidoUseCase.FormaNaEntrega : forma, naEntrega ? cobranca!.Valor : 0m,
                (prazos?.Value ?? new PrazosOptions()).LinkPedidoNaCozinha(pedidoId), CancellationToken.None);
            await unitOfWork.CommitAsync();
        }
        catch (Exception ex)
        {
            unitOfWork.DescartarAlteracoesPendentes();
            logger?.LogWarning("Aviso da equipe no registro do pedido {PedidoId} falhou ({Erro}). Pilha: {Pilha}",
                pedidoId, ex.GetType().Name, ex.StackTrace);
            if (naEntrega) await AvisarCanhotoDeReservaAsync(reservado, cobranca!.Valor);
        }
    }

    /// <summary>#3539: o aviso antigo do canhoto como reserva, com a chave dele: se o registro gravou, o antigo nunca sai.</summary>
    private async Task AvisarCanhotoDeReservaAsync(PedidoReservado reservado, decimal aReceber)
    {
        var pedido = reservado.Pedido;
        try
        {
            await new PublicadorAvisoEquipe(notificador!).PedidoComCanhotoAsync(
                pedido.EmpresaId, pedido.Id, pedido.ClienteNome, pedido.Total.Valor, CancellationToken.None, aReceber);
            await unitOfWork!.CommitAsync();
        }
        catch (Exception ex)
        {
            unitOfWork!.DescartarAlteracoesPendentes();
            logger?.LogWarning("Aviso de reserva do canhoto do pedido {PedidoId} falhou ({Erro}). Pilha: {Pilha}",
                pedido.Id, ex.GetType().Name, ex.StackTrace);
        }
    }

    private static string TextoAoCliente(PedidoReservado reservado, DateOnly dataEntrega, string forma, CobrancaPedidoResult? cobranca)
    {
        // #2007 (item 5): cobrança na entrega não tem link, nem quando o link online caiu para ela. O resumo diz o
        // sinal antes da produção e o restante na entrega, sem prometer link.
        var naEntrega = cobranca is { Provedor: CobrancaPedido.ProvedorNaEntrega };
        var resumo = ResumoPedidoConversa.Texto(reservado, dataEntrega,
            naEntrega ? TrocarFormaPagamentoPedidoUseCase.FormaNaEntrega : forma, CabecalhoResumo);
        if (naEntrega && PlanoPagamentoEncomenda.TemSinal(reservado.Pedido.AgendadoParaEm, reservado.Pedido.CriadoEm))
            return ComAgradecimento($"{resumo}\n\nCombine com a equipe como pagar o sinal.");
        if ((naEntrega || forma == TrocarFormaPagamentoPedidoUseCase.FormaNaEntrega)
            && !PlanoPagamentoEncomenda.TemSinal(reservado.Pedido.AgendadoParaEm, reservado.Pedido.CriadoEm))
            return ComAgradecimento(resumo);
        var pagamento = cobranca?.LinkPagamento is { } link
            ? $"Pague por este link, válido por 30 minutos: {link}"
            : "O link de pagamento chega em instantes.";
        return ComAgradecimento($"{resumo}\n\n{pagamento}");
    }

    /// <summary>#2871: o resumo termina agradecendo, também quando o texto passa do limite da mensagem.</summary>
    private static string ComAgradecimento(string texto)
    {
        var fim = Separador + Agradecimento;
        var corpo = texto.Length + fim.Length > MensagemConversa.TextoTamanhoMaximo ? texto[..(MensagemConversa.TextoTamanhoMaximo - fim.Length)] : texto;
        return corpo + fim;
    }
}
