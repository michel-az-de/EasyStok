using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Services.Notifications;
using EasyStock.Application.Events.Pedidos;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.UseCases.RegistrarPagamentoPedido;
using EasyStock.Domain.Entities.Operacao;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Enums.Pagamentos;
using EasyStock.Domain.Sales;
using PedidoEntity = EasyStock.Domain.Entities.Pedido;

namespace EasyStock.Application.UseCases.Pedidos.Cobranca;

/// <summary>
/// Pagamento consultado na fonte (S32: <c>GET v1/payments/{id}</c>) e entregue para confirmação.
/// </summary>
/// <param name="PedidoId"><c>external_reference</c> do pagamento.</param>
/// <param name="PagamentoExternoId"><c>id</c> do pagamento no Mercado Pago (vira <c>PedidoPagamento.Referencia</c>).</param>
/// <param name="StatusPagamento"><c>status</c> do pagamento: só <c>approved</c> confirma.</param>
/// <param name="ValorPago"><c>transaction_amount</c>.</param>
/// <param name="MetodoPagamentoExterno"><c>payment_method_id</c> (ex.: <c>pix</c>, <c>visa</c>).</param>
/// <param name="TipoPagamentoExterno"><c>payment_type_id</c> (ex.: <c>credit_card</c>, <c>debit_card</c>).</param>
/// <param name="PagoEm"><c>date_approved</c>; sem ele, o instante da confirmação.</param>
/// <param name="ReferenciaExterna">Id da preferência paga, quando o processor souber; sem ele, vale a
/// cobrança online pendente do pedido ou, não havendo, a mais recente.</param>
/// <param name="Provedor">Provedor da cobrança (<c>mercadopago</c>).</param>
/// <param name="ContaRecebedoraId"><c>collector_id</c> do pagamento (I3.2): tem de ser a conta da cobrança.</param>
public sealed record ConfirmarPagamentoPedidoInput(
    Guid PedidoId,
    string PagamentoExternoId,
    string StatusPagamento,
    decimal ValorPago,
    string? MetodoPagamentoExterno = null,
    string? TipoPagamentoExterno = null,
    DateTime? PagoEm = null,
    string? ReferenciaExterna = null,
    string Provedor = CobrancaPedido.ProvedorMercadoPago,
    string? ContaRecebedoraId = null);

/// <summary>Desfecho da confirmação. Nenhum deles lança: o processor responde 200 ao Mercado Pago.</summary>
public enum SituacaoConfirmacaoPagamento
{
    Confirmado = 1,
    JaConfirmado = 2,
    NaoAprovado = 3,
    ValorMenor = 4,
    PedidoCancelado = 5,
    SemCobranca = 6,
    PedidoNaoEncontrado = 7,
    /// <summary>Pedido já pago por outro pagamento: o novo foi estornado na hora (#1289).</summary>
    PagamentoDuplicado = 8,
    /// <summary>I3.2: o pagamento é de outra conta do Mercado Pago que não a da cobrança. Não confirma nem estorna.</summary>
    ContaDivergente = 9,
}

public sealed record ConfirmarPagamentoPedidoResult(
    SituacaoConfirmacaoPagamento Situacao,
    Guid? CobrancaId = null,
    string? StatusPedido = null,
    string? EstornoFalhou = null)
{
    public bool Confirmado => Situacao == SituacaoConfirmacaoPagamento.Confirmado;
}

/// <summary>
/// Confirma o pagamento online de um pedido (S11). Ponto de entrada do processor do webhook do
/// Mercado Pago (S32) e do ramo de conciliação do <c>CobrancaPedidoJob</c>.
///
/// <para>Fluxo, numa transação só:</para>
/// <list type="number">
///   <item>Descobre o tenant pelas cobranças do pedido (o webhook chega sem JWT) e liga o contexto.</item>
///   <item><c>SELECT FOR UPDATE</c> no pedido (padrão de <c>AprovarPedidoStorefrontUseCase</c>).</item>
///   <item>Mesmo <see cref="ConfirmarPagamentoPedidoInput.PagamentoExternoId"/> já pago → no-op.</item>
///   <item>Valor menor que o da cobrança → não confirma, grava o motivo na cobrança e na trilha e registra o valor
///     como recebimento devolvível pelo estorno online (#1724-7).</item>
///   <item><c>AguardandoPagamento → Aguardando</c>, ou <c>AguardandoAprovacaoBaba</c> quando
///     <c>Pedido.RequerAprovacao</c> (S12); pedido já na fila só recebe o pagamento. Cobrança
///     <c>Paga</c>, demais pendentes canceladas, <c>PedidoPagoEvent</c> e <c>pedido.mudou_status</c> no
///     outbox e <c>PedidoPagamento</c> pelo <see cref="RegistrarPagamentoPedidoUseCase"/>.</item>
///   <item><c>InicioPrevistoEm</c> pela <see cref="CalculadoraInicioPrevistoPedido"/> (S21).</item>
/// </list>
///
/// <para>
/// Cobrança já <c>Cancelada</c> ou <c>Expirada</c> ainda é confirmada: dinheiro recebido vence. Pedido
/// cancelado não volta à fila: o pagamento é estornado na hora, dentro do lock do pedido, com a chave de
/// idempotência <c>estorno-tardio-{pagamento}</c>, e o cliente é avisado na conversa depois do commit. A
/// notificação repetida acha o motivo <c>estorno_automatico</c> já gravado e não estorna de novo. Estorno
/// recusado lança <see cref="EstornoAutomaticoFalhouException"/>: o webhook responde 500 e o Mercado Pago
/// reenvia.
/// </para>
///
/// <para>
/// #1289: pedido já pago por outro pagamento (cobrança <c>Paga</c> com outro id, ou saldo alocado que já
/// cobre o total; pagamento devolvido não conta, #2056) não recebe o segundo: ele é estornado do mesmo jeito, com a chave
/// <c>estorno-duplicado-{pagamento}</c>, sem novo <c>PedidoPagamento</c> nem canhoto
/// (<see cref="SituacaoConfirmacaoPagamento.PagamentoDuplicado"/>). Antes, cobrança já paga fazia o
/// <c>MarcarPaga</c> lançar (webhook 500 em loop) e cobrança cancelada aceitava o segundo pagamento.
/// </para>
///
/// <para>A impressão (S20) consome o <see cref="PedidoPagoEvent"/>.</para>
///
/// <para>
/// S20: o canhoto entra na fila de impressão (<see cref="ImpressaoPendente"/>) na mesma transação; rollback
/// do pagamento não deixa impressão órfã.
/// </para>
///
/// <para>
/// Depois que a transação fecha, publica <c>pedido.pago</c> (o console toca o som) e <c>impressao.pendente</c>
/// (a aba que imprime busca a fila) no SSE de operação (S18). Commit que falha não publica nada.
/// </para>
/// </summary>
public sealed class ConfirmarPagamentoPedidoUseCase(
    ICobrancaPedidoRepository cobrancaRepository,
    IPedidoStorefrontRepository pedidoRepository,
    RegistrarPagamentoPedidoUseCase registrarPagamento,
    IPublicadorEventoIntegracao publicador,
    IOperacaoEventPublisher operacaoEventos,
    QuitacaoPedido quitacao,
    ITenantContextAccessor tenantContext,
    IUnitOfWork unitOfWork,
    TimeProvider relogio,
    ILogger<ConfirmarPagamentoPedidoUseCase> logger,
    CalculadoraInicioPrevistoPedido inicioPrevisto,
    IEstornoPedidoGateway estorno,
    AvisoCobrancaConversa aviso,
    IPedidoRepository pedidos,
    SaldoFinanceiroPedido? saldoFinanceiro = null, AvisoStatusPedidoCliente? avisoCliente = null,
    INotificadorService? notificador = null)
{
    public const string StatusAprovado = "approved";
    private const string Origem = "mercadopago";
    private const string MarcaEstornoAutomatico = "estorno_automatico: pagamento ";

    /// <summary>#1724: estorno automático que o provedor não fez. O dinheiro segue retido até alguém devolver.</summary>
    public const string MarcaEstornoFalhou = "estorno_automatico_falhou: pagamento ";
    public const string EventoEstornoFalhou = "estorno_automatico_falhou";

    /// <summary>#3590: estorno sem resposta conclusiva (timeout, 5xx, em análise). Pode ter sido feito: não é dinheiro retido.</summary>
    public const string MarcaEstornoSemConfirmacao = "estorno_automatico_sem_confirmacao: pagamento ";
    public const string EventoEstornoSemConfirmacao = "estorno_automatico_sem_confirmacao";

    public async Task<ConfirmarPagamentoPedidoResult> ExecuteAsync(ConfirmarPagamentoPedidoInput input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        UseCaseGuards.EnsureNotEmpty(input.PedidoId, "PedidoId");
        if (string.IsNullOrWhiteSpace(input.PagamentoExternoId))
            throw new UseCaseValidationException("PagamentoExternoId é obrigatório.");

        if (!string.Equals(input.StatusPagamento, StatusAprovado, StringComparison.OrdinalIgnoreCase))
        {
            logger.LogInformation("Pagamento nao aprovado pedidoId={PedidoId} pagamento={Pagamento} status={Status}",
                input.PedidoId, input.PagamentoExternoId, input.StatusPagamento);
            return new(SituacaoConfirmacaoPagamento.NaoAprovado);
        }

        var empresaId = await cobrancaRepository.ObterEmpresaIdDoPedidoAsync(input.PedidoId, ct);
        if (empresaId is null)
        {
            logger.LogWarning("Pagamento sem cobranca pedidoId={PedidoId} pagamento={Pagamento}",
                input.PedidoId, input.PagamentoExternoId);
            return new(SituacaoConfirmacaoPagamento.SemCobranca);
        }
        tenantContext.SetCurrentTenant(empresaId.Value);

        // #1938: a decisão sob a trava do pedido precisa do estado do banco. Quem chama pela conferência ou pela
        // troca de forma já leu pedido e cobranças neste mesmo contexto; o EF devolveria essas instâncias velhas
        // e uma confirmação do webhook no meio pareceria "pagamento duplicado" (estorno do único pagamento).
        // Nenhum chamador chega aqui com alteração pendente (webhook, job, conferência e troca só leram).
        unitOfWork.DescartarAlteracoesPendentes();

        var (resultado, pago, impressao, conversaEstorno) = await unitOfWork.ExecuteInTransactionSemRetryAsync(
            token => ConfirmarNoLockAsync(input, empresaId.Value, token), ct);

        // A trilha da falha já foi gravada; a exceção sai depois do commit para o provedor reenviar (#1724).
        if (resultado.EstornoFalhou is { } erroEstorno)
            throw new EstornoAutomaticoFalhouException(input.PagamentoExternoId, erroEstorno);

        // Aviso do estorno automático: só depois do commit; best-effort, não desfaz nada se falhar.
        if (conversaEstorno is { } conversaId)
            await aviso.EnviarAsync(empresaId.Value, conversaId,
                resultado.Situacao == SituacaoConfirmacaoPagamento.PagamentoDuplicado
                    ? AvisoCobrancaConversa.TextoPagamentoDuplicadoEstornado
                    : AvisoCobrancaConversa.TextoPagamentoTardioEstornado,
                relogio.GetUtcNow().UtcDateTime, ct);

        // Evento de UI: só depois do commit da transação, nunca para uma confirmação desfeita.
        if (pago is not null)
            await operacaoEventos.PublicarAsync(EventosOperacao.PedidoPago, empresaId.Value, pago, ct);
        if (impressao is not null)
            await operacaoEventos.PublicarAsync(EventosOperacao.ImpressaoPendente, empresaId.Value, impressao, ct);
        if (resultado.Confirmado)
            await operacaoEventos.PublicarAsync(EventosOperacao.PedidoPagamentoAtualizado, empresaId.Value, new { pedidoId = input.PedidoId }, ct);
        return resultado;
    }

    private async Task<(ConfirmarPagamentoPedidoResult, PedidoPagoOperacao?, ImpressaoPendenteOperacao?, Guid?)> ConfirmarNoLockAsync(
        ConfirmarPagamentoPedidoInput input, Guid empresaId, CancellationToken ct)
    {
        var agora = relogio.GetUtcNow().UtcDateTime;
        var pedido = await pedidoRepository.GetForUpdateAsync(empresaId, input.PedidoId, ct);
        if (pedido is null || pedido.EmpresaId != empresaId)
            return (new(SituacaoConfirmacaoPagamento.PedidoNaoEncontrado), null, null, null);

        var cobrancas = await cobrancaRepository.ListarDoPedidoAsync(empresaId, pedido.Id, ct);
        var jaPaga = cobrancas.FirstOrDefault(c => c.PagamentoExternoId == input.PagamentoExternoId);
        if (jaPaga is not null)
            // #1724-7: o pagamento a menor já registrado continua sendo "a menor" na notificação repetida.
            return (new(jaPaga.RegistraPagamentoAMenor ? SituacaoConfirmacaoPagamento.ValorMenor : SituacaoConfirmacaoPagamento.JaConfirmado,
                jaPaga.Id, pedido.Status), null, null, null);

        var alvo = EscolherCobranca(cobrancas, input);
        if (alvo is null)
            return (new(SituacaoConfirmacaoPagamento.SemCobranca, null, pedido.Status), null, null, null);

        // I3.2 (invariante 3): o external_reference diz qual é o pedido, não de quem é o dinheiro. Pagamento
        // de outra conta não confirma, e também não é estornado: a credencial desta loja não alcança a outra.
        // O pagamento vem sempre da reconsulta na fonte. Se ela não disser a conta, não se sabe: confirma
        // como antes e avisa no log, em vez de recusar dinheiro que pode ser desta loja.
        var contaDoPagamento = string.IsNullOrWhiteSpace(input.ContaRecebedoraId) ? null : input.ContaRecebedoraId.Trim();
        if (alvo.ContaRecebedoraId is { } contaDaCobranca)
        {
            if (contaDoPagamento is null)
                logger.LogWarning("Pagamento sem conta recebedora informada pedidoId={PedidoId} pagamento={Pagamento}; conta nao conferida.",
                    input.PedidoId, input.PagamentoExternoId);
            else if (!string.Equals(contaDaCobranca, contaDoPagamento, StringComparison.Ordinal))
            {
                var motivoConta = $"conta_divergente: pagamento {input.PagamentoExternoId} recebido por outra conta do Mercado Pago";
                // A notificação reentregue acha o motivo já gravado e não repete o evento no histórico.
                if (alvo.Motivo == motivoConta)
                    return (new(SituacaoConfirmacaoPagamento.ContaDivergente, alvo.Id, pedido.Status), null, null, null);
                return (await RecusarAsync(pedido, alvo, motivoConta, SituacaoConfirmacaoPagamento.ContaDivergente, agora, ct), null, null, null);
            }
        }

        // Antes do valor: pedido cancelado devolve qualquer quantia recebida, a menor inclusive.
        if (pedido.StatusEnum == StatusPedido.Cancelado)
            return await EstornarPagamentoAutomaticoAsync(pedido, alvo, cobrancas, input, agora,
                $"estorno-tardio-{input.PagamentoExternoId}", "recebido depois do cancelamento do pedido (pedido_cancelado)",
                SituacaoConfirmacaoPagamento.PedidoCancelado, ct);

        // #1289: pedido já pago por outro pagamento devolve este, a menor inclusive.
        // #2813: o entregue do histórico já entrou quitado pelo import; o que chega do provedor é cobrança em duplicidade.
        if (pedido.QuitadoHistorico || await JaPagoPorOutroPagamentoAsync(pedido, cobrancas, input, empresaId, ct))
            return await EstornarPagamentoAutomaticoAsync(pedido, alvo, cobrancas, input, agora,
                $"estorno-duplicado-{input.PagamentoExternoId}", "recebido com o pedido já pago (pagamento_duplicado)",
                SituacaoConfirmacaoPagamento.PagamentoDuplicado, ct);

        if (input.ValorPago < alvo.Valor)
            return (await ReterPagamentoAMenorAsync(pedido, alvo, input, empresaId, agora, ct), null, null, null);

        var pagoEm = input.PagoEm ?? agora;
        var metodo = CobrancaPedido.MapearMetodo(input.MetodoPagamentoExterno, input.TipoPagamentoExterno);
        // #1615: a dona não escolheu receber o resto na entrega; o histórico do pedido diz por que ficou assim.
        var linkAntigo = EhLinkSubstituido(alvo);
        if (linkAntigo && input.ValorPago < pedido.Total.Valor)
            await pedidoRepository.AddEventoAsync(new PedidoEvento
            {
                Id = Guid.NewGuid(),
                PedidoId = pedido.Id,
                Tipo = "pagamento_link_antigo",
                Detalhes = $"Cliente pagou o link antigo de {input.ValorPago.ToString("F2", Cultura.PtBr)}; o saldo fica para a entrega.",
                UsuarioNome = "Mercado Pago",
                Origem = Origem,
                OcorridoEm = agora,
            }, ct);
        alvo.MarcarPaga(input.PagamentoExternoId, input.ValorPago, metodo, pagoEm);
        foreach (var outra in cobrancas.Where(c => c.EstaPendente && c.Id != alvo.Id))
            outra.Cancelar($"pago_por_outra_cobranca: {alvo.Id}", agora);

        // S21/S53: com o pagamento, a janela vira compromisso (o card do KDS atrasa a partir daqui) e o pedido ganha o número do dia.
        await inicioPrevisto.AplicarCompromissoAsync(pedido, ct);

        var statusAntigo = pedido.Status;
        var transitou = pedido.StatusEnum == StatusPedido.AguardandoPagamento;
        if (transitou)
            // S12: pedido de exceção (ex.: aceito fora de área) passa pela aprovação da dona.
            pedido.MudarStatus(pedido.RequerAprovacao ? StatusPedido.AguardandoAprovacaoBaba : StatusPedido.Aguardando);
        await pedidoRepository.UpdateAsync(pedido, ct);
        if (transitou)
        {
            await publicador.PublicarAsync(
                empresaId, "pedido.mudou_status", "pedido", pedido.Id,
                new PedidoMudouStatusEvent(pedido.Id, empresaId, pedido.LojaId, statusAntigo, pedido.Status,
                    Origem, null, "Mercado Pago", agora),
                correlationId: pedido.Id.ToString(), ct: ct);
        }

        // Registra o PedidoPagamento na mesma transação (o use case reusa a transação aberta e faz o flush).
        // Excedente permitido: o valor veio do provedor, não de digitação.
        await registrarPagamento.ExecuteAsync(new RegistrarPagamentoPedidoCommand(
            EmpresaId: empresaId,
            PedidoId: pedido.Id,
            Metodo: metodo,
            Valor: input.ValorPago,
            Referencia: input.PagamentoExternoId,
            Observacao: $"Mercado Pago, cobrança {alvo.Id}",
            RegistradoPorNome: "Mercado Pago",
            Origem: Origem,
            PermitirExcedente: true,
            ConfirmadoPeloProvedor: true,
            AprovadoNoProvedorEm: pagoEm), ct);

        var comPagamentos = await pedidos.GetByIdWithDetailsAsync(empresaId, pedido.Id) ?? pedido;
        EfeitosQuitacao? efeito = null;
        // #2056: o pagamento devolvido continua em Pagamentos; quitar e cobrar o resto seguem o saldo alocado.
        var alocadoDepois = saldoFinanceiro is not null
            ? (await saldoFinanceiro.ConsultarAsync(comPagamentos, ct)).Alocado : comPagamentos.TotalPago;
        if (alocadoDepois >= comPagamentos.Total.Valor)
            efeito = await quitacao.PrepararAsync(comPagamentos, alvo, pagoEm, ct);
        else if (!alvo.Complementar && alvo.Valor < comPagamentos.Total.Valor)
        {
            var saldo = comPagamentos.Total.Valor - alocadoDepois;
            var naEntrega = CobrancaPedido.CriarNaEntrega(empresaId, pedido.Id, saldo, pagoEm, alvo.ConversaId);
            await cobrancaRepository.AddAsync(naEntrega, ct);
            // Decisão do Felipe (22/10): o sinal da encomenda pago pelo link avisa o cliente pelo canal do pedido, uma
            // vez por pagamento (a chave do outbox leva o id do pagamento). Pagamento que quita não passa aqui.
            // O link antigo pago depois de uma edição (#1615) não é o sinal. O restante segue a conta do saldo (cupom).
            if (avisoCliente is not null && !linkAntigo && PlanoPagamentoEncomenda.TemSinal(pedido.AgendadoParaEm, pedido.CriadoEm))
                await AvisarSinalAsync(empresaId, pedido.Id, input, saldoFinanceiro is not null
                    ? (await saldoFinanceiro.ConsultarAsync(comPagamentos, ct)).AReceber(comPagamentos.Total.Valor) : saldo, ct);
        }

        if (alvo.Complementar && comPagamentos.Pagamentos.Count > 1 && efeito is null && avisoCliente is not null)
            await avisoCliente.EnfileirarAsync(Domain.Enums.Notifications.TipoEventoNotificacao.ComandaAtualizada,
                empresaId, pedido.Id, $"pagamento:{alvo.Id:N}:{input.PagamentoExternoId}", ct,
                mensagem: $"Pagamento complementar de {input.ValorPago.ToString("C", Cultura.PtBr)} confirmado pelo Mercado Pago ({metodo}). " +
                    $"Saldo a pagar: {Math.Max(0, comPagamentos.Total.Valor - alocadoDepois).ToString("C", Cultura.PtBr)}.");
        await unitOfWork.CommitAsync();

        logger.LogInformation(
            "Pagamento confirmado pedidoId={PedidoId} cobrancaId={CobrancaId} pagamento={Pagamento} status={Status}",
            pedido.Id, alvo.Id, input.PagamentoExternoId, pedido.Status);
        return (new(SituacaoConfirmacaoPagamento.Confirmado, alvo.Id, pedido.Status), efeito?.Pago,
            efeito?.Impressao, null);
    }

    /// <summary>
    /// Pagamento aprovado de pedido já cancelado (ex.: Pix pago depois da expiração): estorna o valor recebido
    /// e grava o motivo. Roda dentro do lock do pedido, então a notificação repetida espera e acha a marca.
    /// Devolve a conversa a avisar depois do commit, ou <c>null</c> quando já tinha sido estornado.
    /// #1289: o mesmo caminho devolve o segundo pagamento de pedido já pago.
    /// </summary>
    private async Task<(ConfirmarPagamentoPedidoResult, PedidoPagoOperacao?, ImpressaoPendenteOperacao?, Guid?)> EstornarPagamentoAutomaticoAsync(
        PedidoEntity pedido, CobrancaPedido alvo, IReadOnlyList<CobrancaPedido> cobrancas,
        ConfirmarPagamentoPedidoInput input, DateTime agora, string chaveIdempotencia, string descricao,
        SituacaoConfirmacaoPagamento situacao, CancellationToken ct)
    {
        var marca = MarcaEstornoAutomatico + input.PagamentoExternoId;
        if (cobrancas.Any(c => c.Motivo?.StartsWith(marca, StringComparison.Ordinal) == true))
            return (new(situacao, alvo.Id, pedido.Status), null, null, null);

        var r = await estorno.EstornarAsync(input.PagamentoExternoId, input.ValorPago, chaveIdempotencia, ct);
        if (r.Desfecho == DesfechoEstornoPedido.Indeterminado)
        {
            // #3590: sem resposta conclusiva o estorno pode ter saído. Pedir devolução por fora pagaria o cliente duas
            // vezes; o reenvio do provedor repete a mesma chave idempotente e fecha o caso (ou cai no Recusado).
            // A recusa explícita já registrada vale mais que a dúvida: não troca "valor retido" por "confira".
            var semConfirmacao = MarcaEstornoSemConfirmacao + input.PagamentoExternoId;
            var recusado = MarcaEstornoFalhou + input.PagamentoExternoId;
            if (!cobrancas.Any(c => c.Motivo?.StartsWith(semConfirmacao, StringComparison.Ordinal) == true
                                    || c.Motivo?.StartsWith(recusado, StringComparison.Ordinal) == true))
            {
                var detalhe = $"{semConfirmacao} de {input.ValorPago.ToString("F2", Cultura.PtBr)} {descricao}; " +
                    $"o Mercado Pago não confirmou o estorno ({r.Erro ?? "sem_detalhe"}). Confira no painel do Mercado Pago " +
                    "antes de devolver por outro meio.";
                alvo.RegistrarMotivo(detalhe, agora);
                await pedidoRepository.AddEventoAsync(new PedidoEvento
                {
                    Id = Guid.NewGuid(),
                    PedidoId = pedido.Id,
                    Tipo = EventoEstornoSemConfirmacao,
                    Detalhes = detalhe,
                    UsuarioNome = "Mercado Pago",
                    Origem = Origem,
                    OcorridoEm = agora,
                }, ct);
                if (notificador is not null)
                    await new PublicadorAvisoEquipe(notificador).ProblemaNoPagamentoAsync(pedido.EmpresaId, pedido.Id,
                        pedido.ClienteNome, "o estorno automático ficou sem confirmação: confira no painel do Mercado Pago antes de devolver",
                        $"estorno-sem-confirmacao:{input.PagamentoExternoId}", ct);
                await unitOfWork.CommitAsync();
                logger.LogWarning("Estorno automatico sem confirmacao pedidoId={PedidoId} pagamento={Pagamento} erro={Erro}",
                    pedido.Id, input.PagamentoExternoId, r.Erro);
            }
            return (new(situacao, alvo.Id, pedido.Status, r.Erro ?? "sem_detalhe"), null, null, null);
        }
        if (!r.Sucesso)
        {
            // #1724: lançar aqui desfazia a transação e o pedido ficava sem sinal do dinheiro retido. A falha
            // fica na cobrança e na trilha (uma vez por pagamento) e a exceção sai depois do commit.
            var falhou = MarcaEstornoFalhou + input.PagamentoExternoId;
            if (!cobrancas.Any(c => c.Motivo?.StartsWith(falhou, StringComparison.Ordinal) == true))
            {
                var detalhe = $"{falhou} de {input.ValorPago.ToString("F2", Cultura.PtBr)} {descricao}; " +
                    $"o Mercado Pago não devolveu ({r.Erro ?? "sem_detalhe"}). Valor retido: devolver ao cliente.";
                alvo.RegistrarMotivo(detalhe, agora);
                await pedidoRepository.AddEventoAsync(new PedidoEvento
                {
                    Id = Guid.NewGuid(),
                    PedidoId = pedido.Id,
                    Tipo = EventoEstornoFalhou,
                    Detalhes = detalhe,
                    UsuarioNome = "Mercado Pago",
                    Origem = Origem,
                    OcorridoEm = agora,
                }, ct);
                // #2211: dinheiro retido sem devolução avisa a equipe inscrita pelo WhatsApp.
                if (notificador is not null)
                    await new PublicadorAvisoEquipe(notificador).ProblemaNoPagamentoAsync(pedido.EmpresaId, pedido.Id,
                        pedido.ClienteNome, "o estorno automático falhou: o valor está retido e precisa ser devolvido",
                        $"estorno-falhou:{input.PagamentoExternoId}", ct);
                await unitOfWork.CommitAsync();
                logger.LogError("Estorno automatico falhou pedidoId={PedidoId} pagamento={Pagamento} erro={Erro}",
                    pedido.Id, input.PagamentoExternoId, r.Erro);
            }
            return (new(situacao, alvo.Id, pedido.Status, r.Erro ?? "sem_detalhe"), null, null, null);
        }

        var motivo = $"{marca} de {input.ValorPago.ToString("F2", Cultura.PtBr)} {descricao}; estorno {r.IdSolicitacao}";
        var resultado = await RecusarAsync(pedido, alvo, motivo, situacao, agora, ct);
        return (resultado, null, null, alvo.ConversaId);
    }

    /// <summary>
    /// O aviso do sinal é mensagem, não dinheiro: falha ao enfileirar só loga e não desfaz a confirmação do pagamento
    /// (senão o webhook responderia 500 e o Mercado Pago reenviaria em laço).
    /// </summary>
    private async Task AvisarSinalAsync(Guid empresaId, Guid pedidoId, ConfirmarPagamentoPedidoInput input, decimal restante, CancellationToken ct)
    {
        try
        {
            await avisoCliente!.EnfileirarAsync(Domain.Enums.Notifications.TipoEventoNotificacao.ComandaAtualizada,
                empresaId, pedidoId, $"sinal:{input.PagamentoExternoId}", ct, mensagem: TextoSinalRecebido(input.ValorPago, restante));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Aviso de sinal nao enfileirado pedidoId={PedidoId} pagamento={Pagamento}", pedidoId, input.PagamentoExternoId);
        }
    }

    /// <summary>Aviso ao cliente do sinal da encomenda pago pelo link (decisão do Felipe, 22/10).</summary>
    public static string TextoSinalRecebido(decimal sinal, decimal restante) =>
        $"Recebemos o sinal de {sinal.ToString("C", Cultura.PtBr)}. O restante de {restante.ToString("C", Cultura.PtBr)} fica para a entrega.";

    /// <summary>
    /// #1724-7: pagamento aprovado abaixo do valor da cobrança. Antes só era recusado e o dinheiro ficava retido no
    /// Mercado Pago sem recebimento nem caminho de devolução. Agora o valor entra como recebimento do Mercado Pago
    /// (<see cref="CobrancaPedido.RegistrarPagamentoAMenor"/> + <c>PedidoPagamento</c> com o id do pagamento), que o
    /// estorno online devolve, e conta no saldo: a próxima cobrança pede só o restante. O pedido não é confirmado
    /// (não muda de status, sem <c>pedido.pago</c> nem canhoto) e a cobrança original segue pendente com o motivo.
    /// A notificação repetida acha o registro pelo id do pagamento e não duplica.
    /// </summary>
    private async Task<ConfirmarPagamentoPedidoResult> ReterPagamentoAMenorAsync(PedidoEntity pedido, CobrancaPedido alvo,
        ConfirmarPagamentoPedidoInput input, Guid empresaId, DateTime agora, CancellationToken ct)
    {
        var motivo = $"valor_menor: pagamento {input.PagamentoExternoId} de {input.ValorPago.ToString("F2", Cultura.PtBr)} " +
                     $"para cobrança de {alvo.Valor.ToString("F2", Cultura.PtBr)}";
        var pagoEm = input.PagoEm ?? agora;
        var metodo = CobrancaPedido.MapearMetodo(input.MetodoPagamentoExterno, input.TipoPagamentoExterno);
        await cobrancaRepository.AddAsync(
            CobrancaPedido.RegistrarPagamentoAMenor(alvo, input.PagamentoExternoId, input.ValorPago, metodo, pagoEm, motivo), ct);
        await registrarPagamento.ExecuteAsync(new RegistrarPagamentoPedidoCommand(
            EmpresaId: empresaId,
            PedidoId: pedido.Id,
            Metodo: metodo,
            Valor: input.ValorPago,
            Referencia: input.PagamentoExternoId,
            Observacao: $"Mercado Pago, pagamento a menor da cobrança {alvo.Id}",
            RegistradoPorNome: "Mercado Pago",
            Origem: Origem,
            PermitirExcedente: true,
            ConfirmadoPeloProvedor: true,
            AprovadoNoProvedorEm: pagoEm), ct);
        return await RecusarAsync(pedido, alvo, motivo, SituacaoConfirmacaoPagamento.ValorMenor, agora, ct,
            $"{motivo}. Valor registrado como recebimento: devolva pelo estorno online ou use no restante do pedido.");
    }

    /// <summary>
    /// #1289: o pedido já está pago por outro pagamento quando alguma cobrança está <c>Paga</c> com outro id ou
    /// quando o saldo alocado (pagamentos menos devoluções, com os cupons; #2056) já cobre o total. O <c>FOR UPDATE</c> não carrega
    /// <c>Pagamentos</c>; a leitura com detalhes devolve a mesma instância rastreada, já com eles.
    /// </summary>
    private async Task<bool> JaPagoPorOutroPagamentoAsync(
        PedidoEntity pedido, IReadOnlyList<CobrancaPedido> cobrancas, ConfirmarPagamentoPedidoInput input,
        Guid empresaId, CancellationToken ct)
    {
        var alvo = EscolherCobranca(cobrancas, input);
        // #2056: a cobrança que MarcarPaga recusa (estornada, ou paga por outro pagamento) não recebe este. Sem link
        // novo depois da devolução integral, o webhook cai na estornada: devolver o novo, não 500 em laço.
        if (alvo is not null && (alvo.Status == StatusCobrancaPedido.Estornada
                || (alvo.Status == StatusCobrancaPedido.Paga && alvo.PagamentoExternoId != input.PagamentoExternoId)))
            return true;
        // O pagamento a menor registrado (#1724-7) não quita o pedido: conta pelo saldo logo abaixo.
        if (alvo?.Complementar != true && cobrancas.Any(c => c.Status == StatusCobrancaPedido.Paga
                && c.PagamentoExternoId != input.PagamentoExternoId && !c.RegistraPagamentoAMenor))
            return true;

        var comPagamentos = await pedidos.GetByIdWithDetailsAsync(empresaId, pedido.Id) ?? pedido;
        // #2056: mesma conta do GerarCobrancaPedidoUseCase. O TotalPago cru ainda conta o pagamento já devolvido
        // e o link reemitido depois da devolução integral seria estornado como duplicado.
        var alocado = saldoFinanceiro is not null
            ? (await saldoFinanceiro.ConsultarAsync(comPagamentos, ct)).Alocado : comPagamentos.TotalPago;
        // Preferência antiga paga depois de uma edição não vira complemento de valor diferente.
        return comPagamentos.Total.Valor > 0m && (alocado >= comPagamentos.Total.Valor
            || alvo?.Complementar == true && input.ValorPago > comPagamentos.Total.Valor - alocado);
    }

    private static CobrancaPedido? EscolherCobranca(IReadOnlyList<CobrancaPedido> cobrancas, ConfirmarPagamentoPedidoInput input)
    {
        if (!string.IsNullOrWhiteSpace(input.ReferenciaExterna))
            return cobrancas.FirstOrDefault(c => c.Provedor == input.Provedor && c.ReferenciaExterna == input.ReferenciaExterna);

        // O registro do pagamento a menor (#1724-7) não é link: nunca é a cobrança que um pagamento novo confirma.
        var online = cobrancas.Where(c => c.Provedor == input.Provedor && !c.RegistraPagamentoAMenor).ToList();
        var atual = online.FirstOrDefault(c => c.EstaPendente) ?? online.OrderByDescending(c => c.CriadaEm).FirstOrDefault();
        if (atual is null || input.ValorPago >= atual.Valor) return atual;

        // #1615: o link trocado (item a mais, sinal que virou total) continua pagável no Mercado Pago, e o
        // webhook não diz qual link foi pago. Valor menor que a cobrança atual e igual ao de uma substituída
        // é o link antigo: o dinheiro entra nela e o saldo fica para a entrega, em vez de ficar retido.
        return online.Where(c => EhLinkSubstituido(c) && c.Valor == input.ValorPago)
            .OrderByDescending(c => c.CriadaEm)
            .FirstOrDefault() ?? atual;
    }

    private static bool EhLinkSubstituido(CobrancaPedido c) =>
        c.Status is StatusCobrancaPedido.Cancelada or StatusCobrancaPedido.Expirada;

    private async Task<ConfirmarPagamentoPedidoResult> RecusarAsync(
        PedidoEntity pedido, CobrancaPedido alvo, string motivo, SituacaoConfirmacaoPagamento situacao, DateTime agora, CancellationToken ct,
        string? detalhes = null)
    {
        alvo.RegistrarMotivo(motivo, agora);
        await pedidoRepository.AddEventoAsync(new PedidoEvento
        {
            Id = Guid.NewGuid(),
            PedidoId = pedido.Id,
            Tipo = "pagamento_divergente",
            Detalhes = detalhes ?? motivo,
            UsuarioNome = "Mercado Pago",
            Origem = Origem,
            OcorridoEm = agora,
        }, ct);
        await unitOfWork.CommitAsync();

        logger.LogWarning("Pagamento nao confirmado pedidoId={PedidoId} cobrancaId={CobrancaId} motivo={Motivo}",
            pedido.Id, alvo.Id, motivo);
        return new(situacao, alvo.Id, pedido.Status);
    }
}
