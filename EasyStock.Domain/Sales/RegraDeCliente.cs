using System.Linq.Expressions;

namespace EasyStock.Domain.Sales;

/// <summary>
/// #3538: quem já é cliente. Gerar o pedido basta, mesmo aguardando pagamento; cancelado e rascunho não contam.
/// Vale para o selo e para o filtro lead ou cliente. Contagem, gasto e estágio continuam na <see cref="RegraDeCompra"/>.
/// </summary>
public static class RegraDeCliente
{
    public static readonly Expression<Func<Pedido, bool>> Pedido = p =>
        p.Status != StatusPedidoMapper.Cancelado
        && p.Status != StatusPedidoMapper.Rascunho;
}
