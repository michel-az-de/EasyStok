using System.Collections.Concurrent;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace EasyStock.Infra.Async.Atendimento;

/// <summary>
/// #3900, modo sombra: uma rodada do Worker. Lista os turnos devidos de todas as empresas (só ids) e roda cada um em
/// sequência, com escopo de DI novo, tenant fixado ANTES de resolver qualquer coisa que leia dado, trava por conversa e
/// prazo próprio. Falha de um turno não derruba os outros: o turno é adiado com recuo e, na terceira falha seguida da
/// mesma conversa, a equipe é chamada e o turno concluído. O contador de falhas fica em memória do processo (reinício
/// recomeça a conta). O log leva só ids e o tipo da exceção: nunca texto de cliente.
/// </summary>
public sealed class RodadaDeTurnosAssistente(
    IServiceScopeFactory escopos,
    ITravaPorConversa trava,
    TimeProvider tempo,
    ILogger<RodadaDeTurnosAssistente> logger,
    TimeSpan? prazo = null)
{
    public const int LotePorRodada = 20;
    public const int FalhasParaEscalar = 3;
    public static readonly TimeSpan PrazoDoTurno = TimeSpan.FromSeconds(90);
    public static readonly TimeSpan RecuoBase = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<Guid, int> _falhas = new();

    public async Task<int> ExecutarAsync(CancellationToken ct)
    {
        IReadOnlyList<TurnoDevido> devidos;
        using (var escopo = escopos.CreateScope())
        {
            devidos = await escopo.ServiceProvider.GetRequiredService<IEstadoAssistenteConversaRepository>()
                .ListarTurnosDevidosAsync(tempo.GetUtcNow().UtcDateTime, LotePorRodada, ct);
        }

        foreach (var devido in devidos)
        {
            ct.ThrowIfCancellationRequested();
            await RodarAsync(devido, ct);
        }

        return devidos.Count;
    }

    private async Task RodarAsync(TurnoDevido devido, CancellationToken ct)
    {
        using var limite = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limite.CancelAfter(prazo ?? PrazoDoTurno);
        try
        {
            var rodou = await trava.TentarAsync(devido.ConversaId, token => ExecutarNoEscopoAsync(devido, token), limite.Token);
            if (rodou) _falhas.TryRemove(devido.ConversaId, out _);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("Turno da assistente falhou: empresa={EmpresaId} conversa={ConversaId} erro={Erro}.",
                devido.EmpresaId, devido.ConversaId, ex.GetType().Name);
            await TratarFalhaAsync(devido, ct);
        }
    }

    private async Task ExecutarNoEscopoAsync(TurnoDevido devido, CancellationToken ct)
    {
        using var escopo = escopos.CreateScope();
        escopo.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetCurrentTenant(devido.EmpresaId);
        await escopo.ServiceProvider.GetRequiredService<IExecucaoDoTurnoAssistente>()
            .ExecutarAsync(devido.EmpresaId, devido.ConversaId, ct);
    }

    private async Task TratarFalhaAsync(TurnoDevido devido, CancellationToken ct)
    {
        try
        {
            var falhas = _falhas.AddOrUpdate(devido.ConversaId, 1, (_, atual) => atual + 1);
            using var escopo = escopos.CreateScope();
            escopo.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetCurrentTenant(devido.EmpresaId);
            var execucao = escopo.ServiceProvider.GetRequiredService<IExecucaoDoTurnoAssistente>();
            if (falhas >= FalhasParaEscalar)
            {
                await execucao.EscalarEConcluirAsync(devido.EmpresaId, devido.ConversaId, ct);
                _falhas.TryRemove(devido.ConversaId, out _);
                return;
            }

            var recuo = TimeSpan.FromTicks(RecuoBase.Ticks << (falhas - 1));
            await execucao.AdiarAsync(devido.EmpresaId, devido.ConversaId, tempo.GetUtcNow().UtcDateTime + recuo, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError("Turno da assistente: falha ao adiar ou escalar: empresa={EmpresaId} conversa={ConversaId} erro={Erro}.",
                devido.EmpresaId, devido.ConversaId, ex.GetType().Name);
        }
    }
}
