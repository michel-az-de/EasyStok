using EasyStock.Infra.Postgre.Concurrency;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Infra.Async.Atendimento;

/// <summary>Trava de UM turno por conversa entre os processos (#3900). Sem a trava, <c>false</c> e a ação não roda.</summary>
public interface ITravaPorConversa
{
    Task<bool> TentarAsync(Guid conversaId, Func<CancellationToken, Task> acao, CancellationToken ct);
}

/// <summary>Advisory lock do Postgres em conexão própria: o turno segue abrindo o escopo dele, com o tenant e o RLS dele.</summary>
public sealed class TravaPorConversaPostgres(IServiceScopeFactory escopos) : ITravaPorConversa
{
    public Task<bool> TentarAsync(Guid conversaId, Func<CancellationToken, Task> acao, CancellationToken ct) =>
        PostgresAdvisoryLock.TentarExecutarEmEscopoProprioAsync(escopos, ChaveDeTravaDaConversa.De(conversaId), acao, ct);
}
