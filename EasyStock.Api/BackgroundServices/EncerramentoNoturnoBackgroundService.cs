using EasyStock.Application.Common;
using EasyStock.Application.UseCases.Atendimento.Inbox;
using EasyStock.Infra.Postgre.Concurrency;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Api.BackgroundServices;

/// <summary>
/// #3564: uma vez por noite (hora de Brasília, padrão 4h, <c>Atendimento:EncerramentoNoturno:Hora</c>) encerra as conversas
/// paradas há 24 h (<see cref="EncerrarConversasVencidasUseCase"/>). A regra é idempotente, então repetir a rodada na mesma
/// hora não faz mal; o job confere a cada 10 min e roda uma vez por dia. Cross-tenant: liga o bypass de RLS antes de o advisory
/// lock abrir a conexão, e o lock deixa uma réplica só encerrando. Desligado por <c>BackgroundJobs:EnableEncerramentoNoturno=false</c>.
/// </summary>
public sealed class EncerramentoNoturnoBackgroundService(
    IServiceProvider serviceProvider,
    IConfiguration configuration,
    TimeProvider relogio,
    ILogger<EncerramentoNoturnoBackgroundService> logger) : BackgroundService
{
    public const int HoraPadrao = 4;
    private static readonly TimeSpan Intervalo = TimeSpan.FromMinutes(10);
    private DateOnly? _ultimaRodada;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var hora = Math.Clamp(configuration.GetValue("Atendimento:EncerramentoNoturno:Hora", HoraPadrao), 0, 23);
        logger.LogInformation("EncerramentoNoturnoBackgroundService iniciado — todo dia às {Hora}h (Brasília).", hora);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var agora = relogio.GetUtcNow().UtcDateTime;
                var local = HorarioBrasil.ConverterParaBrasilia(agora);
                var hoje = DateOnly.FromDateTime(local);
                if (local.Hour >= hora && _ultimaRodada != hoje)
                {
                    await RodadaAsync(stoppingToken);
                    _ultimaRodada = hoje;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "EncerramentoNoturnoBackgroundService: erro na rodada — tenta de novo no próximo tick.");
            }

            try { await Task.Delay(Intervalo, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task RodadaAsync(CancellationToken ct)
    {
        using var scope = serviceProvider.CreateScope();
        var sp = scope.ServiceProvider;
        using var _ = sp.GetRequiredService<EasyStockDbContext>().UseRowLevelSecurityBypass();

        await sp.GetRequiredService<PostgresAdvisoryLock>().TentarExecutarAsync(LockKeys.EncerramentoNoturno, async token =>
        {
            var resultado = await sp.GetRequiredService<EncerrarConversasVencidasUseCase>().ExecuteAsync(token);
            if (resultado.Encerradas > 0)
                logger.LogInformation("Encerramento noturno: {Total} conversa(s) encerrada(s); por empresa: {PorEmpresa}.",
                    resultado.Encerradas, string.Join(", ", resultado.PorEmpresa.Select(p => $"{p.Key}={p.Value}")));
        }, ct);
    }
}
