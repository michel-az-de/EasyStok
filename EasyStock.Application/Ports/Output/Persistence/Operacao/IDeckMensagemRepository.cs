using EasyStock.Domain.Entities.Operacao;

namespace EasyStock.Application.Ports.Output.Persistence.Operacao;

/// <summary>
/// Mensagens do deck (#3612). <c>empresaId</c> no WHERE de toda consulta além do filtro global e do RLS
/// (ADR-0010). Entrega e resposta são UPDATE condicional: devolvem false quando a linha não estava mais
/// aberta (outra resposta, vencida), e o chamador relê para saber o motivo.
/// </summary>
public interface IDeckMensagemRepository
{
    Task<DeckMensagem?> ObterAsync(Guid empresaId, Guid id, CancellationToken ct = default);
    Task<DeckMensagem?> ObterPorChaveAsync(Guid empresaId, string chaveIdempotencia, CancellationToken ct = default);

    /// <summary>Não respondidas e não vencidas.</summary>
    Task<int> ContarAbertasAsync(Guid empresaId, DateTime agora, CancellationToken ct = default);

    /// <summary>Abertas, mais antigas primeiro.</summary>
    Task<IReadOnlyList<DeckMensagem>> ListarAbertasAsync(Guid empresaId, DateTime agora, int limite, CancellationToken ct = default);

    /// <summary>Grava; false quando a chave de idempotência já existe na empresa (corrida entre duas criações).</summary>
    Task<bool> AdicionarAsync(DeckMensagem mensagem, CancellationToken ct = default);

    /// <summary>Pendente e não vencida vira entregue.</summary>
    Task<bool> MarcarEntregueAsync(Guid empresaId, Guid id, DateTime agora, CancellationToken ct = default);

    /// <summary>Aberta e não vencida vira respondida com a opção.</summary>
    Task<bool> ResponderAsync(Guid empresaId, Guid id, string? opcao, DateTime agora, CancellationToken ct = default);
}
