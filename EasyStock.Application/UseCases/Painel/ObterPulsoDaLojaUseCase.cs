using EasyStock.Application.Ports.Output.Persistence.Atendimento;

namespace EasyStock.Application.UseCases.Painel;

public sealed record ObterPulsoDaLojaCommand(Guid EmpresaId) : ICommand;

/// <summary>Agregados da loja ao vivo para o deck (#3746). Sem dado de cliente; horários em UTC.</summary>
public sealed record ObterPulsoDaLojaResult(
    DateTime? ProximoAgendadoEm, int PedidosAtrasados, int ConversasAguardando, DateTime? AguardandoDesde);

public sealed class ObterPulsoDaLojaUseCase(
    IPedidoRepository pedidos,
    IConversaRepository conversas,
    TimeProvider relogio)
{
    public async Task<ObterPulsoDaLojaResult> ExecuteAsync(ObterPulsoDaLojaCommand cmd, CancellationToken ct = default)
    {
        UseCaseGuards.EnsureEmpresaId(cmd.EmpresaId);

        var pedidosPulso = await pedidos.ObterPulsoAsync(cmd.EmpresaId, relogio.GetUtcNow().UtcDateTime, ct);
        var conversasPulso = await conversas.ContarAguardandoAtendimentoAsync(cmd.EmpresaId, ct);

        return new ObterPulsoDaLojaResult(
            pedidosPulso.ProximoAgendadoEm, pedidosPulso.Atrasados, conversasPulso.Quantidade, conversasPulso.Desde);
    }
}
