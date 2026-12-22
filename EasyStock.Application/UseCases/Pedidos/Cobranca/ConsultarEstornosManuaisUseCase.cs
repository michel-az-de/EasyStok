using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Financeiro;

namespace EasyStock.Application.UseCases.Pedidos.Cobranca;

public sealed record PagamentoParaDevolucao(Guid Id, string Metodo, decimal Valor, DateTime PagoEm,
    decimal Devolvido, decimal Disponivel, bool Manual);
public sealed record EstornosManuaisResult(IReadOnlyList<PagamentoParaDevolucao> Pagamentos,
    IReadOnlyList<PedidoEstornoManual> Estornos, decimal ADevolver = 0m);

public sealed class ConsultarEstornosManuaisUseCase(IPedidoRepository pedidos, ICobrancaPedidoRepository cobrancas,
    SaldoFinanceiroPedido? saldos = null)
{
    public async Task<EstornosManuaisResult> ExecuteAsync(Guid empresaId, Guid pedidoId, CancellationToken ct = default)
    {
        UseCaseGuards.EnsureEmpresaId(empresaId);
        var pedido = await pedidos.GetByIdWithDetailsAsync(empresaId, pedidoId);
        if (pedido is null || pedido.EmpresaId != empresaId) throw new CobrancaPedidoNaoEncontradoException(pedidoId);
        var lista = await cobrancas.ListarDoPedidoAsync(empresaId, pedidoId, ct);
        var estornos = await pedidos.ListarEstornosManuaisAsync(empresaId, pedidoId, ct);
        // #3888: o teto do pedido (saldo menos cupom, reserva e iFood) é o mesmo que o registro aceita; uma consulta só.
        var devolvivelPelaLoja = await DevolvivelPelaLojaAsync(pedido, ct);
        return new(pedido.Pagamentos.Select(p =>
        {
            var devolvido = estornos.Where(e => e.PagamentoId == p.Id).Sum(e => e.Valor);
            var manual = EhManual(p, lista);
            var disponivel = Math.Max(0, p.Valor - devolvido);
            if (manual && devolvivelPelaLoja is { } teto) disponivel = Math.Min(disponivel, teto);
            return new PagamentoParaDevolucao(p.Id, p.Metodo, p.Valor, p.PagoEm, devolvido,
                manual ? disponivel : 0, manual);
        }).ToList(), estornos, ADevolver(pedido, estornos, devolvivelPelaLoja));
    }

    /// <summary>Quanto da loja ainda pode voltar ao pedido; sem saldos (leitura sem o agregado), não há teto de cupom.</summary>
    private async Task<decimal?> DevolvivelPelaLojaAsync(Domain.Entities.Pedido pedido, CancellationToken ct) =>
        saldos is null ? null : await TetoAsync(saldos, pedido, ct);

    private static async Task<decimal> TetoAsync(SaldoFinanceiroPedido saldos, Domain.Entities.Pedido pedido, CancellationToken ct)
    {
        var saldo = await saldos.ConsultarAsync(pedido, ct);
        return pedido.TotalDevolvivelPelaLoja(saldo.DinheiroDisponivel, saldo.DevolvidoDoIfood);
    }

    /// <summary>
    /// #1717-5: pedido cancelado com dinheiro recebido e ainda não devolvido (manual ou online), descontado o que virou
    /// cupom ou está com estorno pendente. Pedido ativo não tem devolução a fazer.
    /// </summary>
    private static decimal ADevolver(Domain.Entities.Pedido pedido, IReadOnlyList<PedidoEstornoManual> estornos, decimal? devolvivelPelaLoja)
    {
        if (pedido.StatusEnum != Domain.Sales.StatusPedido.Cancelado) return 0m;
        return devolvivelPelaLoja ?? pedido.TotalDevolvivelPelaLoja(Math.Max(0m, pedido.TotalPago - estornos.Sum(e => e.Valor)), DevolvidoDoIfood(pedido, estornos));
    }

    /// <summary>Sem o agregado só há os estornos manuais: o do pagamento ifood já saiu do disponível e não entra duas vezes no teto.</summary>
    private static decimal DevolvidoDoIfood(Domain.Entities.Pedido pedido, IReadOnlyList<PedidoEstornoManual> estornos)
    {
        var ifood = pedido.Pagamentos.Where(p => MetodosPagamentoCaixa.EhIfood(p.Metodo)).Select(p => p.Id).ToHashSet();
        return estornos.Where(e => ifood.Contains(e.PagamentoId)).Sum(e => e.Valor);
    }

    internal static bool EhManual(PedidoPagamento pagamento, IReadOnlyList<CobrancaPedido> cobrancas) =>
        !string.Equals(pagamento.RegistradoPorNome, "Mercado Pago", StringComparison.OrdinalIgnoreCase)
        && !MetodosPagamentoCaixa.EhIfood(pagamento.Metodo)
        && !TemCobrancaOnline(pagamento, cobrancas);

    /// <summary>O pagamento confirmou uma cobrança online: só o estorno o devolve.</summary>
    internal static bool TemCobrancaOnline(PedidoPagamento pagamento, IReadOnlyList<CobrancaPedido> cobrancas) =>
        !string.IsNullOrEmpty(pagamento.Referencia)
        && cobrancas.Any(c => c.EhOnline && c.PagamentoExternoId == pagamento.Referencia);
}
