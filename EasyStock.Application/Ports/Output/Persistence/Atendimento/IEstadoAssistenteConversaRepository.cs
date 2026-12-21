using EasyStock.Domain.Entities.Atendimento;

namespace EasyStock.Application.Ports.Output.Persistence.Atendimento;

/// <summary>Estado da assistente por conversa (#3900). Sem commit aqui: quem chama grava pela unidade de trabalho.</summary>
public interface IEstadoAssistenteConversaRepository
{
    Task<EstadoAssistenteConversa?> ObterAsync(Guid empresaId, Guid conversaId, CancellationToken ct = default);
    Task AdicionarAsync(EstadoAssistenteConversa estado, CancellationToken ct = default);
}
