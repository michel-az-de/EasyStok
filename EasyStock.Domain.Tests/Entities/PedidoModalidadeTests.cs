using EasyStock.Domain.Entities;
using EasyStock.Domain.Sales;
using FluentAssertions;

namespace EasyStock.Domain.Tests.Entities;

/// <summary>#3466 (S88, E2-01 da #2944): o pedido sabe se é entrega ou retirada.</summary>
public class PedidoModalidadeTests
{
    [Fact]
    public void PedidoDeRetirada_GuardaAModalidadeRetirada()
    {
        var pedido = Pedido.Criar(Guid.NewGuid());
        pedido.Modalidade = ModalidadeDoPedido.Retirada;

        pedido.Modalidade.Should().Be(ModalidadeDoPedido.Retirada);
    }

    [Fact]
    public void PedidoNovo_NasceEntrega()
    {
        Pedido.Criar(Guid.NewGuid()).Modalidade.Should().Be(ModalidadeDoPedido.Entrega);
    }

    [Fact]
    public void Valores_SaoOsDaE2()
    {
        ((int)ModalidadeDoPedido.Entrega).Should().Be(0);
        ((int)ModalidadeDoPedido.Retirada).Should().Be(1);
    }
}
