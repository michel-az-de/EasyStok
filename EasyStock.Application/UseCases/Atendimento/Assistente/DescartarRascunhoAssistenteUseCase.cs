using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Inbox;

namespace EasyStock.Application.UseCases.Atendimento.Assistente;

/// <summary>#3900: a dona descarta o rascunho da assistente. Idempotente: sem estado ou sem rascunho não grava nada.
/// `rascunhoEm` (o `em` que o GET devolveu) diz qual rascunho: se já há outro, não descarta.</summary>
public sealed class DescartarRascunhoAssistenteUseCase(
    IConversaRepository conversas,
    IEstadoAssistenteConversaRepository estados,
    IUnitOfWork unitOfWork,
    TimeProvider tempo)
{
    public async Task ExecuteAsync(Guid empresaId, Guid conversaId, DateTime? rascunhoEm = null, CancellationToken ct = default)
    {
        if (await conversas.ObterSituacaoAsync(empresaId, conversaId, ct) is null)
            throw new ConversaNaoEncontradaException(conversaId);

        var estado = await estados.ObterAsync(empresaId, conversaId, ct);
        if (estado?.RascunhoTexto is null) return;

        // Menos de 1 ms: absorve o arredondamento do JSON.
        if (rascunhoEm is { } esperado && estado.RascunhoEm is { } atual && (atual - esperado).Duration() >= TimeSpan.FromMilliseconds(1)) return;

        estado.DescartarRascunho(tempo.GetUtcNow().UtcDateTime);
        await unitOfWork.CommitAsync();
    }
}
