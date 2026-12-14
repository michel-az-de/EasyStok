using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Infra.Postgre.Repositories.Storefront;

public sealed class ClienteSessionRepository(EasyStockDbContext db) : IClienteSessionRepository
{
    public Task<ClienteSession?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        db.ClienteSessions.FirstOrDefaultAsync(s => s.Id == id, ct);

    public Task AddAsync(ClienteSession session, CancellationToken ct = default)
    {
        db.ClienteSessions.Add(session);
        return Task.CompletedTask;
    }

    public Task UpdateAsync(ClienteSession session, CancellationToken ct = default)
    {
        var entry = db.Entry(session);
        if (entry.State == EntityState.Detached) db.ClienteSessions.Attach(session);
        if (entry.State == EntityState.Added) return Task.CompletedTask;
        // Uma renovacao iniciada antes do logout nunca pode gravar Revogada=false.
        entry.Property(s => s.UltimoUsoEm).IsModified = true;
        entry.Property(s => s.Revogada).IsModified = session.Revogada;
        entry.Property(s => s.MotivoRevogacao).IsModified = session.Revogada;
        return Task.CompletedTask;
    }

    public async Task<bool> RenovarUsoAsync(Guid id, DateTime agora, DateTime usadoAntesDe, CancellationToken ct = default) =>
        // UPDATE só da coluna: não passa pelo ChangeTracker, então não leva junto o que outro use case deixou pendente.
        await db.ClienteSessions
            .Where(s => s.Id == id && !s.Revogada && s.UltimoUsoEm < usadoAntesDe)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.UltimoUsoEm, agora), ct) > 0;

    public async Task<bool> ClienteELojaAtivosAsync(Guid empresaId, Guid clienteId, string slug, CancellationToken ct = default)
    {
        // Autenticação roda antes do tenant: o bypass de RLS vale só para esta leitura, sempre presa a empresa + cliente.
        using (db.UseRowLevelSecurityBypass())
            return await db.Clientes.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(c => c.Id == clienteId && c.EmpresaId == empresaId && c.Ativo && !c.Bloqueado
                    && db.Storefronts.IgnoreQueryFilters().Any(l => l.EmpresaId == empresaId && l.Slug == slug && l.Ativo), ct);
    }
}
