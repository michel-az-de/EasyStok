using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Exceptions.Storefront;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Data;
using Npgsql;

namespace EasyStock.Infra.Postgre.Repositories.Storefront;

/// <summary>
/// EF Repository de <see cref="VagaOcupada"/>. <see cref="OcuparAsync"/> serializa
/// ocupações da mesma janela via <c>pg_advisory_xact_lock(hashtext(janelaId))</c>
/// (auto-release no commit), evitando race condition em READ COMMITTED entre o
/// COUNT e o INSERT (ADR-0014 §Solução 1, refinada).
///
/// <para>
/// Roda dentro de transação ambiente quando existe (caller controla commit);
/// senão abre uma local via <see cref="Microsoft.EntityFrameworkCore.Storage.IExecutionStrategy"/>
/// — compatível com <c>EnableRetryOnFailure</c>.
/// </para>
/// </summary>
public sealed class VagaOcupadaRepository(EasyStockDbContext db) : IVagaOcupadaRepository
{
    /// <summary>
    /// Vagas que ainda consomem a capacidade da janela: não liberadas E de pedido que ainda não foi entregue
    /// (#2003, estoque-02). A vaga do pedido entregue fica, ativa, porque o KDS, a Agenda e a Logística a usam para
    /// saber a janela dele; só deixa de contar na capacidade e nas "vagas ocupadas". O cancelamento segue
    /// liberando de verdade (<see cref="LiberarPorPedidoAsync"/>).
    /// </summary>
    private IQueryable<VagaOcupada> VagasQueOcupam() =>
        db.VagasOcupadas
            .IgnoreQueryFilters()
            .Where(v => v.LiberadoEm == null
                && db.Pedidos.IgnoreQueryFilters().Any(p => p.Id == v.PedidoId
                    && p.Status != StatusPedidoMapper.Entregue
                    && db.JanelasEntrega.IgnoreQueryFilters().Any(j => j.Id == v.JanelaEntregaId
                        && db.Storefronts.IgnoreQueryFilters().Any(s => s.Id == j.StorefrontId && s.EmpresaId == p.EmpresaId))));

    /// <summary>Vagas dos pedidos da empresa. A empresa vem de quem chama; vazia é erro, não "sem vagas".</summary>
    private IQueryable<VagaOcupada> VagasDaEmpresa(Guid empresaId)
    {
        if (empresaId == Guid.Empty)
            throw new ArgumentException("A empresa do pedido é obrigatória para consultar a vaga.", nameof(empresaId));
        return db.VagasOcupadas.IgnoreQueryFilters()
            .Where(v => db.Pedidos.IgnoreQueryFilters().Any(p => p.Id == v.PedidoId && p.EmpresaId == empresaId));
    }

    public Task<VagaOcupada?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        db.VagasOcupadas.IgnoreQueryFilters().FirstOrDefaultAsync(v => v.Id == id, ct);

    public async Task<VagaOcupada> OcuparAsync(
        Guid janelaEntregaId,
        DateOnly dataEntrega,
        Guid pedidoId,
        CancellationToken ct = default)
    {
        // Se já existe tx ambiente, reusa (caller é dono do commit). Senão envolve
        // em ExecutionStrategy + tx local — ExecutionStrategy é obrigatório quando
        // EnableRetryOnFailure está ligado (Npgsql) e abrimos transação explícita.
        if (db.Database.CurrentTransaction is not null)
            return await OcuparDentroDeTxAsync(janelaEntregaId, dataEntrega, pedidoId, ct);

        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(
            state: (janelaEntregaId, dataEntrega, pedidoId),
            operation: async (_, s, ct2) =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct2);
                var vaga = await OcuparDentroDeTxAsync(s.janelaEntregaId, s.dataEntrega, s.pedidoId, ct2);
                await tx.CommitAsync(ct2);
                return vaga;
            },
            verifySucceeded: null,
            cancellationToken: ct);
    }

    private async Task<VagaOcupada> OcuparDentroDeTxAsync(
        Guid janelaEntregaId,
        DateOnly dataEntrega,
        Guid pedidoId,
        CancellationToken ct)
    {
        // Advisory lock serializa ocupações da mesma janela. hashtext(uuid) mapeia
        // pra int4 — colisões entre janelas distintas só geram serialização extra,
        // nunca corretude (worst case: dois locks de janelas diferentes contendem
        // por compartilhar hash). O lock é liberado automaticamente no commit/rollback.
        var janelaIdTexto = janelaEntregaId.ToString();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtext({janelaIdTexto}))",
            ct);

        var capacidade = await db.JanelasEntrega
            .IgnoreQueryFilters()
            .Where(j => j.Id == janelaEntregaId)
            .Select(j => (int?)j.CapacidadeMaxima)
            .FirstOrDefaultAsync(ct);

        if (capacidade is null)
            throw new InvalidOperationException(
                $"Janela {janelaEntregaId} não encontrada.");

        var atual = await VagasQueOcupam()
            .CountAsync(v =>
                v.JanelaEntregaId == janelaEntregaId
                && v.DataEntrega == dataEntrega, ct);

        if (atual >= capacidade.Value)
            throw new JanelaSemVagasException(
                $"Janela {janelaEntregaId} esgotada para {dataEntrega:yyyy-MM-dd}.");

        var vaga = VagaOcupada.Ocupar(janelaEntregaId, dataEntrega, pedidoId);

        try
        {
            await db.VagasOcupadas.AddAsync(vaga, ct);
            await db.SaveChangesAsync(ct);
            return vaga;
        }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
        {
            // uq_vaga_ativa_por_pedido — pedido já tem vaga ativa (em qualquer janela/data).
            // Não é race da capacidade desta janela (advisory lock cobre isso); é violação
            // de invariante de business. Caller deve liberar a anterior antes de ocupar.
            db.Entry(vaga).State = EntityState.Detached;
            throw new RegraDeDominioVioladaException(
                $"Pedido {pedidoId} já tem vaga ativa — libere/cancele a anterior antes de ocupar nova.",
                ex);
        }
    }

    public async Task<bool> LiberarPorPedidoAsync(Guid empresaId, Guid pedidoId, string motivo, CancellationToken ct = default)
    {
        var vaga = await VagasDaEmpresa(empresaId)
            .FirstOrDefaultAsync(v => v.PedidoId == pedidoId && v.LiberadoEm == null, ct);

        if (vaga is null) return false;

        vaga.Liberar(motivo);
        return true;
    }

    public async Task<bool> ReativarPorPedidoAsync(Guid empresaId, Guid pedidoId, string motivoLiberacao, CancellationToken ct = default)
    {
        var doPedido = VagasDaEmpresa(empresaId).Where(v => v.PedidoId == pedidoId);
        if (await doPedido.AnyAsync(v => v.LiberadoEm == null, ct)) return false;

        var vaga = await doPedido
            .Where(v => v.MotivoLiberacao == motivoLiberacao)
            .OrderByDescending(v => v.LiberadoEm)
            .FirstOrDefaultAsync(ct);

        if (vaga is null) return false;

        vaga.Reativar();
        return true;
    }

    public async Task<IReadOnlyDictionary<(Guid JanelaId, DateOnly Data), int>> ContarPorJanelaPeriodoAsync(
        IReadOnlyList<Guid> janelaIds,
        DateOnly dataInicio,
        DateOnly dataFim,
        CancellationToken ct = default)
    {
        if (janelaIds.Count == 0)
            return new Dictionary<(Guid, DateOnly), int>();

        var grupos = await VagasQueOcupam()
            .AsNoTracking()
            .Where(v => janelaIds.Contains(v.JanelaEntregaId)
                     && v.DataEntrega >= dataInicio
                     && v.DataEntrega <= dataFim)
            .GroupBy(v => new { v.JanelaEntregaId, v.DataEntrega })
            .Select(g => new { g.Key.JanelaEntregaId, g.Key.DataEntrega, Count = g.Count() })
            .ToListAsync(ct);

        return grupos.ToDictionary(
            g => (g.JanelaEntregaId, g.DataEntrega),
            g => g.Count);
    }

    public async Task<IReadOnlyDictionary<Guid, (VagaOcupada Vaga, JanelaEntrega Janela)>> GetByPedidoIdsAsync(
        Guid empresaId,
        IReadOnlyCollection<Guid> pedidoIds,
        CancellationToken ct = default)
    {
        if (pedidoIds is null || pedidoIds.Count == 0)
            return new Dictionary<Guid, (VagaOcupada, JanelaEntrega)>();

        var ids = pedidoIds.Distinct().ToArray();

        // Join na app pra evitar carregar JanelaEntrega via Include (sem navigation property
        // configurada no domínio). Anti-N+1: 2 queries (vagas + janelas), não 2×N.
        var vagas = await VagasDaEmpresa(empresaId)
            .AsNoTracking()
            .Where(v => ids.Contains(v.PedidoId))
            .OrderBy(v => v.LiberadoEm != null)
            .ThenByDescending(v => v.OcupadoEm)
            .ToListAsync(ct);

        if (vagas.Count == 0)
            return new Dictionary<Guid, (VagaOcupada, JanelaEntrega)>();

        var janelaIds = vagas.Select(v => v.JanelaEntregaId).Distinct().ToArray();
        var janelas = await db.JanelasEntrega
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(j => janelaIds.Contains(j.Id))
            .ToDictionaryAsync(j => j.Id, ct);

        var resultado = new Dictionary<Guid, (VagaOcupada, JanelaEntrega)>(vagas.Count);
        foreach (var vaga in vagas)
        {
            // Reagendamento mantém histórico: a ativa vence; sem ativa, a mais recente.
            if (resultado.ContainsKey(vaga.PedidoId)) continue;
            if (janelas.TryGetValue(vaga.JanelaEntregaId, out var janela))
            {
                resultado[vaga.PedidoId] = (vaga, janela);
            }
        }

        return resultado;
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException pg && pg.SqlState == "23505";
}
