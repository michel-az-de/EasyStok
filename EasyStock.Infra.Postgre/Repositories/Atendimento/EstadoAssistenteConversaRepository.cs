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
}
