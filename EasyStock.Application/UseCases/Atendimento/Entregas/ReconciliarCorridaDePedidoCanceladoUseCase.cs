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
/// cancelar. A operação recebe até dois avisos por corrida: o cancelamento está falhando, com o motivo, e o sistema segue
/// tentando; e o final, quando não há mais como cancelar por aqui ou a corrida entregou. O texto não leva dado do cliente
/// (tela de bloqueio).
/// </summary>
public sealed class ReconciliarCorridaDePedidoCanceladoUseCase(
    IViagemRepository viagens, ICorridaExternaRepository corridas, IPedidoRepository pedidos, CancelarCorridaUseCase cancelar,
    IUnitOfWork unitOfWork, INotificadorService notificador, IEventoNotificacaoRepository eventos,
    IOptions<PrazosOptions> prazos, TimeProvider relogio, ILogger<ReconciliarCorridaDePedidoCanceladoUseCase> logger)
{
    private const string SegueAtiva = "a corrida segue ativa";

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
            case DesfechoCancelamento.Cancelada or DesfechoCancelamento.CanceladaSemReconsulta:
            case DesfechoCancelamento.JaEncerrada when r.Corrida.Status == StatusCorrida.Cancelada: // a resposta da tentativa anterior se perdeu
                foreach (var pedidoId in ids)
                {
                    if (await pedidos.ExisteEventoAsync(empresaId, pedidoId, CancelarCorridaDoPedidoUseCase.EventoCancelada, ct)) continue;
                    await pedidos.AddEventoAsync(new Domain.Entities.PedidoEvento
                    {
                        Id = Guid.NewGuid(), PedidoId = pedidoId, Tipo = CancelarCorridaDoPedidoUseCase.EventoCancelada,
                        Detalhes = "Pedido cancelado: a corrida da Lalamove foi cancelada junto.", Origem = "corrida",
                        OcorridoEm = relogio.GetUtcNow().UtcDateTime,
                    });
                }
                await unitOfWork.CommitAsync();
                break;
            case DesfechoCancelamento.JaEncerrada when r.Corrida.Status == StatusCorrida.Entregue:
                await AvisarAsync(empresaId, corridaId, ids, "a corrida já tinha entregado e foi cobrada", null, "fim", ct);
                break;
            case DesfechoCancelamento.SemComoCancelar:
            case DesfechoCancelamento.EstadoNaoLido when !r.Corrida.PodeCancelar(relogio.GetUtcNow().UtcDateTime):
                await AvisarAsync(empresaId, corridaId, ids, SegueAtiva,
                    $"{Motivo(r) ?? "A Lalamove não cancela mais por aqui."} Fale com o motorista ou com o suporte da Lalamove.", "fim", ct);
                break;
            case DesfechoCancelamento.FalhaNoCancelamento or DesfechoCancelamento.EstadoNaoLido:
                await AvisarAsync(empresaId, corridaId, ids, SegueAtiva,
                    $"{Motivo(r) ?? "A Lalamove não confirmou o cancelamento."} O sistema também tenta a cada 2 minutos.", null, ct);
                break;
        }
    }

    /// <summary>A frase da Lalamove para o operador; erro técnico não vai para o aviso.</summary>
    private static string? Motivo(ResultadoCancelamento r) => (r.Erro as UseCaseValidationException)?.Message;

    private async Task AvisarAsync(
        Guid empresaId, Guid corridaId, IEnumerable<Guid> pedidoIds, string situacao, string? oQueFazer, string? sufixo, CancellationToken ct)
    {
        var texto = $"Pedido {string.Join(", ", pedidoIds.Select(CodigoCurto.De))} cancelado, mas {situacao}. {oQueFazer}".TrimEnd();
        if (await AlertaOperacaoEvento.EnfileirarAsync(notificador, eventos, prazos.Value,
                CodigosAviso.CorridaDePedidoCancelado, empresaId, corridaId,
                titulo: "Corrida de pedido cancelado",
                resumoCurto: $"Pedido cancelado, mas {situacao}",
                texto, ct, sufixo))
            await unitOfWork.CommitAsync();
    }
}
