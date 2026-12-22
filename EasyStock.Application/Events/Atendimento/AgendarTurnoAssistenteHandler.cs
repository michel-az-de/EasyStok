using System.Text.Json;
using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.UseCases.FeatureFlags;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Integration;

namespace EasyStock.Application.Events.Atendimento;

/// <summary>
/// #3900, modo sombra: a fala do cliente só AGENDA o turno da assistente (<c>AgendarTurno</c> com a janela de rajada).
/// Não roda turno, não chama o modelo e não espera: quem roda é o serviço do Worker, fora do despacho do outbox.
/// Com a flag da loja desligada não faz nada, nem cria estado.
/// </summary>
public sealed class AgendarTurnoAssistenteHandler(
    IEstadoAssistenteConversaRepository estados,
    ITenantFeatureFlagRepository flags,
    IUnitOfWork unitOfWork,
    TimeProvider tempo,
    ILogger<AgendarTurnoAssistenteHandler> logger) : IIntegrationEventHandler
{
    /// <summary>Espera depois da última fala do cliente: as mensagens seguidas dele viram um turno só.</summary>
    public static readonly TimeSpan JanelaDeRajada = TimeSpan.FromSeconds(8);

    public string TipoEvento => MensagemRecebidaAssistenteEvent.TipoEvento;

    public async Task HandleAsync(OutboxEventoIntegracao evento, CancellationToken ct)
    {
        var recebida = JsonSerializer.Deserialize<MensagemRecebidaAssistenteEvent>(evento.PayloadJson, AvisoNoAparelhoJson.Opcoes);
        if (recebida is null || recebida.ConversaId == Guid.Empty) return;

        var empresaId = evento.EmpresaId;
        var ligadas = await flags.ListarAtivasAsync(empresaId, ct);
        if (!ligadas.Contains(FeatureCatalogo.AssistenteSombra, StringComparer.OrdinalIgnoreCase))
        {
            logger.LogInformation("Assistente em sombra desligada para a loja: turno não agendado. empresa={EmpresaId} conversa={ConversaId}.",
                empresaId, recebida.ConversaId);
            return;
        }

        var agora = tempo.GetUtcNow().UtcDateTime;
        var estado = await estados.ObterAsync(empresaId, recebida.ConversaId, ct);
        if (estado is null)
        {
            estado = EstadoAssistenteConversa.Criar(empresaId, recebida.ConversaId, agora);
            await estados.AdicionarAsync(estado, ct);
        }

        var devidoEm = agora + JanelaDeRajada;
        estado.AgendarTurno(devidoEm, agora);
        await unitOfWork.CommitAsync();
        logger.LogInformation("Turno da assistente agendado: empresa={EmpresaId} conversa={ConversaId} devidoEm={DevidoEm}.",
            empresaId, recebida.ConversaId, devidoEm);
    }
}
