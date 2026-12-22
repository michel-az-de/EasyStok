using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Domain.Integration;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Infra.Postgre.Repositories;

/// <summary>Dados do pedido de canal (F1.4, #3860).</summary>
public sealed class PedidoCanalRepository(EasyStockDbContext db) : IPedidoCanalRepository
{
    public async Task AdicionarAsync(PedidoCanal pedidoCanal, CancellationToken ct = default) =>
        await db.PedidosCanal.AddAsync(pedidoCanal, ct);

    public Task<int> ExpurgarAsync(DateTime agora, CancellationToken ct = default)
    {
        var limite = PedidoCanal.LimiteDeRetencao(agora);
        // Cross-tenant de propósito: o job roda sem tenant; quem limita é a policy do banco (bypass ligado pelo serviço).
        return db.PedidosCanal
            .IgnoreQueryFilters()
            .Where(c => c.CriadoEm < limite && (c.DocumentoNota != null || c.JsonBruto != null))
            .ExecuteUpdateAsync(s => s
                .SetProperty(c => c.DocumentoNota, (string?)null)
                .SetProperty(c => c.JsonBruto, (string?)null), ct);
    }
}
