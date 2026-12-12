using EasyStock.Application.UseCases.CriarPedido;
using EasyStock.Domain.Entities.Atendimento;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// #3744: o pedido em andamento da conversa. É o vínculo da conversa (<see cref="Conversa.PedidoEmAndamentoId"/>), com o
/// mesmo cliente; sem vínculo, o último pedido do cliente quando ele está aberto e foi lançado pela equipe (origem diferente
/// da do canal do agente, como o pedido feito pelo aplicativo). Pedido cancelado ou entregue não conta.
/// </summary>
public static class PedidoEmAndamentoDaConversa
{
    public static async Task<Pedido?> ResolverAsync(IPedidoRepository pedidos, Guid empresaId, Conversa conversa)
    {
        if (conversa.PedidoEmAndamentoId is { } vinculado
            && await pedidos.GetByIdAsync(empresaId, vinculado) is { } vinculo
            && vinculo.EmpresaId == empresaId && !vinculo.EstaFinalizado && DoMesmoCliente(vinculo, conversa))
            return vinculo;

        if (conversa.ConferenciaDeVisitanteDoSite || conversa.ClienteId is not { } clienteId)
            return null;
        var ultimo = (await pedidos.ListByClienteAsync(empresaId, clienteId, max: 1)).FirstOrDefault();
        return ultimo is { EstaFinalizado: false } && CriadoPelaEquipe(ultimo, conversa) ? ultimo : null;
    }

    /// <summary>Pedido lançado fora do agente desta conversa (pelo aplicativo, console ou site): o agente não cobra o que não cotou.</summary>
    public static bool CriadoPelaEquipe(Pedido pedido, Conversa conversa) =>
        pedido.Origem != OrigemPedido.DoCanal(conversa.Canal);

    private static bool DoMesmoCliente(Pedido pedido, Conversa conversa) =>
        conversa.ConferenciaDeVisitanteDoSite ? pedido.ClienteId is null : pedido.ClienteId == conversa.ClienteId;
}
