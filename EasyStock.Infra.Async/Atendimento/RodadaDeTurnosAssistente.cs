using System.Collections.Concurrent;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Assistente;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace EasyStock.Infra.Async.Atendimento;

/// <summary>
/// #3900, modo sombra: uma rodada do Worker. Lista os turnos devidos de todas as empresas (só ids) e roda cada um em
/// sequência, com escopo de DI novo, tenant fixado ANTES de resolver qualquer coisa que leia dado, trava por conversa e
/// prazo próprio. Falha de um turno não derruba os outros: o turno é adiado com recuo e, na terceira falha seguida da
/// mesma conversa, a equipe é chamada e o turno concluído. O contador de falhas e o recuo (30 s x falhas, no máximo
/// 10 min) ficam em memória do processo: a conversa que falhou não volta antes do prazo mesmo que o adiamento no banco
/// também falhe (reinício recomeça a conta). Conflito de concorrência não é falha: chegou mensagem nova e o turno já foi
/// reagendado. O log leva só ids e o tipo da exceção: nunca texto de cliente.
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
    public static readonly TimeSpan RecuoMaximoEmMemoria = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<Guid, int> _falhas = new();
    private readonly ConcurrentDictionary<Guid, DateTime> _recuoAte = new();

    /// <summary>Resolve o turno e o tratamento de falha num escopo descartável. Devolve o erro, ou null se o grafo de DI resolve.</summary>
    public Exception? VerificarGrafo()
    {
        try
        {
            using var escopo = escopos.CreateScope();
            escopo.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetCurrentTenant(Guid.NewGuid());
            escopo.ServiceProvider.GetRequiredService<IExecucaoDoTurnoAssistente>();
            escopo.ServiceProvider.GetRequiredService<IFalhaDoTurnoAssistente>();
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    /// <param name="aoFimDeCadaTurno">Chamado depois de cada turno devido (rodado ou pulado): o batimento do Worker.</param>
    public async Task<int> ExecutarAsync(CancellationToken ct, Action? aoFimDeCadaTurno = null)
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
            aoFimDeCadaTurno?.Invoke();
        }

        return devidos.Count;
    }

    private async Task RodarAsync(TurnoDevido devido, CancellationToken ct)
    {
        if (_recuoAte.TryGetValue(devido.ConversaId, out var ate) && tempo.GetUtcNow().UtcDateTime < ate) return;

        using var limite = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limite.CancelAfter(prazo ?? PrazoDoTurno);
        try
        {
            ResultadoTurnoDaConversa? resultado = null;
            var rodou = await trava.TentarAsync(devido.ConversaId, async token => resultado = await ExecutarNoEscopoAsync(devido, token), limite.Token);
            if (rodou)
            {
                if (resultado is not null) LogarDesfecho(devido, resultado);
                _falhas.TryRemove(devido.ConversaId, out _);
                _recuoAte.TryRemove(devido.ConversaId, out _);
            }
        }
        catch (Exception ex) when (EhConflitoDeConcorrencia(ex))
        {
            logger.LogInformation("Turno da assistente reagendado por mensagem nova durante a execução: empresa={EmpresaId} conversa={ConversaId}.",
                devido.EmpresaId, devido.ConversaId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("Turno da assistente falhou: empresa={EmpresaId} conversa={ConversaId} erro={Erro}.",
                devido.EmpresaId, devido.ConversaId, ex.GetType().Name);
            await TratarFalhaAsync(devido, ct);
        }
    }

    /// <summary>Falha técnica leva só o desfecho: o motivo traz a mensagem da exceção do provedor, que pode ter texto livre.</summary>
    private void LogarDesfecho(TurnoDevido devido, ResultadoTurnoDaConversa resultado)
    {
        if (resultado.Desfecho == DesfechoTurno.Falha)
            logger.LogInformation("Turno da assistente concluído: empresa={EmpresaId} conversa={ConversaId} desfecho={Desfecho}.",
                devido.EmpresaId, devido.ConversaId, resultado.Desfecho);
        else
            logger.LogInformation("Turno da assistente concluído: empresa={EmpresaId} conversa={ConversaId} desfecho={Desfecho} motivo={Motivo}.",
                devido.EmpresaId, devido.ConversaId, resultado.Desfecho, resultado.Motivo);
    }

    private async Task<ResultadoTurnoDaConversa> ExecutarNoEscopoAsync(TurnoDevido devido, CancellationToken ct)
    {
        using var escopo = escopos.CreateScope();
        escopo.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetCurrentTenant(devido.EmpresaId);
        return await escopo.ServiceProvider.GetRequiredService<IExecucaoDoTurnoAssistente>()
            .ExecutarAsync(devido.EmpresaId, devido.ConversaId, ct);
    }

    private static bool EhConflitoDeConcorrencia(Exception ex)
    {
        for (var atual = ex; atual is not null; atual = atual.InnerException)
            if (atual is DbUpdateConcurrencyException) return true;
        return false;
    }

    private async Task TratarFalhaAsync(TurnoDevido devido, CancellationToken ct)
    {
        try
        {
            var falhas = _falhas.AddOrUpdate(devido.ConversaId, 1, (_, atual) => atual + 1);
            var espera = TimeSpan.FromTicks(Math.Min(RecuoBase.Ticks * falhas, RecuoMaximoEmMemoria.Ticks));
            _recuoAte[devido.ConversaId] = tempo.GetUtcNow().UtcDateTime + espera;
            using var escopo = escopos.CreateScope();
            escopo.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetCurrentTenant(devido.EmpresaId);
            var execucao = escopo.ServiceProvider.GetRequiredService<IFalhaDoTurnoAssistente>();
            if (falhas >= FalhasParaEscalar)
            {
                await execucao.EscalarEConcluirAsync(devido.EmpresaId, devido.ConversaId, ct);
                _falhas.TryRemove(devido.ConversaId, out _);
                _recuoAte.TryRemove(devido.ConversaId, out _);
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
