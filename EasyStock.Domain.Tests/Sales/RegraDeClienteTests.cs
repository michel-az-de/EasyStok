using EasyStock.Domain.Entities;
using EasyStock.Domain.Sales;
using FluentAssertions;

namespace EasyStock.Domain.Tests.Sales;

/// <summary>#3962: gerar o pedido faz o cliente (#3538), mas pedido de canal ainda não aceito não: o lead segue lead.</summary>
public class RegraDeClienteTests
{
    [Theory]
    [InlineData(StatusPedidoMapper.Aguardando, true)]
    [InlineData(StatusPedidoMapper.Entregue, true)]
    [InlineData(StatusPedidoMapper.AguardandoPagamento, true)]
    [InlineData(StatusPedidoMapper.Cancelado, false)]
    [InlineData(StatusPedidoMapper.Rascunho, false)]
    [InlineData(StatusPedidoMapper.AguardandoAceiteCanal, false)]
    public void SoPedidoGeradoEAceitoFazOCliente(string status, bool fazCliente) =>
        RegraDeCliente.Pedido.Compile()(new Pedido { Status = status }).Should().Be(fazCliente);
}
