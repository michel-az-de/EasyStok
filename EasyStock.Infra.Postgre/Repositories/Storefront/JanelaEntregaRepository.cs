using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Infra.Postgre.Repositories.Storefront;

public sealed class JanelaEntregaRepository(EasyStockDbContext db) : IJanelaEntregaRepository
{
    public Task<JanelaEntrega?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        db.JanelasEntrega.FirstOrDefaultAsync(j => j.Id == id, ct);

    public async Task<IReadOnlyList<JanelaEntrega>> GetAtivasDoStorefrontAsync(Guid storefrontId, CancellationToken ct = default) =>
        await db.JanelasEntrega
            .AsNoTracking()
            .Where(j => j.StorefrontId == storefrontId && j.Ativa)
            .OrderBy(j => j.DiaDaSemana)
            .ThenBy(j => j.HoraInicio)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<JanelaEntrega>> GetTodasDoStorefrontAsync(Guid storefrontId, CancellationToken ct = default) =>
        await db.JanelasEntrega
            .AsNoTracking()
            .Where(j => j.StorefrontId == storefrontId)
            .OrderBy(j => j.DiaDaSemana)
            .ThenBy(j => j.HoraInicio)
            .ToListAsync(ct);

    public Task AddAsync(JanelaEntrega janela, CancellationToken ct = default)
    {
        db.JanelasEntrega.Add(janela);
        return Task.CompletedTask;
    }

    public Task UpdateAsync(JanelaEntrega janela, CancellationToken ct = default)
    {
        db.JanelasEntrega.Update(janela);
        return Task.CompletedTask;
    }

    public async Task<bool> TemUsoAsync(Guid janelaId, CancellationToken ct = default) =>
        await db.VagasOcupadas.AnyAsync(v => v.JanelaEntregaId == janelaId, ct)
        || await db.BloqueiosEntrega.AnyAsync(b => b.JanelaEspecificaId == janelaId, ct);

    public async Task<bool> TemVagaAtivaAPartirDeAsync(Guid janelaId, DateOnly aPartirDe, CancellationToken ct = default) =>
        await db.VagasOcupadas.AnyAsync(v => v.JanelaEntregaId == janelaId && v.LiberadoEm == null && v.DataEntrega >= aPartirDe, ct);

    public Task RemoveAsync(JanelaEntrega janela, CancellationToken ct = default)
    {
        db.JanelasEntrega.Remove(janela);
        return Task.CompletedTask;
    }
}
