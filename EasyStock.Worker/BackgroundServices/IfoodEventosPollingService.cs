using EasyStock.Infra.Integrations.Marketplace.Ifood;
using EasyStock.Infra.Notifications.Hosting;
using EasyStock.Infra.Postgre.Concurrency;

namespace EasyStock.Worker.BackgroundServices;

/// <summary>
/// Polling de eventos do iFood (F1.3, #3859). Nasce DESLIGADO: só roda com <c>Ifood:Polling:Enabled=true</c> e as credenciais
/// do app (<c>Ifood:ClientId</c> e <c>Ifood:ClientSecret</c>). Desligado, não consulta o banco nem chama o iFood. O intervalo
/// nunca fica abaixo de 30 s (homologação) e o lock de advisory garante um polling só entre as réplicas do Worker.
/// </summary>
public sealed class IfoodEventosPollingService(
    IServiceScopeFactory scopeFactory,
    IfoodEventosPoller poller,
    IConfiguration configuration,
    LoopsDoWorker loops,
    ILogger<IfoodEventosPollingService> logger) : BackgroundService
{
    public const string ChaveLigado = "Ifood:Polling:Enabled";
    public const string ChaveIntervalo = "Ifood:Polling:IntervalSeconds";
    public static readonly TimeSpan IntervaloMinimo = TimeSpan.FromSeconds(30);
    private const string Laco = "ifood-eventos";

    public static bool Ligado(IConfiguration configuration) => configuration.GetValue(ChaveLigado, defaultValue: false);

    public static TimeSpan Intervalo(IConfiguration configuration)
    {
        var configurado = TimeSpan.FromSeconds(configuration.GetValue(ChaveIntervalo, defaultValue: 30));
        return configurado < IntervaloMinimo ? IntervaloMinimo : configurado;
    }

    /// <summary>Um ciclo sob o lock; false quando outra réplica já está com ele.</summary>
    public Task<bool> RodarCicloAsync(CancellationToken ct) =>
        PostgresAdvisoryLock.TentarExecutarEmEscopoProprioAsync(scopeFactory, LockKeys.IfoodEventos, poller.CicloAsync, ct);

    private bool ApiHabilitada()
    {
        using var scope = scopeFactory.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IIfoodApi>().Habilitado;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Ligado(configuration))
        {
            logger.LogInformation("IfoodEventosPollingService desligado ({Chave}=false).", ChaveLigado);
            return;
        }
        if (!ApiHabilitada())
        {
            logger.LogWarning("IfoodEventosPollingService ligado, mas sem credencial do iFood: não roda.");
            return;
        }

        var intervalo = Intervalo(configuration);
        logger.LogInformation("IfoodEventosPollingService iniciado — intervalo={Intervalo}.", intervalo);

        try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
        catch (OperationCanceledException) { return; }

        loops.Iniciar(Laco, TimeSpan.FromMinutes(3));

        while (!stoppingToken.IsCancellationRequested)
        {
            loops.Bater(Laco);
            try
            {
                if (!await RodarCicloAsync(stoppingToken))
                    logger.LogDebug("Polling do iFood: outra réplica está com o lock; pulando o ciclo.");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "IfoodEventosPollingService: erro no ciclo — continuando no próximo.");
            }

            try { await Task.Delay(intervalo, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }

        logger.LogInformation("IfoodEventosPollingService finalizado.");
    }
}
