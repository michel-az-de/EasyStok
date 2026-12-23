using EasyStock.Application.Services.Pedidos;

namespace EasyStock.Application.Ports.Output.Persistence;

/// <summary>#3802: o saldo financeiro de vários pedidos de uma empresa em poucas consultas, a mesma conta de <see cref="SaldoFinanceiroPedido"/> sem uma leitura por pedido.</summary>
public interface ISaldosFinanceirosEmLote
{
    Task<IReadOnlyDictionary<Guid, SaldoFinanceiroComanda>> ConsultarAsync(Guid empresaId, IReadOnlyCollection<(Guid Id, decimal TotalPago)> pedidos, CancellationToken ct);
}
