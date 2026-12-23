using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Infra.Postgre.Repositories;

/// <summary>#3802: porta pública do lote (<see cref="SaldosFinanceirosEmLote"/>) para o sync do app.</summary>
public sealed class SaldosFinanceirosPedidosEmLote(EasyStockDbContext db) : ISaldosFinanceirosEmLote
{
    public async Task<IReadOnlyDictionary<Guid, SaldoFinanceiroComanda>> ConsultarAsync(
        Guid empresaId, IReadOnlyCollection<(Guid Id, decimal TotalPago)> pedidos, CancellationToken ct) =>
        pedidos.Count == 0 ? new Dictionary<Guid, SaldoFinanceiroComanda>() : await SaldosFinanceirosEmLote.ConsultarAsync(db, empresaId, pedidos, ct);
}
