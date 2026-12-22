using EasyStock.Application.UseCases.Atendimento.Assistente;

namespace EasyStock.Infra.Async.Atendimento;

/// <summary>O que o Worker faz com UM turno devido (#3900). Cada chamada roda num escopo de DI com o tenant da empresa já fixado.</summary>
public interface IExecucaoDoTurnoAssistente
{
    Task<ResultadoTurnoDaConversa> ExecutarAsync(Guid empresaId, Guid conversaId, CancellationToken ct);
}

public sealed class ExecucaoDoTurnoAssistente(ExecutarTurnoAssistenteUseCase turno) : IExecucaoDoTurnoAssistente
{
    public Task<ResultadoTurnoDaConversa> ExecutarAsync(Guid empresaId, Guid conversaId, CancellationToken ct) =>
        turno.ExecuteAsync(empresaId, conversaId, ct);
}
