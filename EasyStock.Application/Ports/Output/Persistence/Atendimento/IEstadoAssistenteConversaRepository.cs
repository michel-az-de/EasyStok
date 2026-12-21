using EasyStock.Domain.Entities.Atendimento;

namespace EasyStock.Application.Ports.Output.Persistence.Atendimento;

/// <summary>Estado da assistente por conversa (#3900). Sem commit aqui: quem chama grava pela unidade de trabalho.</summary>
public interface IEstadoAssistenteConversaRepository
{
    Task<EstadoAssistenteConversa?> ObterAsync(Guid empresaId, Guid conversaId, CancellationToken ct = default);
    Task AdicionarAsync(EstadoAssistenteConversa estado, CancellationToken ct = default);

    /// <summary>
    /// Turnos devidos (<c>TurnoDevidoEm &lt;= agora</c>) de TODAS as empresas, do mais antigo, no máximo <paramref name="limite"/>.
    /// Só devolve os dois ids: nenhum dado de conversa sai daqui. Cross-tenant por natureza (o Worker não tem tenant ao varrer).
    /// </summary>
    Task<IReadOnlyList<TurnoDevido>> ListarTurnosDevidosAsync(DateTime agora, int limite, CancellationToken ct = default);
}

/// <summary>Conversa com turno da assistente a rodar; o Worker fixa o tenant em <see cref="EmpresaId"/> antes de tocar nela.</summary>
public sealed record TurnoDevido(Guid EmpresaId, Guid ConversaId);
