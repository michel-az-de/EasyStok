using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Entregas;
using EasyStock.Infra.Postgre.Concurrency;

namespace EasyStock.Api.BackgroundServices;

/// <summary>
/// Consulta de contingência das corridas da Lalamove (#2160, R6). O webhook chega fora de ordem, pode não chegar, e
/// a Lalamove desativa a URL depois de 10 falhas: a cada 2 min, cada corrida da API em curso é reconsultada pelo mesmo
/// <see cref="SincronizarCorridaUseCase"/> do webhook. A corrida que ficou "solicitando" sem o id do pedido não entra:
/// só a atendente, conferindo o painel da Lalamove, a libera (#2168). Depois de cada sincronismo, a corrida que segue
/// ativa com todos os pedidos cancelados é cancelada de novo (#3789). Advisory lock: só um host roda a rodada.
/// Desligado por <c>BackgroundJobs:EnableCorridasLalamove=false</c>.
/// </summary>
public sealed class CorridasLalamoveJob(IServiceProvider serviceProvider, ILogger<CorridasLalamoveJob> logger) : BackgroundService
{
    private const long LockKeyJob = 0x436F7272694C616CL; // "CorriLal"
    private const int MaximoPorRodada = 100;
    private static readonly TimeSpan Intervalo = TimeSpan.FromMinutes(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(50), stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RodarComTravaAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "CorridasLalamoveJob: erro na rodada.");
            }

            try { await Task.Delay(Intervalo, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    private Task RodarComTravaAsync(CancellationToken ct) =>
        PostgresAdvisoryLock.TentarExecutarEmEscopoProprioAsync(serviceProvider.GetRequiredService<IServiceScopeFactory>(), LockKeyJob, ProcessarAsync, ct);

    public async Task ProcessarAsync(CancellationToken ct)
    {
        IReadOnlyList<CorridaLocalizada> emCurso;
        using (var scope = serviceProvider.CreateScope())
            emCurso = await scope.ServiceProvider.GetRequiredService<ICorridaExternaRepository>().ListarEmCursoAsync(MaximoPorRodada, ct);
        if (emCurso.Count == 0) return;

        var falhas = 0;
        foreach (var corrida in emCurso)
        {
            // #3789: a corrida de viagem com todos os pedidos cancelados volta a tentar o cancelamento. Vem antes e separada do
            // sincronismo: com a Lalamove fora do ar ele falha, e é aí que a operação precisa do aviso.
            if (!await TentarAsync<ReconciliarCorridaDePedidoCanceladoUseCase>(corrida, uc => uc.ExecuteAsync(corrida.EmpresaId, corrida.CorridaId, ct), ct)) falhas++;
            if (!await TentarAsync<SincronizarCorridaUseCase>(corrida, uc => uc.ExecuteAsync(corrida.EmpresaId, corrida.CorridaId, ct), ct)) falhas++;
        }
        logger.LogInformation("CorridasLalamoveJob: em curso={Total} falhas={Falhas}", emCurso.Count, falhas);
    }

    /// <summary>Um escopo por passo: DbContext limpo e o tenant da corrida só nele. Uma falha não pula o resto.</summary>
    private async Task<bool> TentarAsync<T>(CorridaLocalizada corrida, Func<T, Task> passo, CancellationToken ct) where T : notnull
    {
        try
        {
            using var scope = serviceProvider.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetCurrentTenant(corrida.EmpresaId);
            await passo(scope.ServiceProvider.GetRequiredService<T>());
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "CorridasLalamoveJob: {Passo} falhou na corrida {CorridaId}.", typeof(T).Name, corrida.CorridaId);
            return false;
        }
    }
}
