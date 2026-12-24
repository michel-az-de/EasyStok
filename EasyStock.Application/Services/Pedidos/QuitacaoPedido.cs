using EasyStock.Application.Events.Pedidos;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Operacao;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Services.Notifications;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Entities.Operacao;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Enums.Pagamentos;
using EasyStock.Domain.Sales;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.Services.Pedidos;

/// <param name="PreferenciasSubstituidas">#1717-8: links online cancelados pela quitação; expiram no provedor depois do commit.</param>
public sealed record EfeitosQuitacao(PedidoPagoOperacao? Pago, ImpressaoPendenteOperacao? Impressao,
    IReadOnlyList<string>? PreferenciasSubstituidas = null);

// O marco permanece na trilha mesmo quando a baixa é desfeita: uma correção não manda
// outro "recebemos seu pagamento" nem imprime outra via automaticamente (#1255).
public sealed class QuitacaoPedido(
    IPedidoRepository pedidos,
    ICobrancaPedidoRepository cobrancas,
    IConversaRepository conversas,
    IImpressaoPendenteRepository impressoes,
    IPublicadorEventoIntegracao publicador,
    IOperacaoEventPublisher eventos,
    CalculadoraInicioPrevistoPedido inicioPrevisto,
    SaldoFinanceiroPedido? saldos = null,
    ExpiracaoPreferenciaMercadoPago? expiracao = null,
    INotificadorService? notificador = null,
    EasyStock.Application.Ports.Output.Persistence.IContaReceberRepository? contasReceber = null,
    EasyStock.Application.UseCases.Financeiro.Pagamentos.RemocaoCobrancaPix? remocaoPix = null)
{
    /// <summary>#3759: Pix da Efi que a conta do pedido deixou obsoleto nesta operacao; sai em <see cref="PublicarAsync"/>, depois do commit.</summary>
    public List<EasyStock.Application.UseCases.Financeiro.Pagamentos.CobrancaPixObsoleta> CobrancasPixARemover { get; } = [];

    public const string Marco = "quitacao_confirmada";

    /// <summary>#4044: origem do marco quando a baixa da conta a receber quita o pedido.</summary>
    public const string OrigemContaReceber = "conta_receber";

    public async Task<bool> PodeReceberSinalManualAsync(Pedido pedido, CancellationToken ct)
    {
        if (pedido.StatusEnum != StatusPedido.AguardandoPagamento
            || !PlanoPagamentoEncomenda.TemSinal(pedido.AgendadoParaEm, pedido.CriadoEm)) return false;
        var lista = (await cobrancas.ListarDoPedidoAsync(pedido.EmpresaId, pedido.Id, ct))
            .Where(c => c.EmpresaId == pedido.EmpresaId && c.PedidoId == pedido.Id && c.EstaPendente).ToList();
        return lista.Any(c => !c.EhOnline) && !lista.Any(c => c.EhOnline);
    }

    public async Task<PedidoMudouStatusOperacao?> ConfirmarSinalManualAsync(Pedido pedido, PedidoPagamento pagamento, CancellationToken ct)
    {
        if (!await PodeReceberSinalManualAsync(pedido, ct)) return null;
        var alocado = saldos is not null ? (await saldos.ConsultarAsync(pedido, ct)).Alocado : pedido.TotalPago;
        if (alocado < PlanoPagamentoEncomenda.Sinal(pedido.Total.Valor)) return null;
        var anterior = pedido.Status;
        pedido.MudarStatus(pedido.RequerAprovacao ? StatusPedido.AguardandoAprovacaoBaba : StatusPedido.Aguardando);
        await inicioPrevisto.AplicarNaFilaAsync(pedido, ct);
        await publicador.PublicarAsync(pedido.EmpresaId, "pedido.mudou_status", "pedido", pedido.Id,
            new PedidoMudouStatusEvent(pedido.Id, pedido.EmpresaId, pedido.LojaId, anterior, pedido.Status,
                "manual", pagamento.RegistradoPorUserId, pagamento.RegistradoPorNome, pagamento.PagoEm),
            correlationId: pedido.Id.ToString(), ct: ct);
        return new(pedido.Id, anterior, pedido.Status);
    }

    public Task<EfeitosQuitacao?> ConcluirManualAsync(Pedido pedido, PedidoPagamento pagamento, CancellationToken ct) =>
        ConcluirAsync(pedido, new($"manual-{pagamento.Id:N}", pagamento.Valor, pagamento.Metodo, pagamento.PagoEm), ct);

    /// <summary>
    /// #4044: a baixa da conta a receber do pedido zerou o saldo. Roda o mesmo miolo da quitação manual; o que entrou
    /// pela conta não vira valor pago da cobrança (o saldo já o soma como <c>RecebidoPelaConta</c>).
    /// </summary>
    public Task<EfeitosQuitacao?> ConcluirPelaContaAsync(Pedido pedido, PagamentoParcela baixa, CancellationToken ct) =>
        pedido.StatusEnum == StatusPedido.Cancelado || pedido.QuitadoHistorico
            ? Task.FromResult<EfeitosQuitacao?>(null)
            : ConcluirAsync(pedido, new($"conta-{baixa.Id:N}", baixa.Valor, baixa.Metodo, baixa.DataPagamento,
                OrigemContaReceber, ImprimePelaConta(pedido)), ct);

    // #4044: o entregue pago depois não imprime na cozinha; a cliente recebe o "Pago" e a equipe o aviso.
    private static bool ImprimePelaConta(Pedido pedido) => pedido.StatusEnum != StatusPedido.Entregue;

    private sealed record Recebimento(string IdExterno, decimal Valor, string Metodo, DateTime PagoEm,
        string? Origem = null, bool Imprimir = true);

    private async Task<EfeitosQuitacao?> ConcluirAsync(Pedido pedido, Recebimento pagamento, CancellationToken ct)
    {
        var saldo = saldos is null ? null : await saldos.ConsultarAsync(pedido, ct);
        if (pedido.Total.Valor <= 0 || (saldo?.Alocado ?? pedido.TotalPago) < pedido.Total.Valor || pedido.Origem == "balcao") return null;
        if (await pedidos.ExisteEventoAsync(pedido.EmpresaId, pedido.Id, Marco, ct)) return null;
        var lista = await cobrancas.ListarDoPedidoAsync(pedido.EmpresaId, pedido.Id, ct);
        var pagoOnline = lista.Where(c => c.EhOnline && c.Status == StatusCobrancaPedido.Paga)
            .Sum(c => c.ValorPago ?? 0m);
        // #3920: o que a loja não recebeu à mão (Mercado Pago e iFood) não entra na cobrança manual.
        var pagoPorFora = pagoOnline + pedido.RecebidoPeloIfood;
        var aCobrar = pedido.Total.Valor - pagoPorFora - (saldo?.CupomAplicado ?? 0) + (saldo?.ConvertidoEmCupom ?? 0) + (saldo?.Devolvido ?? 0)
            - (saldo?.RecebidoPelaConta ?? 0); // #3802: o que entrou pela baixa da conta já cobre parte do pedido
        // Pedido todo pago no iFood com gorjeta à mão: não havia o que cobrar, a cobrança é o próprio recebimento.
        if (aCobrar <= 0m) aCobrar = pagamento.Valor;
        var manual = lista.FirstOrDefault(c => c.EstaPendente && !c.EhOnline);
        if (manual is null)
        {
            var conversaId = lista.Select(c => c.ConversaId).FirstOrDefault(id => id is not null)
                ?? await conversas.ObterIdPorPedidoAsync(pedido.EmpresaId, pedido.Id, ct);
            manual = CobrancaPedido.CriarNaEntrega(pedido.EmpresaId, pedido.Id, aCobrar, pagamento.PagoEm, conversaId);
            await cobrancas.AddAsync(manual, ct);
        }
        // A pendente pode ter nascido com o pedido inteiro, antes do iFood; paga a menor, a esteira a leria como sem pagamento.
        else if (pedido.RecebidoPeloIfood > 0m || saldo?.RecebidoPelaConta > 0m) manual.AjustarValorManual(aCobrar);
        manual.MarcarPaga(pagamento.IdExterno, pedido.TotalPago - pagoPorFora, pagamento.Metodo, pagamento.PagoEm);
        var substituidas = new List<string>();
        foreach (var outra in lista.Where(c => c.EstaPendente && c.Id != manual.Id))
        {
            outra.Cancelar("quitacao_manual", pagamento.PagoEm);
            if (outra is { EhOnline: true, ReferenciaExterna: { } preferencia }) substituidas.Add(preferencia);
        }
        var efeitos = await PrepararAsync(pedido, manual, pagamento.PagoEm, ct, pagamento.Origem, pagamento.Imprimir);
        return substituidas.Count == 0 ? efeitos : (efeitos ?? new(null, null)) with { PreferenciasSubstituidas = substituidas };
    }

    public async Task<EfeitosQuitacao?> PrepararAsync(Pedido pedido, CobrancaPedido cobranca, DateTime agora, CancellationToken ct,
        string? origem = null, bool imprimir = true)
    {
        var alocado = saldos is not null ? (await saldos.ConsultarAsync(pedido, ct)).Alocado : pedido.TotalPago;
        if (pedido.Total.Valor <= 0 || alocado < pedido.Total.Valor) return null;
        if (await pedidos.ExisteEventoAsync(pedido.EmpresaId, pedido.Id, Marco, ct)) return null;
        await pedidos.AddEventoAsync(new PedidoEvento
        {
            Id = Guid.NewGuid(), PedidoId = pedido.Id, Tipo = Marco, OcorridoEm = agora,
            Origem = origem ?? (cobranca.EhOnline ? "mercadopago" : "manual"), Detalhes = "Pedido quitado. Confirmação emitida uma vez."
        });
        var conversaId = cobranca.ConversaId ?? await conversas.ObterIdPorPedidoAsync(pedido.EmpresaId, pedido.Id, ct);
        await publicador.PublicarAsync(pedido.EmpresaId, PedidoPagoEvent.TipoEvento, "pedido", pedido.Id,
            new PedidoPagoEvent(pedido.Id, pedido.EmpresaId, pedido.LojaId, pedido.ClienteId, conversaId, cobranca.Id,
                cobranca.Provedor, cobranca.PagamentoExternoId!, cobranca.MetodoPagamento!, cobranca.ValorPago!.Value,
                pedido.Status, agora), correlationId: pedido.Id.ToString(), ct: ct);
        return new(new PedidoPagoOperacao(pedido.Id, CodigoCurto.De(pedido.Id),
            pedido.ClienteNome, pedido.Total.Valor, pedido.AgendadoParaEm), await CanhotoDaQuitacaoAsync(pedido, agora, imprimir, ct));
    }

    /// <summary>
    /// #3168: o pedido que já tem canhoto (entrou na fila a receber ou foi reimpresso) não ganha outro na quitação; a equipe ainda
    /// precisa saber que ele foi pago. Só os caminhos de quitação passam aqui, depois do saldo e do marco (#3002).
    /// </summary>
    private async Task<ImpressaoPendenteOperacao?> CanhotoDaQuitacaoAsync(Pedido pedido, DateTime agora, bool imprimir, CancellationToken ct)
    {
        var impressao = imprimir ? await PrepararCanhotoAsync(pedido, agora, ct) : null;
        if (impressao is null && notificador is not null)
            await new PublicadorAvisoEquipe(notificador).PedidoComCanhotoAsync(
                pedido.EmpresaId, pedido.Id, pedido.ClienteNome, pedido.Total.Valor, ct, pagoDepois: true);
        return impressao;
    }

    /// <param name="aReceber">#3002: quanto falta receber quando o pedido entra na fila sem pagar; zero é quitado.</param>
    /// <param name="avisarEquipe">#3539: falso quando quem chama já manda o aviso do registro, com os mesmos dados.</param>
    public async Task<ImpressaoPendenteOperacao?> PrepararCanhotoAsync(
        Pedido pedido, DateTime agora, CancellationToken ct, decimal aReceber = 0m, bool avisarEquipe = true)
    {
        if (await impressoes.ExisteCanhotoAsync(pedido.EmpresaId, pedido.Id, ct)) return null;
        var canhoto = ImpressaoPendente.CriarCanhoto(pedido.EmpresaId, pedido.LojaId, pedido.Id, agora);
        await impressoes.AddAsync(canhoto, ct);
        // #2211: todo pedido com canhoto avisa a equipe inscrita, com o canhoto em imagem.
        if (avisarEquipe && notificador is not null)
            await new PublicadorAvisoEquipe(notificador).PedidoComCanhotoAsync(
                pedido.EmpresaId, pedido.Id, pedido.ClienteNome, pedido.Total.Valor, ct, aReceber);
        return new(canhoto.Id, pedido.Id);
    }

    public async Task<EfeitosQuitacao?> PrepararCreditoAsync(Pedido pedido, Guid conversaId, DateTime agora, CancellationToken ct)
    {
        if (saldos is null || (await saldos.ConsultarAsync(pedido, ct)).Alocado < pedido.Total.Valor
            || await pedidos.ExisteEventoAsync(pedido.EmpresaId, pedido.Id, Marco, ct)) return null;
        await pedidos.AddEventoAsync(new PedidoEvento { Id = Guid.NewGuid(), PedidoId = pedido.Id, Tipo = Marco,
            OcorridoEm = agora, Origem = "cupom_cliente", Detalhes = "Pedido quitado com crédito do cliente." });
        await publicador.PublicarAsync(pedido.EmpresaId, PedidoPagoEvent.TipoEvento, "pedido", pedido.Id,
            new PedidoPagoEvent(pedido.Id, pedido.EmpresaId, pedido.LojaId, pedido.ClienteId, conversaId, Guid.Empty,
                "credito_cliente", "cupom", "cupom", 0m, pedido.Status, agora), correlationId: pedido.Id.ToString(), ct: ct);
        return new(new PedidoPagoOperacao(pedido.Id, CodigoCurto.De(pedido.Id),
            pedido.ClienteNome, pedido.Total.Valor, pedido.AgendadoParaEm), await CanhotoDaQuitacaoAsync(pedido, agora, true, ct));
    }

    /// <summary>
    /// #2578: desfaz o <see cref="ConfirmarSinalManualAsync"/> quando um pagamento sai da encomenda. Sem preparo
    /// iniciado, com cobrança manual e o alocado abaixo do sinal, o pedido sai da fila e volta a aguardar pagamento
    /// (decisão do Felipe, 14/11). Pedido de balcão, sem cobrança manual, nunca entrou por aqui e fica como está.
    /// </summary>
    public async Task<PedidoMudouStatusOperacao?> ReverterSinalManualAsync(Pedido pedido, string? origem, Guid? usuarioId,
        string? usuarioNome, DateTime agora, CancellationToken ct)
    {
        if (!PedidoStateMachine.PodeDesfazerPagamento(pedido.StatusEnum)
            || !PlanoPagamentoEncomenda.TemSinal(pedido.AgendadoParaEm, pedido.CriadoEm)) return null;
        var lista = await cobrancas.ListarDoPedidoAsync(pedido.EmpresaId, pedido.Id, ct);
        if (!lista.Any(c => c.EmpresaId == pedido.EmpresaId && c.PedidoId == pedido.Id && !c.EhOnline)) return null;
        var alocado = saldos is not null ? (await saldos.ConsultarAsync(pedido, ct)).Alocado : pedido.TotalPago;
        if (alocado >= PlanoPagamentoEncomenda.Sinal(pedido.Total.Valor)) return null;
        var anterior = pedido.Status;
        pedido.VoltarParaAguardandoPagamento();
        await publicador.PublicarAsync(pedido.EmpresaId, "pedido.mudou_status", "pedido", pedido.Id,
            new PedidoMudouStatusEvent(pedido.Id, pedido.EmpresaId, pedido.LojaId, anterior, pedido.Status,
                origem ?? "web", usuarioId, usuarioNome, agora),
            correlationId: pedido.Id.ToString(), ct: ct);
        return new(pedido.Id, anterior, pedido.Status);
    }

    public async Task ReabrirManualAsync(Pedido pedido, DateTime agora, Guid? usuarioId, CancellationToken ct)
    {
        // #3759: o saldo voltou ao pedido; a conta a receber dele volta a cobrar (antes do commit do chamador).
        await ContaReceberDoPedido.AjustarAoSaldoAsync(contasReceber, saldos, pedido, usuarioId, CobrancasPixARemover, ct);
        if (pedido.TotalPago >= pedido.Total.Valor) return;
        var lista = await cobrancas.ListarDoPedidoAsync(pedido.EmpresaId, pedido.Id, ct);
        foreach (var c in lista.Where(c => !c.EhOnline && c.Status == StatusCobrancaPedido.Paga))
            c.ReabrirPagamentoManual(agora);
    }

    public async Task PublicarAsync(Guid empresaId, EfeitosQuitacao? efeito, CancellationToken ct, PedidoMudouStatusOperacao? mudanca = null)
    {
        if (mudanca is not null) await eventos.PublicarAsync(EventosOperacao.PedidoMudouStatus, empresaId, mudanca, ct);
        if (efeito?.Pago is { } pago) await eventos.PublicarAsync(EventosOperacao.PedidoPago, empresaId, pago, ct);
        if (efeito?.Impressao is { } impressao) await eventos.PublicarAsync(EventosOperacao.ImpressaoPendente, empresaId, impressao, ct);
        if (efeito?.PreferenciasSubstituidas is { Count: > 0 } preferencias && expiracao is not null)
            await expiracao.ExpirarAsync(preferencias, ct);
        if (CobrancasPixARemover.Count > 0 && remocaoPix is not null)
        {
            await remocaoPix.RemoverAsync(CobrancasPixARemover.ToArray()); // #3784: sem o token da requisicao
            CobrancasPixARemover.Clear();
        }
    }
}
