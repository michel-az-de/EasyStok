using EasyStock.Domain.Entities;
using EasyStock.Domain.Sales;
using FluentAssertions;

namespace EasyStock.Domain.Tests.Sales;

/// <summary>#3861: pedido de canal ainda não aceito (pré-operacional) não é compra, como rascunho e reserva sem pagamento.</summary>
public class RegraDeCompraTests
{
    [Theory]
    [InlineData(StatusPedidoMapper.Aguardando, true)]
    [InlineData(StatusPedidoMapper.Entregue, true)]
    [InlineData(StatusPedidoMapper.Cancelado, false)]
    [InlineData(StatusPedidoMapper.Rascunho, false)]
    [InlineData(StatusPedidoMapper.AguardandoPagamento, false)]
    [InlineData(StatusPedidoMapper.AguardandoAceiteCanal, false)]
    public void CompraExcluiCanceladoRascunhoEPreOperacional(string status, bool compra)
    {
        RegraDeCompra.EhCompra(status).Should().Be(compra);
        RegraDeCompra.Pedido.Compile()(new Pedido { Status = status }).Should().Be(compra, "a expressão do banco segue a mesma regra");
    }
}
