using EasyStock.Domain.Entities.Atendimento;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// Passa a conversa para a dona (ocorrência aberta com conversa e cliente bloqueado). Não faz commit: quem chama confirma.
/// Implementação: <see cref="UseCases.Atendimento.EscalarConversaUseCase"/> (S07).
/// </summary>
public interface IEscaladorConversa
{
    Task EscalarAsync(Guid empresaId, Conversa conversa, string motivo, DateTime agora, CancellationToken ct = default);

}
