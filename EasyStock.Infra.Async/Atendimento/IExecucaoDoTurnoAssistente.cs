using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Assistente;

namespace EasyStock.Infra.Async.Atendimento;

/// <summary>O que o Worker faz com UM turno devido (#3900). Cada chamada roda num escopo de DI com o tenant da empresa já fixado.</summary>
public interface IExecucaoDoTurnoAssistente
{
    Task ExecutarAsync(Guid empresaId, Guid conversaId, CancellationToken ct);

    /// <summary>Turno que falhou: volta a ficar devido só em <paramref name="devidoEm"/>.</summary>
    Task AdiarAsync(Guid empresaId, Guid conversaId, DateTime devidoEm, CancellationToken ct);

    /// <summary>Falhas demais: chama a pessoa da equipe e conclui o turno, para não girar para sempre.</summary>
    Task EscalarEConcluirAsync(Guid empresaId, Guid conversaId, CancellationToken ct);
}

public sealed class ExecucaoDoTurnoAssistente(
    ExecutarTurnoAssistenteUseCase turno,
    IEstadoAssistenteConversaRepository estados,
    IConversaRepository conversas,
    IEscaladorConversa escalador,
    IUnitOfWork unitOfWork,
    TimeProvider tempo) : IExecucaoDoTurnoAssistente
{
    public Task ExecutarAsync(Guid empresaId, Guid conversaId, CancellationToken ct) =>
        turno.ExecuteAsync(empresaId, conversaId, ct);

    public async Task AdiarAsync(Guid empresaId, Guid conversaId, DateTime devidoEm, CancellationToken ct)
    {
        var estado = await estados.ObterAsync(empresaId, conversaId, ct);
        if (estado?.TurnoDevidoEm is null) return;
        estado.AdiarTurno(devidoEm, tempo.GetUtcNow().UtcDateTime);
        await unitOfWork.CommitAsync();
    }

    public async Task EscalarEConcluirAsync(Guid empresaId, Guid conversaId, CancellationToken ct)
    {
        var estado = await estados.ObterAsync(empresaId, conversaId, ct);
        if (estado?.TurnoDevidoEm is null) return;
        var agora = tempo.GetUtcNow().UtcDateTime;
        if (estado.HumanoChamadoEm is null
            && await conversas.ObterPorIdAsync(empresaId, conversaId, ct) is { } conversa && conversa.EmpresaId == empresaId)
        {
            await escalador.EscalarAsync(empresaId, conversa, ExecutarTurnoAssistenteUseCase.MotivoFalha, agora, ct);
            estado.MarcarHumanoChamado(agora);
        }

        estado.ConcluirTurno(agora);
        await unitOfWork.CommitAsync();
    }
}
