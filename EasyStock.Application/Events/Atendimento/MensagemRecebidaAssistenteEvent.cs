namespace EasyStock.Application.Events.Atendimento;

/// <summary>Enfileirado no outbox quando o cliente fala pelo WhatsApp (#3900): a assistente só agenda o turno com ele.</summary>
public sealed record MensagemRecebidaAssistenteEvent(Guid EmpresaId, Guid ConversaId, Guid MensagemId)
{
    public const string TipoEvento = "atendimento.assistente.mensagem_recebida";
}
