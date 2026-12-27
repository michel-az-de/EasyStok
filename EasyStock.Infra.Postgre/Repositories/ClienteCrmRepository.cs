using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Infra.Postgre.Repositories;

/// <summary>CRM leve do cliente (S24). <c>EmpresaId</c> no WHERE além do RLS (ADR-0010).</summary>
public sealed class ClienteCrmRepository(EasyStockDbContext db) : IClienteCrmRepository
{
    public Task<Cliente?> ObterComTagsAsync(Guid empresaId, Guid clienteId, CancellationToken ct = default) =>
        db.Clientes
            .Include(c => c.Tags)
            .FirstOrDefaultAsync(c => c.EmpresaId == empresaId && c.Id == clienteId, ct);

    public async Task<IReadOnlyList<ClienteNota>> ListarNotasAsync(Guid empresaId, Guid clienteId, int maximo, CancellationToken ct = default) =>
        await db.ClienteNotas
            .AsNoTracking()
            .Where(n => n.EmpresaId == empresaId && n.ClienteId == clienteId)
            .OrderByDescending(n => n.CriadoEm)
            .Take(maximo)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<ClienteNota>> ListarNotasDaConversaAsync(Guid empresaId, Guid conversaId, int maximo, CancellationToken ct = default)
    {
        // #4096: sem cadastro, o elo entre as conversas é o contato; as notas sem cliente das outras acompanham.
        var conversas = db.Set<Conversa>();
        var doMesmoContato =
            from atual in conversas
            join outra in conversas
                on new { atual.EmpresaId, atual.Canal, atual.ContatoIdExterno } equals new { outra.EmpresaId, outra.Canal, outra.ContatoIdExterno }
            where atual.EmpresaId == empresaId && atual.Id == conversaId
            select (Guid?)outra.Id;

        return await db.ClienteNotas
            .AsNoTracking()
            .Where(n => n.EmpresaId == empresaId && (n.ConversaId == conversaId || n.ClienteId == null && doMesmoContato.Contains(n.ConversaId)))
            .OrderByDescending(n => n.CriadoEm)
            .Take(maximo)
            .ToListAsync(ct);
    }

    public Task AdicionarNotaAsync(ClienteNota nota, CancellationToken ct = default) =>
        db.ClienteNotas.AddAsync(nota, ct).AsTask();

    public async Task<IReadOnlyList<ClienteNota>> ListarPaginaNotasAsync(Guid empresaId, Guid clienteId, int ignorar, int quantidade, CancellationToken ct = default) =>
        await db.ClienteNotas.AsNoTracking()
            .Where(n => n.EmpresaId == empresaId && n.ClienteId == clienteId)
            .OrderByDescending(n => n.CriadoEm).ThenByDescending(n => n.Id)
            .Skip(ignorar).Take(quantidade).ToListAsync(ct);

    public Task<ClienteNota?> ObterNotaAsync(Guid empresaId, Guid clienteId, Guid notaId, CancellationToken ct = default) =>
        db.ClienteNotas.AsNoTracking()
            .FirstOrDefaultAsync(n => n.EmpresaId == empresaId && n.ClienteId == clienteId && n.Id == notaId, ct);

    public Task<bool> PedidoEhDoClienteAsync(Guid empresaId, Guid pedidoId, Guid clienteId, CancellationToken ct = default) =>
        db.Pedidos.AnyAsync(p => p.EmpresaId == empresaId && p.Id == pedidoId && p.ClienteId == clienteId, ct);
}
