using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Domain.Integration;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Infra.Postgre.Repositories;

/// <summary>Conexão da loja com o provedor (F1.1, #3857). <c>empresaId</c> no WHERE além do filtro global e do RLS.</summary>
public sealed class ConexaoIntegracaoRepository(EasyStockDbContext db) : IConexaoIntegracaoRepository
{
    private static readonly string[] StatusAbertos = PedidoStateMachine.Abertos
        .Select(StatusPedidoMapper.Format)
        .ToArray();

    public Task<ConexaoIntegracao?> ObterAsync(Guid empresaId, string provedor, CancellationToken ct = default) =>
        db.ConexoesIntegracao.FirstOrDefaultAsync(c => c.EmpresaId == empresaId && c.Provedor == provedor, ct);

    public async Task AdicionarAsync(ConexaoIntegracao conexao, CancellationToken ct = default) =>
        await db.ConexoesIntegracao.AddAsync(conexao, ct);

    public Task<bool> ExistePedidoAbertoDoCanalAsync(Guid empresaId, string canal, CancellationToken ct = default) =>
        db.Pedidos.AsNoTracking()
            .AnyAsync(p => p.EmpresaId == empresaId && p.Canal == canal && StatusAbertos.Contains(p.Status), ct);
}
