using EasyStock.Application.Common;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Inbox;
using EasyStock.Infra.Postgre.Concurrency;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Api.BackgroundServices;

/// <summary>
/// #3564: uma vez por noite (hora de Brasília, padrão 4h, <c>Atendimento:EncerramentoNoturno:Hora</c>) encerra as conversas
/// paradas há 24 h, ou há 7 dias quando o cliente falou por último (<see cref="EncerrarConversasVencidasUseCase"/>). A regra é idempotente, então repetir a rodada na mesma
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
                if (local.Hour == hora && _ultimaRodada != hoje) // só na hora marcada: restart à tarde não encerra no expediente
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
            var porEmpresa = new Dictionary<Guid, int>();
            var tentadas = new HashSet<Guid>(); // a recusada sob trava ou que falhou não volta no mesmo laço
            while (!token.IsCancellationRequested)
            {
                var lote = (await sp.GetRequiredService<EncerrarConversasVencidasUseCase>().ListarAsync(token))
                    .Where(c => tentadas.Add(c.ConversaId)).ToList();
                if (lote.Count == 0) break;
                foreach (var item in lote)
                    if (await EncerrarUmaAsync(item, token))
                        porEmpresa[item.EmpresaId] = porEmpresa.GetValueOrDefault(item.EmpresaId) + 1;
            }
            if (porEmpresa.Count > 0)
                logger.LogInformation("Encerramento noturno: {Total} conversa(s) encerrada(s); por empresa: {PorEmpresa}.",
                    porEmpresa.Values.Sum(), string.Join(", ", porEmpresa.Select(p => $"{p.Key}={p.Value}")));
        }, ct);
    }

    /// <summary>Escopo próprio com o tenant da conversa; falha de uma não derruba as outras.</summary>
    private async Task<bool> EncerrarUmaAsync(ConversaVencida item, CancellationToken ct)
    {
        try
        {
            using var escopo = serviceProvider.CreateScope();
            escopo.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetCurrentTenant(item.EmpresaId);
            return await escopo.ServiceProvider.GetRequiredService<EncerrarConversasVencidasUseCase>().EncerrarAsync(item, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Encerramento noturno: a conversa {ConversaId} não foi encerrada.", item.ConversaId);
            return false;
        }
    }
}
