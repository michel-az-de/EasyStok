using EasyStock.Infra.Async.Atendimento;
using EasyStock.Infra.Notifications.Hosting;

namespace EasyStock.Worker.BackgroundServices;

/// <summary>
/// Roda os turnos devidos da assistente de atendimento (#3900, modo sombra). O ritmo e o laço ficam aqui; a regra está em
/// <see cref="RodadaDeTurnosAssistente"/>. Sem flag ligada nas lojas não há turno agendado, então a rodada sai vazia.
/// <c>Atendimento:Assistente:PollingIntervalSeconds</c> muda o ritmo (padrão 5 s).
/// </summary>
public sealed class TurnosAssistenteBackgroundService(
    RodadaDeTurnosAssistente rodada,
    IConfiguration configuration,
    LoopsDoWorker loops,
    ILogger<TurnosAssistenteBackgroundService> logger) : BackgroundService
{
    public const int IntervaloPadraoEmSegundos = 5;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var segundos = configuration.GetValue("Atendimento:Assistente:PollingIntervalSeconds", IntervaloPadraoEmSegundos);
        var intervalo = TimeSpan.FromSeconds(segundos > 0 ? segundos : IntervaloPadraoEmSegundos);
        logger.LogInformation("TurnosAssistenteBackgroundService iniciado — polling={Intervalo}.", intervalo);
        loops.Iniciar("turnos-assistente", intervalo);

        while (!stoppingToken.IsCancellationRequested)
        {
            loops.Bater("turnos-assistente");
            try
            {
                await rodada.ExecutarAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "TurnosAssistenteBackgroundService: falha na rodada; a próxima sai em {Intervalo}.", intervalo);
            }

            try { await Task.Delay(intervalo, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
