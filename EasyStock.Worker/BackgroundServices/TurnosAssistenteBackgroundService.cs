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

        // Grafo de DI que não resolve: o serviço fica parado e avisa; o host segue de pé (nunca derrubar o Worker).
        if (rodada.VerificarGrafo() is { } erroDoGrafo)
        {
            logger.LogCritical("TurnosAssistenteBackgroundService: grafo do turno da assistente não resolve ({Erro}); o serviço não vai rodar turnos.",
                erroDoGrafo.GetType().Name);
            return;
        }

        loops.Iniciar("turnos-assistente", intervalo);

        while (!stoppingToken.IsCancellationRequested)
        {
            loops.Bater("turnos-assistente");
            try
            {
                // Uma rodada pode ter 20 turnos de até 90 s: o batimento sai depois de cada um.
                await rodada.ExecutarAsync(stoppingToken, () => loops.Bater("turnos-assistente"));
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
