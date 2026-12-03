using EasyStock.Application.Ports.Output.Persistence.Operacao;
using EasyStock.Domain.Entities.Operacao;
using EasyStock.Domain.Enums.Operacao;
using EasyStock.Infra.Postgre.Data;
using Npgsql;

namespace EasyStock.Infra.Postgre.Repositories.Operacao;

/// <summary>
/// Persistência das mensagens do deck (#3612). <c>empresaId</c> no WHERE de toda consulta além do filtro global
/// e do RLS (ADR-0010). Entrega e resposta são UPDATE condicional (aberta e não vencida), a mesma regra de
/// <see cref="DeckMensagem.Entregar"/> e <see cref="DeckMensagem.Responder"/>: duas respostas em corrida nunca
/// passam as duas.
/// </summary>
public sealed class DeckMensagemRepository(EasyStockDbContext db) : IDeckMensagemRepository
{
    public Task<DeckMensagem?> ObterAsync(Guid empresaId, Guid id, CancellationToken ct = default) =>
        db.DeckMensagens.AsNoTracking().FirstOrDefaultAsync(m => m.EmpresaId == empresaId && m.Id == id, ct);

    public Task<DeckMensagem?> ObterPorChaveAsync(Guid empresaId, string chaveIdempotencia, CancellationToken ct = default) =>
        db.DeckMensagens.AsNoTracking().FirstOrDefaultAsync(m => m.EmpresaId == empresaId && m.ChaveIdempotencia == chaveIdempotencia, ct);

    public Task<int> ContarAbertasAsync(Guid empresaId, DateTime agora, CancellationToken ct = default) =>
        db.DeckMensagens.CountAsync(m => m.EmpresaId == empresaId && m.Estado != EstadoDeckMensagem.Respondida && m.ExpiraEm > agora, ct);

    public async Task<IReadOnlyList<DeckMensagem>> ListarAbertasAsync(Guid empresaId, DateTime agora, int limite, CancellationToken ct = default) =>
        await db.DeckMensagens.AsNoTracking()
            .Where(m => m.EmpresaId == empresaId && m.Estado != EstadoDeckMensagem.Respondida && m.ExpiraEm > agora)
            .OrderBy(m => m.CriadaEm).ThenBy(m => m.Id)
            .Take(Math.Clamp(limite, 1, 50))
            .ToListAsync(ct);

    public async Task<bool> AdicionarAsync(DeckMensagem mensagem, CancellationToken ct = default)
    {
        await db.DeckMensagens.AddAsync(mensagem, ct);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.Entry(mensagem).State = EntityState.Detached;
            return false;
        }
    }

    public async Task<bool> MarcarEntregueAsync(Guid empresaId, Guid id, DateTime agora, CancellationToken ct = default) =>
        await db.DeckMensagens
            .Where(m => m.EmpresaId == empresaId && m.Id == id && m.Estado == EstadoDeckMensagem.Pendente && m.ExpiraEm > agora)
            .ExecuteUpdateAsync(s => s
                .SetProperty(m => m.Estado, EstadoDeckMensagem.Entregue)
                .SetProperty(m => m.EntregueEm, agora), ct) == 1;

    public async Task<bool> ResponderAsync(Guid empresaId, Guid id, string? opcao, DateTime agora, CancellationToken ct = default) =>
        await db.DeckMensagens
            .Where(m => m.EmpresaId == empresaId && m.Id == id && m.Estado != EstadoDeckMensagem.Respondida && m.ExpiraEm > agora)
            .ExecuteUpdateAsync(s => s
                .SetProperty(m => m.Estado, EstadoDeckMensagem.Respondida)
                .SetProperty(m => m.OpcaoEscolhida, opcao)
                .SetProperty(m => m.RespondidaEm, agora), ct) == 1;
}
