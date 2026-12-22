using System.Linq.Expressions;

namespace EasyStock.Domain.Sales;

/// <summary>
/// #3538: quem já é cliente. Gerar o pedido basta, mesmo aguardando pagamento; cancelado e rascunho não contam.
/// #3962: pedido de canal ainda não aceito também não: a loja não o aceitou, o lead segue lead.
/// Vale para o selo e para o filtro lead ou cliente. Contagem, gasto e estágio continuam na <see cref="RegraDeCompra"/>.
/// </summary>
public static class RegraDeCliente
{
    public static readonly Expression<Func<Pedido, bool>> Pedido = p =>
        p.Status != StatusPedidoMapper.Cancelado
        && p.Status != StatusPedidoMapper.Rascunho
        && p.Status != StatusPedidoMapper.AguardandoAceiteCanal;
}
