using EasyStock.Domain.Entities;
using EasyStock.Domain.Exceptions;
using EasyStock.Domain.Sales;
using FluentAssertions;

namespace EasyStock.Domain.Tests.Entities;

/// <summary>F1.4 (#3860): o item de canal sem produto vale como produto, a modalidade nova e o desconto do canal.</summary>
public class PedidoDeCanalTests
{
    private static PedidoItem Solto(bool ehDeCanal = false) => new()
    {
        Id = Guid.NewGuid(), Nome = "Pastel do iFood", Quantidade = 1, PrecoUnitario = 10m, Subtotal = 10m, EhDeCanal = ehDeCanal,
    };

    [Fact]
    public void Item_de_canal_sem_produto_nem_cardapio_e_produto()
    {
        var item = Solto(ehDeCanal: true);

        item.EhProduto.Should().BeTrue();
        item.EhLinhaDeFrete.Should().BeFalse();
    }

    [Fact]
    public void Item_avulso_comum_continua_fora_dos_produtos()
    {
        var item = Solto();

        item.EhDeCanal.Should().BeFalse();
        item.EhProduto.Should().BeFalse();
    }

    [Fact]
    public void Modalidade_consumo_no_local_tem_valor_proprio_e_estavel()
    {
        ((int)ModalidadeDoPedido.Entrega).Should().Be(0);
        ((int)ModalidadeDoPedido.Retirada).Should().Be(1);
        ((int)ModalidadeDoPedido.ConsumoNoLocal).Should().Be(2);
    }

    [Fact]
    public void Desconto_do_canal_nao_passa_do_subtotal()
    {
        var pedido = Pedido.Criar(Guid.NewGuid());

        pedido.AplicarDescontoDoCanal(subtotalDosPratos: 40m, valor: 55m);

        pedido.Desconto.Should().Be(40m);
    }

    [Fact]
    public void Desconto_do_canal_devolve_o_quanto_foi_cortado()
    {
        var acima = Pedido.Criar(Guid.NewGuid());
        var dentro = Pedido.Criar(Guid.NewGuid());

        acima.AplicarDescontoDoCanal(40m, 55m).Should().Be(15m);
        dentro.AplicarDescontoDoCanal(40m, 12.34m).Should().Be(0m);
    }

    [Fact]
    public void Desconto_do_canal_dentro_do_subtotal_vale_inteiro()
    {
        var pedido = Pedido.Criar(Guid.NewGuid());

        pedido.AplicarDescontoDoCanal(40m, 12.34m);

        pedido.Desconto.Should().Be(12.34m);
    }

    [Fact]
    public void Desconto_do_canal_negativo_e_recusado()
    {
        var pedido = Pedido.Criar(Guid.NewGuid());

        var act = () => pedido.AplicarDescontoDoCanal(40m, -1m);

        act.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Fact]
    public void Desconto_do_canal_nao_soma_ao_de_primeiro_pedido()
    {
        var pedido = Pedido.Criar(Guid.NewGuid());
        pedido.AplicarDescontoPrimeiroPedido(40m, 10m, "chave");

        var act = () => pedido.AplicarDescontoDoCanal(40m, 5m);

        act.Should().Throw<RegraDeDominioVioladaException>();
        pedido.Desconto.Should().Be(4m);
    }
}
