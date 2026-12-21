using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Infra.Postgre.Repositories.Atendimento;

/// <summary>Estado da assistente por conversa (#3900). <c>empresaId</c> no WHERE além do filtro global e do RLS.</summary>
public sealed class EstadoAssistenteConversaRepository(EasyStockDbContext db) : IEstadoAssistenteConversaRepository
{
    public Task<EstadoAssistenteConversa?> ObterAsync(Guid empresaId, Guid conversaId, CancellationToken ct = default) =>
        db.EstadosAssistenteConversa.FirstOrDefaultAsync(e => e.EmpresaId == empresaId && e.ConversaId == conversaId, ct);

    public Task AdicionarAsync(EstadoAssistenteConversa estado, CancellationToken ct = default) =>
        db.EstadosAssistenteConversa.AddAsync(estado, ct).AsTask();

    // Cross-tenant: o Worker varre as empresas todas e fixa o tenant de cada turno depois. Bypass de RLS curto, ligado
    // pelo mesmo mecanismo do reenvio de mensagens (UseRowLevelSecurityBypass do contexto); só os dois ids saem daqui.
    public async Task<IReadOnlyList<TurnoDevido>> ListarTurnosDevidosAsync(DateTime agora, int limite, CancellationToken ct = default)
    {
        using var _ = db.UseRowLevelSecurityBypass();
        return await db.EstadosAssistenteConversa
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(e => e.TurnoDevidoEm != null && e.TurnoDevidoEm <= agora)
            .OrderBy(e => e.TurnoDevidoEm)
            .Take(limite)
            .Select(e => new TurnoDevido(e.EmpresaId, e.ConversaId))
            .ToListAsync(ct);
    }
}
