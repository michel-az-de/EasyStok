using EasyStock.Application.UseCases.Atendimento.Programadas;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Api.BackgroundServices;

/// <summary>
/// Disparador das mensagens programadas (S39). A cada rodada: reserva as vencidas num escopo com
/// bypass de RLS (cross-tenant, <c>FOR UPDATE SKIP LOCKED</c>) e envia cada uma num escopo próprio
/// com o tenant da mensagem. Vários processos da API podem rodar juntos: a reserva não duplica.
/// Uma mensagem presa em <c>Enviando</c> por queda do processo vira falha depois do prazo (#4144): não é
/// reenviada sozinha, para não mandar duas vezes.
/// </summary>
public sealed class MensagensProgramadasBackgroundService(
    IServiceProvider serviceProvider,
    IConfiguration configuration,
    ILogger<MensagensProgramadasBackgroundService> logger) : BackgroundService
{
    private const int LotePorRodada = 20;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var intervalo = TimeSpan.FromSeconds(
            configuration.GetValue("Atendimento:MensagensProgramadas:PollingIntervalSeconds", defaultValue: 30));
        logger.LogInformation("MensagensProgramadasBackgroundService iniciado — polling={Intervalo}.", intervalo);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RodadaAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "MensagensProgramadasBackgroundService: erro na rodada — continua no próximo tick.");
            }

            try { await Task.Delay(intervalo, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>
    /// #1615: reserva uma por vez. Reservando o lote inteiro, um deploy ou erro de banco no meio deixava
    /// em <c>Enviando</c> também as que nem tinham sido tentadas, e elas não saíam nem podiam ser canceladas.
    /// #4144: a reservada termina mesmo na parada do processo; o token do host só é olhado entre uma e outra.
    /// </summary>
    private async Task RodadaAsync(CancellationToken ct)
    {
        // #4144: o que o processo anterior deixou em Enviando vira falha; nunca é reenviado.
        using (var scope = serviceProvider.CreateScope())
        {
            using var _ = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().UseRowLevelSecurityBypass();
            var encerradas = await scope.ServiceProvider.GetRequiredService<EncerrarProgramadasSemDesfechoUseCase>()
                .ExecuteAsync(LotePorRodada, ct);
            if (encerradas > 0)
                logger.LogWarning("Mensagens programadas sem desfecho encerradas como falha: {Quantidade}.", encerradas);
        }

        for (var i = 0; i < LotePorRodada && !ct.IsCancellationRequested; i++)
        {
            MensagemReservada? reservada;
            using (var scope = serviceProvider.CreateScope())
            {
                using var _ = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().UseRowLevelSecurityBypass();
                reservada = (await scope.ServiceProvider.GetRequiredService<ReservarMensagensProgramadasUseCase>()
                    .ExecuteAsync(1, CancellationToken.None)).FirstOrDefault();
            }
            if (reservada is null) return;

            try
            {
                using var scope = serviceProvider.CreateScope();
                scope.ServiceProvider.GetRequiredService<EasyStock.Application.Ports.Output.ITenantContextAccessor>()
                    .SetCurrentTenant(reservada.EmpresaId);
                await scope.ServiceProvider.GetRequiredService<DispararMensagemProgramadaUseCase>()
                    .ExecuteAsync(reservada.EmpresaId, reservada.Id, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "MensagensProgramadasBackgroundService: mensagem {Id} falhou — segue para a próxima.", reservada.Id);
            }
        }
    }
}
