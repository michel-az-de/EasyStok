using EasyStock.Application.Services.Pedidos;

namespace EasyStock.Api.Mobile.Services;

/// <summary>
/// #2307: quanto falta receber do pedido, para o app nao oferecer cobranca de pedido ja quitado.
/// Mesma conta da quitacao (<see cref="SaldoFinanceiroPedido"/>): desconta estorno, cupom e a baixa da conta a receber (#3802),
/// por isso mesmo o pedido sem pagamento consulta. Varios pedidos (sync): <see cref="CalcularEmLoteAsync"/>, poucas consultas
/// no total. Sem o servico (teste ou host antigo) cai na diferenca simples.
/// </summary>
public static class AReceberDoPedidoMobile
{
    public static async Task<decimal> CalcularAsync(Pedido pedido, SaldoFinanceiroPedido? saldos, CancellationToken ct)
    {
        // #2813: quitado pelo import do histórico, sem pagamento: nada a receber.
        if (pedido.QuitadoHistorico) return 0m;

        var total = pedido.Total.Valor;
        if (total <= 0m) return 0m;
        // #3802: sem pagamento no pedido ainda pode haver baixa na conta a receber dele; só sem o serviço vale a diferença simples.
        if (saldos is null) return Math.Max(0m, total - pedido.TotalPago);
        return await saldos.AReceberAsync(pedido, ct);
    }

    /// <summary>#3802: o a receber de uma página de pedidos sem uma leitura por pedido (sync do app).</summary>
    public static async Task<Dictionary<Guid, decimal>> CalcularEmLoteAsync(IReadOnlyCollection<Pedido> pedidos, SaldoFinanceiroPedido? saldos, CancellationToken ct)
    {
        if (saldos is not null) return await saldos.AReceberEmLoteAsync(pedidos, ct);
        var resultado = new Dictionary<Guid, decimal>(pedidos.Count);
        foreach (var p in pedidos) resultado[p.Id] = await CalcularAsync(p, null, ct);
        return resultado;
    }
}
