namespace EasyStock.Application.UseCases.Atendimento.Webhook;

/// <summary>Nomes das filas em processo (<see cref="Ports.Output.IQueueService"/>) do módulo de atendimento.</summary>
public static class FilaAtendimentoNomes
{
    public const string MidiaWhatsApp = "atendimento:midia-whatsapp";
    public const string FotoPerfilWhatsApp = "atendimento:foto-perfil-whatsapp";
}

/// <summary>Enfileirado pelo webhook (S03) para <c>ArmazenadorMidiaWhatsApp</c> (S02) baixar a mídia fora da requisição.</summary>
public sealed record ArmazenarMidiaWhatsAppJob(Guid EmpresaId, Guid ConversaId, string Wamid, string MediaId);

/// <summary>
/// #2155: enfileirado pelo webhook na conversa nova de cliente sem foto, para <c>ColetarFotoPerfilWhatsAppUseCase</c>
/// buscar a foto do perfil fora da requisição. <see cref="Contato"/> é o contato da conversa (wa_id).
/// </summary>
public sealed record ColetarFotoPerfilWhatsAppJob(Guid EmpresaId, Guid ClienteId, string Contato);
