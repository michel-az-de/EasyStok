using EasyStock.Application.Services.Notifications;
using EasyStock.Application.Ports.Output.Persistence.Operacao;

namespace EasyStock.Api.BackgroundServices;

/// <summary>
/// Avisos externos de uma rodada do <see cref="ImpressaoPendenteAlertaJob"/> (#3631). O Warning sai uma vez por
/// canhoto: quando <c>NotificarImpressaoTravadaUseCase</c> devolve true (enfileirou agora; o banco deduplica por
/// <c>CorrelationId</c>), e o repetido vai para Debug. Com <c>Notifications:Prazos:Habilitado=false</c> o use case
/// devolve sempre false e nada é enfileirado; o canhoto não pode ficar mudo, então o Warning sai uma vez por canhoto
/// por processo (<paramref name="jaLogadas"/>), esquecido quando ele deixa a fila. Reinício do processo repete uma vez.
/// </summary>
public static class RodadaImpressaoAtrasada
{
    public static async Task AvisarAsync(IReadOnlyList<ImpressaoAtrasada> atrasadas, PrazosOptions prazos,
        Func<ImpressaoAtrasada, CancellationToken, Task<bool>> notificar, HashSet<Guid> jaLogadas,
        ILogger logger, CancellationToken ct)
    {
        if (atrasadas.Count == 0) { jaLogadas.Clear(); return; }
        var prazosHabilitado = prazos.Habilitado;
        if (!prazosHabilitado) jaLogadas.IntersectWith(atrasadas.Select(a => a.ImpressaoId));
        logger.LogDebug("ImpressaoPendenteAlertaJob: {Atrasadas} canhoto(s) pendente(s) além do limite.", atrasadas.Count);
        foreach (var impressao in atrasadas)
        {
            try
            {
                var enfileirou = await notificar(impressao, ct);
                var avisar = prazosHabilitado ? enfileirou : jaLogadas.Add(impressao.ImpressaoId);
                if (avisar)
                    logger.LogWarning("ImpressaoPendenteAlertaJob: canhoto {ImpressaoId} do pedido {PedidoId} pendente desde {CriadaEm:o}.",
                        impressao.ImpressaoId, impressao.PedidoId, impressao.CriadaEm);
                else
                    logger.LogDebug("ImpressaoPendenteAlertaJob: canhoto {ImpressaoId} segue pendente, já avisado.", impressao.ImpressaoId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "ImpressaoPendenteAlertaJob: falha ao enfileirar o aviso da impressão {ImpressaoId}.",
                    impressao.ImpressaoId);
            }
        }
    }
}
