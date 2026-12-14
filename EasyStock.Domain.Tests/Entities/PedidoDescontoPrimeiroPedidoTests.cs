using EasyStock.Domain.Entities;
using EasyStock.Domain.Exceptions;
using FluentAssertions;

namespace EasyStock.Domain.Tests.Entities;

/// <summary>
/// #3545: desconto de primeiro pedido. A base é o subtotal dos pratos (sem frete), a subtração mora numa fórmula só dentro
/// de <see cref="Pedido"/> e tem teto na soma das linhas que não são frete.
/// </summary>
public class PedidoDescontoPrimeiroPedidoTests
{
    private const string Chave = "chave-hash-do-telefone";

    private static PedidoItem Prato(decimal subtotal) => new()
    {
        Id = Guid.NewGuid(), Nome = "Prato", Quantidade = 1, PrecoUnitario = subtotal, Subtotal = subtotal,
        CardapioItemId = Guid.NewGuid(),
    };

    private static PedidoItem Frete(decimal subtotal) => new()
    {
        Id = Guid.NewGuid(), Nome = "Entrega — Centro", Quantidade = 1, PrecoUnitario = subtotal, Subtotal = subtotal,
    };

    private static Pedido Com(params PedidoItem[] linhas)
    {
        var pedido = Pedido.Criar(Guid.NewGuid());
        foreach (var l in linhas) pedido.Itens.Add(l);
        return pedido;
    }

    [Fact]
    public void Pedido_novo_nasce_sem_desconto()
    {
        var pedido = Pedido.Criar(Guid.NewGuid());

        pedido.Desconto.Should().Be(0m);
        pedido.DescontoPrimeiroPedidoChave.Should().BeNull();
    }

    [Fact]
    public void DescontoDe_calcula_base_vezes_percentual()
    {
        Pedido.DescontoDe(125m, 10m).Should().Be(12.50m);
    }

    [Fact]
    public void DescontoDe_arredonda_meio_centavo_para_cima()
    {
        Pedido.DescontoDe(33.35m, 10m).Should().Be(3.34m);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(101)]
    public void DescontoDe_recusa_percentual_fora_de_zero_a_cem(int percentual)
    {
        var act = () => Pedido.DescontoDe(100m, percentual);

        act.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Fact]
    public void DescontoDe_recusa_subtotal_negativo()
    {
        var act = () => Pedido.DescontoDe(-1m, 10m);

        act.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Fact]
    public void DescontoDe_aceita_cem_por_cento()
    {
        Pedido.DescontoDe(50m, 100m).Should().Be(50m);
    }

    [Fact]
    public void Aplicar_grava_desconto_e_chave()
    {
        var pedido = Pedido.Criar(Guid.NewGuid());

        pedido.AplicarDescontoPrimeiroPedido(125m, 10m, Chave);

        pedido.Desconto.Should().Be(12.50m);
        pedido.DescontoPrimeiroPedidoChave.Should().Be(Chave);
    }

    [Fact]
    public void Aplicar_duas_vezes_lanca()
    {
        var pedido = Pedido.Criar(Guid.NewGuid());
        pedido.AplicarDescontoPrimeiroPedido(125m, 10m, Chave);

        var act = () => pedido.AplicarDescontoPrimeiroPedido(125m, 10m, Chave);

        act.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Aplicar_exige_chave(string? chave)
    {
        var pedido = Pedido.Criar(Guid.NewGuid());

        var act = () => pedido.AplicarDescontoPrimeiroPedido(125m, 10m, chave!);

        act.Should().Throw<RegraDeDominioVioladaException>();
        pedido.Desconto.Should().Be(0m);
    }

    [Fact]
    public void Recalcular_com_desconto_tira_so_dos_pratos_e_mantem_o_desconto()
    {
        var pedido = Com(Prato(45m), Prato(42m), Prato(38m));
        pedido.AplicarDescontoPrimeiroPedido(125m, 10m, Chave);

        pedido.RecalcularTotal();

        pedido.Total.Valor.Should().Be(112.50m);
        pedido.Desconto.Should().Be(12.50m);
    }

    [Fact]
    public void Recalcular_com_frete_deixa_o_frete_fora_da_base()
    {
        var pedido = Com(Prato(45m), Prato(42m), Prato(38m), Frete(10m));
        pedido.AplicarDescontoPrimeiroPedido(125m, 10m, Chave);

        pedido.RecalcularTotal();

        pedido.Total.Valor.Should().Be(122.50m);
        pedido.Desconto.Should().Be(12.50m);
    }

    [Fact]
    public void Recalcular_com_pratos_removidos_limita_o_desconto_aos_pratos_e_nunca_baixa_do_frete()
    {
        var prato = Prato(10m);
        var pedido = Com(Prato(45m), Prato(42m), Prato(38m), Frete(10m));
        pedido.AplicarDescontoPrimeiroPedido(125m, 10m, Chave);
        pedido.Itens.Clear();
        pedido.Itens.Add(prato);
        pedido.Itens.Add(Frete(10m));

        pedido.RecalcularTotal();

        pedido.Total.Valor.Should().Be(10m, "o desconto de 12,50 é limitado aos 10,00 de prato; o frete fica");
    }

    [Fact]
    public void TotalComPratos_subtrai_o_desconto()
    {
        var pedido = Com(Prato(125m), Frete(10m));
        pedido.AplicarDescontoPrimeiroPedido(125m, 10m, Chave);

        pedido.TotalComPratos(80m).Should().Be(77.50m);
    }

    [Fact]
    public void TotalComPratos_limita_o_desconto_ao_valor_novo_dos_pratos()
    {
        var pedido = Com(Prato(125m), Frete(10m));
        pedido.AplicarDescontoPrimeiroPedido(125m, 10m, Chave);

        pedido.TotalComPratos(5m).Should().Be(10m, "5,00 de prato menos 5,00 de desconto, mais 10,00 de frete");
    }

    [Fact]
    public void TotalComPratos_conta_a_linha_avulsa_da_casa_na_base_do_teto()
    {
        var avulsa = new PedidoItem { Id = Guid.NewGuid(), Nome = "Taxa extra", Quantidade = 1, PrecoUnitario = 4m, Subtotal = 4m };
        var pedido = Com(Prato(125m), avulsa, Frete(10m));
        pedido.AplicarDescontoPrimeiroPedido(125m, 10m, Chave);

        pedido.TotalComPratos(5m).Should().Be(10m, "o teto é 5 de prato mais 4 da avulsa = 9,00; 5 + 4 + 10 de frete - 9 = 10");
    }

    [Fact]
    public void TotalLiquidoDe_aceita_subtotais_soltos_com_teto_fora_do_frete()
    {
        Pedido.TotalLiquidoDe(125m, 10m, 12.50m).Valor.Should().Be(122.50m);
        Pedido.TotalLiquidoDe(10m, 10m, 12.50m).Valor.Should().Be(10m);
    }

    [Fact]
    public void Remover_item_mantem_o_desconto_em_reais_e_nunca_cobra_mais_do_que_o_cliente_viu()
    {
        // #3759 dinheiro-5, decisao conservadora: o desconto e o valor em reais que o cliente viu e aceitou. Recalcular o
        // percentual depois da remocao cobraria mais do que ele viu. O teto no subtotal impede total negativo.
        var tirado = Prato(60m);
        var pedido = Com(Prato(40m), tirado, Frete(8m));
        pedido.AplicarDescontoPrimeiroPedido(100m, 10m, Chave);
        pedido.RecalcularTotal();
        pedido.Total.Valor.Should().Be(98m);

        pedido.Itens.Remove(tirado);
        pedido.RecalcularTotal();

        pedido.Desconto.Should().Be(10m);
        pedido.Total.Valor.Should().Be(38m, "40 de prato + 8 de frete - 10 de desconto");
    }

    [Fact]
    public void Sem_desconto_todos_os_totais_continuam_os_de_antes()
    {
        var pedido = Com(Prato(45m), Frete(8m));

        pedido.RecalcularTotal();

        pedido.Total.Valor.Should().Be(53m);
        pedido.TotalComPratos(60m).Should().Be(68m);
        Pedido.TotalDe(new[] { 45m, 8m }).Valor.Should().Be(53m);
        Pedido.TotalLiquidoDe(45m, 8m, 0m).Valor.Should().Be(53m);
    }
}
