namespace EasyStock.Application.Events.Atendimento;

/// <summary>Enfileirado no outbox quando a primeira mensagem de um contato abre uma conversa (avisa a equipe no aparelho).</summary>
public sealed record ConversaAbertaEvent(Guid ConversaId, Guid? ClienteId)
{
    public const string TipoEvento = "conversa.aberta";
}
