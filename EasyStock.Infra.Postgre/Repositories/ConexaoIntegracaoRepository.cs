using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Domain.Integration;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Infra.Postgre.Repositories;

/// <summary>Conexão da loja com o provedor (F1.1, #3857). <c>empresaId</c> no WHERE além do filtro global e do RLS.</summary>
public sealed class ConexaoIntegracaoRepository(EasyStockDbContext db) : IConexaoIntegracaoRepository
{
    private static readonly string[] StatusAbertos = PedidoStateMachine.EmAndamentoNoCanal
        .Select(StatusPedidoMapper.Format)
        .ToArray();

    public Task<ConexaoIntegracao?> ObterAsync(Guid empresaId, string provedor, CancellationToken ct = default) =>
        db.ConexoesIntegracao.FirstOrDefaultAsync(c => c.EmpresaId == empresaId && c.Provedor == provedor, ct);

    public Task TravarAsync(ConexaoIntegracao conexao, CancellationToken ct = default) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM conexao_integracao WHERE id = {conexao.Id} AND empresa_id = {conexao.EmpresaId} FOR UPDATE", ct);

    public async Task AdicionarAsync(ConexaoIntegracao conexao, CancellationToken ct = default) =>
        await db.ConexoesIntegracao.AddAsync(conexao, ct);

    public Task<bool> ExistePedidoAbertoDoCanalAsync(Guid empresaId, string canal, CancellationToken ct = default) =>
        // Fonte única do vínculo com o canal: pedido_canal (C1-1); Pedido.Canal é só conveniência de leitura. Só o pedido que o canal mandou (tem pedido_canal): o marcado à mão com o mesmo canal não bloqueia a troca de loja (#3860).
        db.Pedidos.AsNoTracking()
            .AnyAsync(p => p.EmpresaId == empresaId && StatusAbertos.Contains(p.Status)
                && db.PedidosCanal.Any(c => c.PedidoId == p.Id && c.Canal == canal), ct);
}
