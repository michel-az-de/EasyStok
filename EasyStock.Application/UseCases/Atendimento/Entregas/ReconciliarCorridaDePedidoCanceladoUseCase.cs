using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Notifications;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;
using EasyStock.Domain.ValueObjects;
using Microsoft.Extensions.Options;

namespace EasyStock.Application.UseCases.Atendimento.Entregas;

/// <summary>
/// #3789: o cancelamento do pedido cancela a corrida depois do commit e, se a Lalamove falha, ninguém tentava de novo: a
/// corrida seguia ativa e cobrada. O <c>CorridasLalamoveJob</c> chama aqui a cada rodada: se ela segue ativa e TODOS os
/// pedidos da viagem estão cancelados, tenta cancelar pela mesma trava do botão e do pedido. Estado não lido não autoriza
/// cancelar. A operação recebe até dois avisos por corrida: o cancelamento está falhando e o sistema segue tentando; e não há
/// mais como cancelar por aqui (janela passada, já coletou, recusa). O texto não leva dado do cliente (tela de bloqueio).
/// </summary>
public sealed class ReconciliarCorridaDePedidoCanceladoUseCase(
    IViagemRepository viagens, ICorridaExternaRepository corridas, IPedidoRepository pedidos, CancelarCorridaUseCase cancelar,
    IUnitOfWork unitOfWork, INotificadorService notificador, IEventoNotificacaoRepository eventos,
    IOptions<PrazosOptions> prazos, TimeProvider relogio, ILogger<ReconciliarCorridaDePedidoCanceladoUseCase> logger)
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
        if (r.Desfecho is not (DesfechoCancelamento.Cancelada or DesfechoCancelamento.JaEncerrada))
            logger.LogWarning(r.Erro, "Corrida {Corrida} de pedido cancelado não foi encerrada: {Desfecho}.", corridaId, r.Desfecho);
        switch (r.Desfecho)
        {
            case DesfechoCancelamento.Cancelada:
            case DesfechoCancelamento.JaEncerrada when r.Corrida.Status == StatusCorrida.Cancelada: // a resposta da tentativa anterior se perdeu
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
                await AvisarAsync(empresaId, corridaId, ids,
                    $"{r.Erro?.Message ?? "A Lalamove não cancela mais por aqui."} Fale com o motorista ou com o suporte da Lalamove.", "fim", ct);
                break;
            case DesfechoCancelamento.FalhaNoCancelamento:
            case DesfechoCancelamento.EstadoNaoLido:
                await AvisarAsync(empresaId, corridaId, ids, "A Lalamove ainda não confirmou o cancelamento; o sistema tenta de novo a cada 2 minutos.", null, ct);
                break;
            // CanceladaSemReconsulta: a próxima rodada lê o estado e fecha a trilha.
        }
    }

    private async Task AvisarAsync(Guid empresaId, Guid corridaId, IEnumerable<Guid> pedidoIds, string oQueFazer, string? sufixo, CancellationToken ct)
    {
        var texto = $"Pedido {string.Join(", ", pedidoIds.Select(CodigoCurto.De))} cancelado, e a corrida segue ativa na Lalamove. {oQueFazer}";
        if (await AlertaOperacaoEvento.EnfileirarAsync(notificador, eventos, prazos.Value,
                CodigosAviso.CorridaDePedidoCancelado, empresaId, corridaId,
                titulo: "Corrida de pedido cancelado",
                resumoCurto: "Pedido cancelado, corrida ainda ativa na Lalamove",
                texto, ct, sufixo))
            await unitOfWork.CommitAsync();
    }
}
