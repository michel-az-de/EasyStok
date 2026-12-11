using EasyStock.Domain.Entities.Atendimento;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// Passa a conversa para a dona (ferramenta <c>escalar_para_dona</c>, limite de iterações do
/// agente e ações de botão ainda sem handler automático). Não faz commit: quem chama confirma.
/// Implementação: <see cref="UseCases.Atendimento.EscalarConversaUseCase"/> (S07).
/// </summary>
public interface IEscaladorConversa
{
    Task EscalarAsync(Guid empresaId, Conversa conversa, string motivo, DateTime agora, CancellationToken ct = default);

    /// <summary>
    /// #3682: avisa a equipe (nota interna, Push, WhatsApp e SSE) sem mudar a situação nem o responsável: o Assistente
    /// segue. O mesmo aviso (conversa e <paramref name="categoria"/>, ou o motivo se ela faltar) não se repete em 10 minutos.
    /// </summary>
    Task AvisarAsync(Guid empresaId, Conversa conversa, string motivo, DateTime agora, CancellationToken ct = default, string? categoria = null);

    /// <summary>
    /// #3682: avisa e segue; se o turno anterior da conversa também terminou em aviso, para o Assistente
    /// (<see cref="EscalarAsync"/>). Dois avisos seguidos viram escalada.
    /// </summary>
    Task AvisarOuPararAsync(Guid empresaId, Conversa conversa, string motivo, DateTime agora, CancellationToken ct = default, string? categoria = null);
}
