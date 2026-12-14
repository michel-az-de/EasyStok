using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Notifications;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;
using Microsoft.Extensions.Options;

namespace EasyStock.Application.UseCases.Atendimento.Entregas;

/// <summary>
/// #3789: o cancelamento do pedido cancela a corrida depois do commit e, se a Lalamove falha, ninguém tentava de novo: a
/// corrida seguia ativa e cobrada. O <c>CorridasLalamoveJob</c> chama aqui logo depois de sincronizar cada corrida: se ela
/// segue ativa e TODOS os pedidos da viagem estão cancelados, tenta cancelar pela mesma trava do botão e do pedido. Estado
/// não lido não autoriza cancelar. Sem como cancelar (janela passada, já coletou) ou com o cancelamento falhando, avisa a
/// operação uma única vez por corrida; o texto não leva dado do cliente (aparece na tela de bloqueio).
/// </summary>
public sealed class ReconciliarCorridaDePedidoCanceladoUseCase(
    IViagemRepository viagens, ICorridaExternaRepository corridas, IPedidoRepository pedidos, CancelarCorridaUseCase cancelar,
    IUnitOfWork unitOfWork, INotificadorService notificador, IEventoNotificacaoRepository eventos,
    IOptions<PrazosOptions> prazos, TimeProvider relogio)
{
    public async Task ExecuteAsync(Guid empresaId, Guid corridaId, CancellationToken ct = default)
    {
        var corrida = await corridas.ObterAsync(empresaId, corridaId, ct);
        if (corrida is not { Ativa: true, Origem: OrigemCorridaExterna.Api }) return;

        var viagem = await viagens.ObterAsync(empresaId, corrida.ViagemId, ct);
        var ids = viagem?.Paradas.Select(p => p.PedidoId).ToList() ?? [];
        if (ids.Count == 0) return;
        var daViagem = await pedidos.ListarPorIdsAsync(empresaId, ids, ct);
        if (daViagem.Count != ids.Count || daViagem.Any(p => p.StatusEnum != StatusPedido.Cancelado)) return;

        var r = await cancelar.CancelarSobTravaAsync(empresaId, corrida.ViagemId, corridaId, exigirEstadoLido: true, ct);
        switch (r.Desfecho)
        {
            case DesfechoCancelamento.Cancelada:
                foreach (var pedidoId in ids)
                    await pedidos.AddEventoAsync(new Domain.Entities.PedidoEvento
                    {
                        Id = Guid.NewGuid(), PedidoId = pedidoId, Tipo = CancelarCorridaDoPedidoUseCase.EventoCancelada,
                        Detalhes = "Pedido cancelado: a corrida da Lalamove foi cancelada junto.", Origem = "corrida",
                        OcorridoEm = relogio.GetUtcNow().UtcDateTime,
                    });
                await unitOfWork.CommitAsync();
                break;
            case DesfechoCancelamento.SemComoCancelar:
            case DesfechoCancelamento.FalhaNoCancelamento:
                await AvisarAsync(empresaId, corridaId, comJanela: r.Desfecho == DesfechoCancelamento.FalhaNoCancelamento, ct);
                break;
            // JaEncerrada, EstadoNaoLido e CanceladaSemReconsulta: a próxima rodada reconsulta e decide.
        }
    }

    private async Task AvisarAsync(Guid empresaId, Guid corridaId, bool comJanela, CancellationToken ct)
    {
        var texto = "O pedido foi cancelado e a corrida segue ativa na Lalamove. " + (comJanela
            ? "O sistema tenta cancelar de novo a cada 2 minutos."
            : "A Lalamove não cancela mais por aqui: fale com o motorista ou com o suporte da Lalamove.");
        if (await AlertaOperacaoEvento.EnfileirarAsync(notificador, eventos, prazos.Value,
                CodigosAviso.CorridaDePedidoCancelado, empresaId, corridaId,
                titulo: "Corrida de pedido cancelado",
                resumoCurto: "Pedido cancelado, corrida ainda ativa na Lalamove",
                texto, ct))
            await unitOfWork.CommitAsync();
    }
}
