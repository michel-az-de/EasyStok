using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Notifications;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.UseCases.Atendimento.Inbox;
using EasyStock.Application.UseCases.CriarPedido;
using EasyStock.Application.UseCases.CancelarPedido;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Enums.Pagamentos;
using EasyStock.Domain.Enums.Notifications;
using EasyStock.Domain.Sales;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.UseCases.Pedidos.Cobranca;

public enum ResultadoExpiracaoCobranca
{
    /// <summary>A cobrança já não está pendente ou ainda não venceu.</summary>
    Ignorada = 1,

    /// <summary>Cobrança expirada; o pedido já tinha saído de <c>AguardandoPagamento</c>.</summary>
    Expirada = 2,

    /// <summary>Tentativa 2 gerada e link enviado na conversa.</summary>
    Reemitida = 3,

    /// <summary>Pedido cancelado com motivo <c>pagamento_expirado</c> e vaga liberada.</summary>
    PedidoCancelado = 4,

    /// <summary>S32: o Mercado Pago tinha um pagamento aprovado (webhook perdido); o pedido foi confirmado.</summary>
    ConfirmadaPelaConsulta = 5,

    /// <summary>
    /// I3.2: a credencial atual não alcança a conta da cobrança (trocada, ausente ou recusada). Nada expira e
    /// nada é cancelado; a cobrança sai da varredura até a credencial voltar.
    /// </summary>
    AguardandoCredencial = 6,

    /// <summary>
    /// #1717-3 (decisão do Felipe, #1889): link vencido na última tentativa. A cobrança expira, o pedido continua
    /// <c>AguardandoPagamento</c> e a conversa recebe o aviso; a atendente reemite ou cancela. #4072: no pedido do
    /// site abandonado (sem pagamento, com a conversa aberta e sem fala pendente depois do primeiro link), o resultado é
    /// <see cref="PedidoCancelado"/>.
    /// </summary>
    AguardandoAtendente = 7,

    /// <summary>#2992: o cliente desistiu do pedido na conversa. Sem link novo, sem cancelamento.</summary>
    ClienteDesistiu = 8,
}

/// <summary>
/// Regra do <c>CobrancaPedidoJob</c> para uma cobrança vencida (S11). Roda no escopo do job, um item por
/// vez, com o tenant da cobrança ligado.
///
/// <list type="bullet">
///   <item>Pedido fora de <c>AguardandoPagamento</c> (pago, na fila na entrega, cancelado): só expira a cobrança.</item>
///   <item>Tentativa 1 e pedido da conversa: gera a tentativa 2 e envia o link na conversa.</item>
///   <item>Tentativa 2 e pedido que o cliente fez no site, com conversa aberta (decisão do Felipe, 23/12/2026, #4072): sem
///     pagamento, nem em análise no Mercado Pago, e sem fala do cliente ou da loja depois do primeiro link (a que a assistente respondeu não conta), cancela, avisa na conversa e a encerra.</item>
///   <item>Demais casos da tentativa 2 com conversa (#1717-3, decisão do Felipe em #1889): não cancela. A cobrança expira,
///     o pedido fica <c>AguardandoPagamento</c> e a conversa recebe o aviso; a atendente reemite ou cancela.</item>
///   <item>Pedido sem conversa: <see cref="CancelarPedidoUseCase"/> com motivo <c>pagamento_expirado</c>
///     e libera a vaga (pelo próprio <see cref="CancelarPedidoUseCase"/>, #1506). Aviso ao cliente do site: S13.</item>
/// </list>
///
/// <para>
/// S32: antes de expirar, consulta <c>GET v1/payments/search?external_reference=</c> para pegar webhook
/// perdido; pagamento aprovado confirma pelo <see cref="ConfirmarPagamentoPedidoUseCase"/> e nada expira.
/// Falha nessa consulta propaga: sem saber se o cliente pagou, o job não cancela e tenta na próxima rodada.
/// </para>
/// </summary>
public sealed class ProcessarCobrancaVencidaUseCase(
    IPedidoStorefrontRepository pedidoRepository,
    ICobrancaPedidoRepository cobrancaRepository,
    IConversaRepository conversas,
    GerarCobrancaPedidoUseCase gerarCobranca,
    CancelarPedidoUseCase cancelarPedido,
    AvisoCobrancaConversa aviso,
    IMercadoPagoClient mercadoPagoClient,
    ConfirmarPagamentoPedidoUseCase confirmarPagamento,
    ITenantContextAccessor tenantContext,
    IUnitOfWork unitOfWork,
    TimeProvider relogio,
    ILogger<ProcessarCobrancaVencidaUseCase> logger,
    IOperacaoEventPublisher operacaoEventos,
    INotificadorService notificador,
    EncerrarConversasVencidasUseCase encerramento,
    IPedidoRepository pedidos,
    SaldoFinanceiroPedido? saldos = null)
{
    public const string MotivoCancelamento = "pagamento_expirado";

    public async Task<ResultadoExpiracaoCobranca> ExecuteAsync(CobrancaPedidoVencida item, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        tenantContext.SetCurrentTenant(item.EmpresaId);

        if (await CredencialNaoAlcancaAsync(item, ct))
        {
            await MarcarAguardandoCredencialAsync(item, ct);
            logger.LogWarning("Cobranca vencida aguardando credencial cobrancaId={CobrancaId} pedidoId={PedidoId}",
                item.CobrancaId, item.PedidoId);
            return ResultadoExpiracaoCobranca.AguardandoCredencial;
        }

        var pagamento = await ConferirPagamentoPerdidoAsync(item, ct);
        if (pagamento.Confirmado)
        {
            logger.LogInformation("Cobranca vencida confirmada pela consulta cobrancaId={CobrancaId} pedidoId={PedidoId}",
                item.CobrancaId, item.PedidoId);
            return ResultadoExpiracaoCobranca.ConfirmadaPelaConsulta;
        }

        // #4072: pagamento em análise, ou aprovado e ainda sem conciliar, pode virar dinheiro: o sistema não cancela.
        var pagamentoEmAberto = pagamento.Situacao is ConferirPagamentoPedidoUseCase.SituacaoEmProcessamento
            or ConferirPagamentoPedidoUseCase.SituacaoNaoConciliado;

        // #3842: expirar o link e cancelar a corrida no provedor não se desfazem; só saem depois do commit definitivo.
        var aposCommit = new List<Func<Task>>();
        string? cliente = null;
        var (resultado, conversaId, link, linkEm) = await unitOfWork.ExecuteInTransactionSemRetryAsync(
            async token => await ProcessarNoLockAsync(item, pagamentoEmAberto, aposCommit, nome => cliente = nome, token), ct);

        foreach (var acao in aposCommit)
        {
            try { await acao(); }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Efeito externo do cancelamento falhou cobrancaId={CobrancaId} pedidoId={PedidoId}",
                    item.CobrancaId, item.PedidoId);
            }
        }

        if (resultado == ResultadoExpiracaoCobranca.PedidoCancelado)
            await operacaoEventos.PublicarAsync(EventosOperacao.PedidoMudouStatus, item.EmpresaId,
                new PedidoMudouStatusOperacao(item.PedidoId, StatusPedidoMapper.AguardandoPagamento, StatusPedidoMapper.Cancelado), CancellationToken.None);

        var agora = relogio.GetUtcNow().UtcDateTime;
        if (conversaId is { } conversa)
        {
            if (resultado == ResultadoExpiracaoCobranca.Reemitida && link is not null)
                await aviso.EnviarAsync(item.EmpresaId, conversa, AvisoCobrancaConversa.TextoNovoLink(link), agora, CancellationToken.None);
            else if (resultado == ResultadoExpiracaoCobranca.PedidoCancelado)
            {
                // #4072: só encerra depois que o aviso saiu; sem ele, o cliente ainda não sabe e a conversa fica com a equipe.
                // Fala sem resposta depois do primeiro link também segura a conversa.
                if (await aviso.EnviarAsync(item.EmpresaId, conversa, AvisoCobrancaConversa.TextoPedidoCancelado(item.PedidoId), agora, CancellationToken.None))
                    await encerramento.EncerrarPorPedidoCanceladoAsync(item.EmpresaId, conversa, linkEm, CancellationToken.None);
                else
                    await AvisarCancelamentoNaoEnviadoAsync(item, cliente);
            }
            else if (resultado == ResultadoExpiracaoCobranca.AguardandoAtendente)
                await aviso.EnviarAsync(item.EmpresaId, conversa, AvisoCobrancaConversa.TextoLinkVencidoAguardandoAtendente, agora, CancellationToken.None);
        }

        logger.LogInformation("Cobranca vencida cobrancaId={CobrancaId} pedidoId={PedidoId} resultado={Resultado}",
            item.CobrancaId, item.PedidoId, resultado);
        return resultado;
    }

    /// <summary>#4072: o pedido saiu e o cliente não soube; chama a equipe uma vez (a chave é a cobrança).</summary>
    private Task AvisarCancelamentoNaoEnviadoAsync(CobrancaPedidoVencida item, string? cliente) =>
        new PublicadorAvisoEquipe(notificador).ProblemaNoPagamentoDepoisDoCommitAsync(unitOfWork, logger, item.EmpresaId,
            item.PedidoId, cliente, "o pedido foi cancelado por falta de pagamento, mas não confirmamos que o cliente foi avisado",
            $"cancel:{item.CobrancaId:N}");

    /// <summary>
    /// I3.2 (invariante 4): sem credencial, com credencial recusada ou com credencial de outra conta, a busca
    /// por pagamento voltaria vazia e o job cancelaria um pedido pago. Instabilidade do provedor (5xx, timeout)
    /// não entra aqui: propaga e o job tenta na próxima rodada.
    /// </summary>
    private async Task<bool> CredencialNaoAlcancaAsync(CobrancaPedidoVencida item, CancellationToken ct)
    {
        return await ConferirPagamentoPedidoUseCase.CredencialNaoAlcancaAsync(mercadoPagoClient, item, ct);
    }

    private async Task MarcarAguardandoCredencialAsync(CobrancaPedidoVencida item, CancellationToken ct)
    {
        var cobrancas = await cobrancaRepository.ListarDoPedidoAsync(item.EmpresaId, item.PedidoId, ct);
        var cobranca = cobrancas.FirstOrDefault(c => c.Id == item.CobrancaId);
        if (cobranca is null || !cobranca.EstaPendente) return;
        cobranca.AguardarCredencial(relogio.GetUtcNow().UtcDateTime);
        await unitOfWork.CommitAsync();
    }

    /// <summary>Confirma o pagamento aprovado que o webhook não entregou, do mais novo para o mais antigo, e diz o que achou.</summary>
    private Task<ConferirPagamentoPedidoResult> ConferirPagamentoPerdidoAsync(CobrancaPedidoVencida item, CancellationToken ct) =>
        ConferirPagamentoPedidoUseCase.ConsultarAsync(mercadoPagoClient, confirmarPagamento, item, ct);

    private async Task<bool> ClienteDesistiuDoPedidoAsync(CobrancaPedidoVencida item, Guid conversaId, Guid pedidoId, CancellationToken ct) =>
        (await conversas.ObterPorIdAsync(item.EmpresaId, conversaId, ct))?.ClienteDesistiuDoPedido(pedidoId) == true;

    /// <param name="aoCancelar">#4106: recebe o primeiro nome lido sob o lock, para o alerta de aviso que não saiu.</param>
    private async Task<(ResultadoExpiracaoCobranca, Guid?, string?, DateTime LinkEm)> ProcessarNoLockAsync(
        CobrancaPedidoVencida item, bool pagamentoEmAberto, ICollection<Func<Task>> aposCommit, Action<string?> aoCancelar, CancellationToken ct)
    {
        var agora = relogio.GetUtcNow().UtcDateTime;
        var pedido = await pedidoRepository.GetForUpdateAsync(item.EmpresaId, item.PedidoId, ct);
        if (pedido is null || pedido.EmpresaId != item.EmpresaId)
            return (ResultadoExpiracaoCobranca.Ignorada, null, null, default);

        var cobrancas = await cobrancaRepository.ListarDoPedidoAsync(item.EmpresaId, item.PedidoId, ct);
        var cobranca = cobrancas.FirstOrDefault(c => c.Id == item.CobrancaId);
        if (cobranca is null || !cobranca.Venceu(agora))
            return (ResultadoExpiracaoCobranca.Ignorada, null, null, default);

        cobranca.Expirar(agora);

        if (pedido.StatusEnum != StatusPedido.AguardandoPagamento)
        {
            await unitOfWork.CommitAsync();
            return (ResultadoExpiracaoCobranca.Expirada, null, null, cobranca.CriadaEm);
        }

        // #2992: o cliente desistiu do pedido na conversa. A equipe já foi avisada na entrada; aqui não há
        // link novo, aviso de link vencido nem cancelamento. O pedido segue AguardandoPagamento.
        if (cobranca.ConversaId is { } conversaDaCobranca && await ClienteDesistiuDoPedidoAsync(item, conversaDaCobranca, pedido.Id, ct))
        {
            await unitOfWork.CommitAsync();
            return (ResultadoExpiracaoCobranca.ClienteDesistiu, null, null, cobranca.CriadaEm);
        }

        if (cobranca.Tentativa < CobrancaPedido.TentativaMaxima && cobranca.ConversaId is { } conversaId)
        {
            var nova = await gerarCobranca.ExecuteAsync(
                // Complementar reemite pelo saldo (#1719): como cobrança comum, o cupom já abatido voltava ao link.
                new GerarCobrancaPedidoInput(item.EmpresaId, item.PedidoId, conversaId, cobranca.Tentativa + 1,
                    CobrarSaldo: cobranca.Complementar), ct);
            return (ResultadoExpiracaoCobranca.Reemitida, conversaId, nova.LinkPagamento, cobranca.CriadaEm);
        }

        // #1717-3: pedido da conversa não é cancelado pelo job ("avisa, não trava"). Fica aguardando a atendente.
        // Decisão nova do Felipe, 23/12/2026 (#4072), só para pedido do site: o segundo link vencido cancela.
        // #1889 (decisão do Felipe, 21/10): a equipe é chamada pelo sino na mesma transação; com a conversa encerrada
        // o aviso ao cliente não sai, e sem isso ninguém ficava sabendo.
        // #1724-7: o pedido do site com pagamento a menor registrado tem dinheiro recebido; o sistema não o cancela
        // (exigiria a dona) e a equipe decide o acerto: cobrar o restante ou devolver.
        // #4072: pagamento em análise espera a equipe também no pedido sem conversa.
        if (pagamentoEmAberto || cobrancas.Any(c => c.RegistraPagamentoAMenor && c.Status == StatusCobrancaPedido.Paga)
            || (cobranca.ConversaId is { } daConversa && !await SiteAbandonadoAsync(pedido, cobrancas, daConversa, ct)))
        {
            await AvisarEquipeAsync(pedido, cobranca, ct);
            await unitOfWork.CommitAsync();
            return (ResultadoExpiracaoCobranca.AguardandoAtendente, cobranca.ConversaId, null, cobranca.CriadaEm);
        }

        await cancelarPedido.ExecuteAsync(new CancelarPedidoCommand(
            item.EmpresaId, item.PedidoId, UsuarioNome: "Sistema", Motivo: MotivoCancelamento, Origem: "sistema",
            SoSeAguardandoPagamento: true),
            publicarOperacao: false, // O evento de UI espera o commit da transação externa.
            aposCommitExterno: aposCommit);
        aoCancelar(NomesDeContato.PrimeiroNome(pedido.ClienteNome));
        return (ResultadoExpiracaoCobranca.PedidoCancelado, cobranca.ConversaId, null, PrimeiroLink(cobrancas));
    }

    /// <summary>
    /// #4072: pedido que o cliente fez no site (<see cref="OrigemPedido.FeitoPeloClienteNoSite"/>), sem pagamento nenhum (a mesma
    /// regra do cancelamento), com a conversa aberta e sem fala pendente depois do primeiro link. Conversa já encerrada fica com a
    /// equipe: o aviso de cancelamento não chegaria ao cliente.
    /// </summary>
    private async Task<bool> SiteAbandonadoAsync(EasyStock.Domain.Entities.Pedido pedido,
        IReadOnlyList<CobrancaPedido> cobrancas, Guid conversaId, CancellationToken ct)
    {
        if (pedido.Origem is not (OrigemPedido.Storefront or OrigemPedido.StorefrontGuest)
            || await pedidos.ExisteEventoAsync(pedido.EmpresaId, pedido.Id, PedidoEvento.TipoCriado, ct)) return false;
        var saldo = saldos is null ? null : await saldos.ConsultarAsync(pedido, ct);
        if (EfeitosCancelamentoPedido.TemPagamento(pedido.TotalPago,
                cobrancas.Any(c => c.Status == StatusCobrancaPedido.Paga), saldo?.Alocado)) return false;
        var conversa = await conversas.ObterPorIdAsync(pedido.EmpresaId, conversaId, ct);
        return conversa is { EstaAberta: true }
            && !await EncerrarConversasVencidasUseCase.EsperaAEquipeAsync(conversas, pedido.EmpresaId, conversaId, PrimeiroLink(cobrancas), ct);
    }

    private static DateTime PrimeiroLink(IReadOnlyList<CobrancaPedido> cobrancas) => cobrancas.Min(c => c.CriadaEm);

    public static string CorrelacaoAvisoEquipe(Guid cobrancaId) => $"cobranca-aguardando-equipe:{cobrancaId:N}";

    // Sem usuarioId: vale a audiência da rotina. Só primeiro nome e referência, como os avisos do Balcão.
    private async Task AvisarEquipeAsync(EasyStock.Domain.Entities.Pedido pedido, CobrancaPedido cobranca, CancellationToken ct)
    {
        var payload = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["nome"] = NomesDeContato.PrimeiroNome(pedido.ClienteNome, AvisoEquipeNoAparelho.NomeSemContato),
            ["referencia"] = CodigoCurto.De(pedido.Id),
            [NotificadorService.ChaveIdempotenciaPayload] = CorrelacaoAvisoEquipe(cobranca.Id),
        });
        await notificador.EnfileirarEventoAsync(TipoEventoNotificacao.CobrancaAguardandoEquipe, pedido.EmpresaId, payload,
            pedido.Id, ct, CorrelacaoAvisoEquipe(cobranca.Id));
        // #2211: o WhatsApp da equipe inscrita.
        await new PublicadorAvisoEquipe(notificador).ProblemaNoPagamentoAsync(pedido.EmpresaId, pedido.Id,
            pedido.ClienteNome, "o link de pagamento venceu sem pagamento", $"vencida:{cobranca.Id:N}", ct);
    }
}
