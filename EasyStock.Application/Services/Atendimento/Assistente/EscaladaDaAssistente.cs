using EasyStock.Domain.Entities.Atendimento;

namespace EasyStock.Application.Services.Atendimento.Assistente;

/// <summary>
/// #3900: o único caminho pelo qual a assistente chama a equipe (turno, ferramenta <c>chamar_humano</c> e falha repetida).
/// Em conversa assumida por uma pessoa a assistente nunca escala: <see cref="Conversa.Escalar"/> tira o responsável e
/// <see cref="IEscaladorConversa"/> avisa a equipe por push e WhatsApp, o que atropelaria quem já atende.
/// </summary>
public static class EscaladaDaAssistente
{
    /// <summary>
    /// Escala uma vez só e marca a pessoa chamada. Devolve <c>false</c>, sem tocar na conversa nem no estado, quando a conversa
    /// já está assumida; devolve <c>true</c> também quando a pessoa já tinha sido chamada antes (nada a fazer).
    /// </summary>
    public static async Task<bool> ChamarEquipeAsync(
        IEscaladorConversa escalador, EstadoAssistenteConversa estado, Conversa conversa, string motivo, DateTime agora, CancellationToken ct)
    {
        if (conversa.AssumidaPorUsuarioId is not null) return false;
        if (estado.HumanoChamadoEm is null)
        {
            await escalador.EscalarAsync(conversa.EmpresaId, conversa, motivo, agora, ct);
            estado.MarcarHumanoChamado(agora);
        }

        return true;
    }
}
