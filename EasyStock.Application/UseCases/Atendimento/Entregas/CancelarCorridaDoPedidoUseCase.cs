using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Domain.Enums.Atendimento;

namespace EasyStock.Application.UseCases.Atendimento.Entregas;

/// <summary>
/// entregas-3: cancelar o pedido cancela a corrida ativa dele no provedor, senão ela segue cobrando. Roda DEPOIS do commit
/// do cancelamento e nunca lança: falha do provedor não desfaz o cancelamento; vira evento na trilha do pedido, que a
/// equipe vê. Viagem com outros pedidos não é cancelada (só avisa).
/// </summary>
public sealed class CancelarCorridaDoPedidoUseCase(
    IViagemRepository viagens, ICorridaExternaRepository corridas, CancelarCorridaUseCase cancelar,
    IPedidoRepository pedidos, IUnitOfWork unitOfWork, TimeProvider relogio, ILogger<CancelarCorridaDoPedidoUseCase> logger)
{
    public const string EventoCancelada = "corrida_cancelada";
    public const string EventoAConferir = "corrida_a_conferir";

    public async Task ExecuteAsync(Guid empresaId, Guid pedidoId, Guid? usuarioId, CancellationToken ct = default)
    {
        try
        {
            var viagem = await viagens.ObterAtivaDoPedidoAsync(empresaId, pedidoId, ct);
            if (viagem is null) return;
            var ativa = (await corridas.ListarDaViagemAsync(empresaId, viagem.Id, ct))
                .FirstOrDefault(c => c.Origem == OrigemCorridaExterna.Api && c.Ativa);
            if (ativa is null) return;

            var evento = await TentarCancelarAsync(empresaId, viagem.Id, ativa.Id, viagem.Paradas.Count, ct);
            if (evento is not var (tipo, detalhes)) return;
            await pedidos.AddEventoAsync(new Domain.Entities.PedidoEvento
            {
                Id = Guid.NewGuid(), PedidoId = pedidoId, Tipo = tipo, Detalhes = detalhes, UsuarioId = usuarioId,
                Origem = "corrida", OcorridoEm = relogio.GetUtcNow().UtcDateTime,
            });
            await unitOfWork.CommitAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Pedido {Pedido} cancelado, mas a corrida dele no provedor não pôde ser tratada.", pedidoId);
        }
    }

    /// <summary>Nulo quando a corrida já tinha terminado sem entregar (nada a cancelar nem a conferir).</summary>
    private async Task<(string Tipo, string Detalhes)?> TentarCancelarAsync(
        Guid empresaId, Guid viagemId, Guid corridaId, int paradas, CancellationToken ct)
    {
        if (paradas > 1)
            return (EventoAConferir, "A viagem tem outros pedidos e a corrida segue ativa na Lalamove. Confira no painel da Lalamove.");
        ResultadoCancelamento r;
        try { r = await cancelar.CancelarSobTravaAsync(empresaId, viagemId, corridaId, exigirEstadoLido: false, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Corrida {Corrida}: o cancelamento junto com o pedido não terminou.", corridaId);
            return (EventoAConferir, "Pedido cancelado, mas a corrida pode seguir cobrando. Confira no painel da Lalamove.");
        }
        switch (r.Desfecho)
        {
            case DesfechoCancelamento.JaEncerrada:
                return r.Corrida.Status == StatusCorrida.Entregue
                    ? (EventoAConferir, "Pedido cancelado, mas a corrida já tinha entregado e foi cobrada.")
                    : null;
            case DesfechoCancelamento.Cancelada:
                return (EventoCancelada, "Pedido cancelado: a corrida da Lalamove foi cancelada junto.");
            case DesfechoCancelamento.CanceladaSemReconsulta:
                logger.LogWarning(r.Erro, "Corrida {Corrida} cancelada no provedor, mas a reconsulta falhou.", corridaId);
                return (EventoAConferir, "Pedido cancelado e a corrida foi cancelada na Lalamove, mas o estado dela não foi atualizado aqui. Confira a corrida na viagem.");
            default:
                logger.LogWarning(r.Erro, "Corrida {Corrida} não cancelada no provedor junto com o pedido.", corridaId);
                var motivo = r.Erro is UseCaseValidationException ? r.Erro.Message
                    : r.Desfecho == DesfechoCancelamento.SemComoCancelar ? cancelar.MotivoSemComoCancelar(r.Corrida)
                    : "A Lalamove não respondeu ao cancelamento.";
                return (EventoAConferir, $"Pedido cancelado, mas a corrida pode seguir cobrando. {motivo} Cancele no painel da Lalamove.");
        }
    }
}
