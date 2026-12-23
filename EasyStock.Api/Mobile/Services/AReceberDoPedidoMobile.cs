using EasyStock.Application.Services.Pedidos;

namespace EasyStock.Api.Mobile.Services;

/// <summary>
/// #2307: quanto falta receber do pedido, para o app nao oferecer cobranca de pedido ja quitado.
/// Mesma conta da quitacao (<see cref="SaldoFinanceiroPedido"/>): desconta estorno e cupom. Pedido sem
/// pagamento nao consulta nada; sem o servico (teste ou host antigo) cai na diferenca simples.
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
}
