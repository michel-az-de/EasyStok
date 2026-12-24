using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;

namespace EasyStock.Application.UseCases.Financeiro.Pagamentos;

internal static class TravaDoPedidoDaConta
{
    /// <summary>
    /// #4032: a baixa da conta gerada de pedido muda o saldo dele, então toma a trava que o pagamento, o cancelamento
    /// e o estorno tomam. A ordem é sempre Caixa antes do pedido: chame depois de <c>TravarSaidasAsync</c>, nunca tome
    /// a trava do Caixa com a do pedido já tomada (deadlock). Quem chama relê a conta depois.
    /// </summary>
    public static Task TravarPedidoDaContaAsync(this IPedidoRepository? pedidos, ContaReceber conta, CancellationToken ct) =>
        pedidos is not null && conta is { Origem: OrigemContaFinanceira.Pedido, OrigemRefId: { } pedidoId }
            ? pedidos.TravarAsync(conta.EmpresaId, pedidoId, ct)
            : Task.CompletedTask;
}
