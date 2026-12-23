using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Domain.Financeiro;

namespace EasyStock.Application.Services.Pedidos;

public sealed record SaldoFinanceiroComanda(decimal Recebido, decimal Devolvido, decimal ConvertidoEmCupom, decimal CupomAplicado, decimal Reservado, decimal DevolvidoDoIfood = 0m,
    decimal RecebidoPelaConta = 0m)
{
    /// <summary>
    /// O que já cobre o pedido. #3802: inclui o que entrou pela baixa da conta a receber dele (<see cref="RecebidoPelaConta"/>),
    /// que não é pagamento do pedido: não entra em <see cref="Recebido"/> nem no teto de estorno em dinheiro.
    /// </summary>
    public decimal Alocado => AlocadoPeloPedido + RecebidoPelaConta;

    /// <summary>#3802: o alocado sem a baixa da conta: a base da própria conta (sem circularidade) e da devolução do que o pedido recebeu.</summary>
    public decimal AlocadoPeloPedido => Recebido - Devolvido - ConvertidoEmCupom + CupomAplicado;

    public decimal AReceber(decimal total) => total <= 0m ? 0m : Math.Max(0m, total - Alocado);

    /// <summary>#3802: o que o pedido deve sem contar a baixa da conta; é o que a conta a receber do pedido cobra (menos o que ela mesma recebeu).</summary>
    public decimal AReceberPeloPedido(decimal total) => total <= 0m ? 0m : Math.Max(0m, total - AlocadoPeloPedido);
    public decimal DinheiroDisponivel => Math.Max(0, Recebido - Devolvido - Math.Max(0, ConvertidoEmCupom - CupomAplicado) - Reservado);
}

public sealed class SaldoFinanceiroPedido(IPedidoRepository pedidos, IEstornoOnlineRepository estornos, ICreditoClienteComandaRepository creditos,
    IContaReceberRepository contas, ISaldosFinanceirosEmLote? emLote = null)
{
    public Task<SaldoFinanceiroComanda> ConsultarAsync(Pedido pedido, CancellationToken ct) =>
        ConsultarAsync(pedido.EmpresaId, pedido.Id, pedido.TotalPago, ct,
            pedido.Pagamentos.Where(p => MetodosPagamentoCaixa.EhIfood(p.Metodo)).Select(p => p.Id).ToHashSet());

    /// <summary>Mesma conta sem o agregado carregado (leitura do KDS, #1776): basta a soma dos pagamentos.</summary>
    public async Task<SaldoFinanceiroComanda> ConsultarAsync(Guid empresaId, Guid pedidoId, decimal totalPago, CancellationToken ct,
        IReadOnlySet<Guid>? pagamentosIfood = null)
    {
        var online = await estornos.ListarAsync(empresaId, pedidoId, ct);
        var recebimentos = await estornos.RecebimentosAsync(empresaId, pedidoId, ct);
        var legado = recebimentos.Where(r => r.Estornada && !online.Any(e => e.PagamentoId == r.PagamentoId)).Sum(r => r.Valor);
        var manual = await pedidos.ListarEstornosManuaisAsync(empresaId, pedidoId, ct);
        var cupons = await creditos.TotaisDoPedidoAsync(empresaId, pedidoId, ct);
        var daConta = await contas.RecebidoDaContaDoPedidoAsync(empresaId, pedidoId, ct);
        // C2-1: o que o iFood devolveu (estorno de pagamento ifood) sai do teto da loja uma vez so.
        var doIfood = pagamentosIfood is null ? 0m
            : online.Where(e => e.Situacao == PedidoEstornoOnline.Confirmado && pagamentosIfood.Contains(e.PagamentoId)).Sum(e => e.Valor)
              + manual.Where(e => pagamentosIfood.Contains(e.PagamentoId)).Sum(e => e.Valor);
        return new(totalPago, legado + online.Where(e => e.Situacao == PedidoEstornoOnline.Confirmado).Sum(e => e.Valor) + manual.Sum(e => e.Valor),
            cupons.Emitido, cupons.Utilizado, online.Where(e => e.Situacao == PedidoEstornoOnline.Pendente).Sum(e => e.Valor), doIfood, daConta);
    }

    /// <summary>
    /// #1776 (item 19): quanto falta receber do pedido, pela mesma conta da quitação (total menos o alocado).
    /// "Tem pagamento" não é "pago": o sinal de R$ 25 num pedido de R$ 50 deixa R$ 25 para a porta.
    /// </summary>
    public async Task<decimal> AReceberAsync(Pedido pedido, CancellationToken ct) =>
        pedido.QuitadoHistorico
            ? 0m // #2813: quitado pelo import do histórico, sem pagamento: nada a receber.
            : AReceber(pedido, await ConsultarAsync(pedido, ct));

    /// <summary>
    /// #3802: o a receber de vários pedidos em poucas consultas (sync do app), pela mesma conta de <see cref="AReceberAsync(Pedido, CancellationToken)"/>.
    /// Sem o lote registrado (teste, host antigo), ou pedido que o lote não devolveu, cai na leitura por pedido:
    /// nunca um saldo vazio, que cobraria de novo o que já foi pago.
    /// </summary>
    public async Task<Dictionary<Guid, decimal>> AReceberEmLoteAsync(IReadOnlyCollection<Pedido> lista, CancellationToken ct)
    {
        var resultado = new Dictionary<Guid, decimal>(lista.Count);
        foreach (var p in lista.Where(p => p.QuitadoHistorico || p.Total.Valor <= 0m)) resultado[p.Id] = 0m;
        var abertos = lista.Where(p => !resultado.ContainsKey(p.Id)).ToList();
        if (emLote is null)
        {
            foreach (var p in abertos) resultado[p.Id] = await AReceberAsync(p, ct);
            return resultado;
        }
        foreach (var grupo in abertos.GroupBy(p => p.EmpresaId))
        {
            var saldos = await emLote.ConsultarAsync(grupo.Key, grupo.Select(p => (p.Id, p.TotalPago)).ToList(), ct);
            foreach (var p in grupo)
                resultado[p.Id] = saldos.TryGetValue(p.Id, out var saldo) ? saldo.AReceber(p.Total.Valor) : await AReceberAsync(p, ct);
        }
        return resultado;
    }

    /// <summary>
    /// #3802: o que o pedido deve sem a baixa da conta a receber dele. É o saldo que a conta cobra: ela desconta a própria baixa
    /// por <c>TotalRecebido</c>, então somar a baixa aqui descontaria duas vezes.
    /// </summary>
    public async Task<decimal> AReceberPeloPedidoAsync(Pedido pedido, CancellationToken ct) =>
        pedido.QuitadoHistorico ? 0m : (await ConsultarAsync(pedido, ct)).AReceberPeloPedido(pedido.Total.Valor);

    /// <summary>#3611: a mesma conta com o saldo já consultado (a comanda do console não relê o saldo).</summary>
    public static decimal AReceber(Pedido pedido, SaldoFinanceiroComanda saldo) =>
        pedido.QuitadoHistorico ? 0m : saldo.AReceber(pedido.Total.Valor);

    public async Task<decimal> AReceberAsync(Guid empresaId, Guid pedidoId, decimal total, decimal totalPago, CancellationToken ct) =>
        total <= 0m ? 0m : (await ConsultarAsync(empresaId, pedidoId, totalPago, ct)).AReceber(total);

    /// <summary>
    /// #1776 (item 19): marcar entregue com saldo a receber só com a confirmação de quem marca (recebeu na
    /// porta ou vai cobrar depois). A tela avisa; a trava é esta.
    /// </summary>
    public async Task ExigirQuitadoParaEntregarAsync(Pedido pedido, bool saldoConfirmado, CancellationToken ct)
    {
        if (saldoConfirmado) return;
        var falta = await AReceberAsync(pedido, ct);
        if (falta > 0) throw new SaldoAReceberNaEntregaException(falta);
    }
}

/// <summary>#1776 (item 19): entrega com saldo a receber sem confirmação. A API responde 409 com o código.</summary>
public sealed class SaldoAReceberNaEntregaException(decimal valor) : Exception(
    $"Falta receber {valor.ToString("C2", System.Globalization.CultureInfo.GetCultureInfo("pt-BR")).Replace('\u00a0', ' ')} deste pedido. "
    + "Confirme que recebeu na porta ou que vai cobrar depois.")
{
    public const string Codigo = "SALDO_A_RECEBER";
    public decimal Valor { get; } = valor;
}
