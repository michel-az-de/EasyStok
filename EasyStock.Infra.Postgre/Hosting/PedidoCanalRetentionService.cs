using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Infra.Postgre.Concurrency;
using EasyStock.Infra.Postgre.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace EasyStock.Infra.Postgre.Hosting;

/// <summary>
/// #3970 (C1-2, D20): o documento da cliente e o JSON bruto do pedido de canal são dado pessoal e saem depois de 1 ano
/// (<c>PedidoCanal.RetencaoEmAnos</c>). Uma vez por dia o serviço apaga os vencidos; os valores do pedido ficam.
/// <para>
/// <c>pedido_canal</c> tem RLS forçado e o job roda sem tenant, então a rodada liga o bypass antes de a conexão abrir
/// (o interceptor lê a flag no open). A regra de retenção mora só no repositório.
/// </para>
/// </summary>
public sealed class PedidoCanalRetentionService(
    IServiceProvider serviceProvider, TimeProvider relogio, ILogger<PedidoCanalRetentionService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Não compete com a subida.
            await Task.Delay(TimeSpan.FromMinutes(9), relogio, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RodadaAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Expurgo do pedido de canal falhou; tenta de novo em 24 h.");
                }

                await Task.Delay(TimeSpan.FromHours(24), relogio, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Desligamento do host.
        }
    }

    public async Task RodadaAsync(CancellationToken ct)
    {
        using var scope = serviceProvider.CreateScope();
        var sp = scope.ServiceProvider;
        using var _ = sp.GetRequiredService<EasyStockDbContext>().UseRowLevelSecurityBypass();

        await sp.GetRequiredService<PostgresAdvisoryLock>().TentarExecutarAsync(LockKeys.RetencaoPedidoCanal, async token =>
        {
            var apagados = await sp.GetRequiredService<IPedidoCanalRepository>().ExpurgarAsync(relogio.GetUtcNow().UtcDateTime, token);
            if (apagados > 0)
                logger.LogInformation("Expurgo do pedido de canal: {Quantidade} registros sem documento e JSON bruto.", apagados);
        }, ct);
    }
}
