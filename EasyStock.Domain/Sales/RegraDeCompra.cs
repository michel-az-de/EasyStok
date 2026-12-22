using System.Linq.Expressions;

namespace EasyStock.Domain.Sales;

/// <summary>
/// O que conta como compra do cliente (#2777): cancelado, rascunho, reserva ainda sem pagamento e pedido de canal ainda não aceito não são.
/// Uma regra só para o dossiê (Ficha), a contagem, o gasto e a ordenação de Cadastros.
/// Quem é lead ou cliente é a <see cref="RegraDeCliente"/> (#3538).
/// </summary>
public static class RegraDeCompra
{
    public static bool EhCompra(string? status) =>
        status is not (StatusPedidoMapper.Cancelado or StatusPedidoMapper.Rascunho or StatusPedidoMapper.AguardandoPagamento or StatusPedidoMapper.AguardandoAceiteCanal);

    /// <summary>A mesma regra traduzível para SQL pelo EF.</summary>
    public static readonly Expression<Func<Pedido, bool>> Pedido = p =>
        p.Status != StatusPedidoMapper.Cancelado
        && p.Status != StatusPedidoMapper.Rascunho
        && p.Status != StatusPedidoMapper.AguardandoPagamento
        && p.Status != StatusPedidoMapper.AguardandoAceiteCanal;
}
