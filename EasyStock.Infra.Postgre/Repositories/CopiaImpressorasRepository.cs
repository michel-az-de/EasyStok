using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Infra.Postgre.Repositories;

/// <summary>
/// #3638: aparelhos da loja e o último backup de cada um. Entidade do módulo mobile não entra no filtro global
/// de empresa (o escopo do módulo é a loja), então empresa e loja vão escritas em toda consulta.
/// </summary>
public sealed class CopiaImpressorasRepository(EasyStockDbContext db) : ICopiaImpressorasRepository
{
    public async Task<IReadOnlyList<AparelhoDaLoja>> ListarAparelhosAsync(
        Guid empresaId, Guid lojaId, string deviceIdAtual, int limite, CancellationToken ct = default) =>
        await db.Set<MobileDevice>().AsNoTracking()
            .Where(d => d.EmpresaId == empresaId
                && d.LojaId == lojaId
                && d.Id != deviceIdAtual
                && !d.Revoked)
            .OrderByDescending(d => d.UpdatedAt)
            .ThenBy(d => d.Id)
            .Take(limite)
            .Select(d => new AparelhoDaLoja(d.Id, d.Label))
            .ToListAsync(ct);

    public async Task<AparelhoDaLoja?> ObterAparelhoAsync(
        Guid empresaId, Guid lojaId, string deviceId, CancellationToken ct = default) =>
        await db.Set<MobileDevice>().AsNoTracking()
            .Where(d => d.Id == deviceId
                && d.EmpresaId == empresaId
                && d.LojaId == lojaId
                && !d.Revoked)
            .Select(d => new AparelhoDaLoja(d.Id, d.Label))
            .FirstOrDefaultAsync(ct);

    public async Task<BackupDoAparelho?> ObterUltimoBackupAsync(
        Guid empresaId, string deviceId, CancellationToken ct = default) =>
        await db.Set<DeviceBackup>().AsNoTracking()
            .Where(b => b.DeviceId == deviceId && b.EmpresaId == empresaId)
            .OrderByDescending(b => b.CreatedAt)
            .ThenByDescending(b => b.Id)
            .Select(b => new BackupDoAparelho(b.SnapshotJson, b.CreatedAt))
            .FirstOrDefaultAsync(ct);
}
