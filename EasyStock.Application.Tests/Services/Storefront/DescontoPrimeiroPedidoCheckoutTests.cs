using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.Services.Storefront;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.Tests.Services.Storefront;

/// <summary>#3545: o desconto de primeiro pedido no núcleo do checkout (a prévia e o pedido usam a mesma regra).</summary>
public class DescontoPrimeiroPedidoCheckoutTests
{
    private const string Chave = "hash-do-numero";

    /// <summary>Pratos a R$ 25,00 e quantidade 5: R$ 125,00; loja a 10% sem data limite; frete de R$ 5,00.</summary>
    private static CheckoutCoreServiceTests.Cenario Loja(decimal? percentual = 10m, DateOnly? ate = null)
    {
        var c = new CheckoutCoreServiceTests.Cenario();
        c.CardapioItem.Produto!.PrecoReferencia = Dinheiro.FromDecimal(25m);
        if (percentual is not null) c.Storefront.DefinirDescontoPrimeiroPedido(percentual, ate);
        return c;
    }

    private static CheckoutCoreInput Pedido(CheckoutCoreServiceTests.Cenario c, string? chave = Chave, decimal? visto = null) => new(
        ClienteId: Guid.NewGuid(),
        Itens: new List<ItemPedidoCheckout> { new(c.CardapioItemId, 5) },
        JanelaId: c.JanelaId, DataEntrega: c.DataEntrega, Cep: "01310-100", Origem: "storefront", Slug: "casa-da-baba",
        DescontoPrimeiroPedidoChave: chave, DescontoVisto: visto);

    [Fact]
    public async Task LojaA10Porcento_PratosDe125_DaDesconto12e50_SemDescontarOFrete()
    {
        var c = Loja();

        var reservado = await c.Servico().CriarPedidoComReservaAsync(Pedido(c));

        reservado.Pedido.Desconto.Should().Be(12.50m);
        reservado.Pedido.DescontoPrimeiroPedidoChave.Should().Be(Chave);
        reservado.ItemFrete.Subtotal.Should().Be(5m);
        reservado.Total.Should().Be(117.50m); // 125 - 12,50 + frete 5
        reservado.Pedido.Total.Valor.Should().Be(117.50m);
        PlanoPagamentoEncomenda.Sinal(112.50m).Should().Be(56.25m);
    }

    [Fact]
    public async Task NumeroQueJaUsou_Recusa_ENadaECriado()
    {
        var c = Loja();
        c.PedidoRepo.ExisteDescontoPrimeiroPedidoAsync(c.Storefront.EmpresaId, Chave, Arg.Any<CancellationToken>()).Returns(true);

        var act = () => c.Servico().CriarPedidoComReservaAsync(Pedido(c));

        await act.Should().ThrowAsync<DescontoPrimeiroPedidoIndisponivelException>();
        await c.PedidoRepo.DidNotReceive().AddAsync(Arg.Any<Pedido>(), Arg.Any<CancellationToken>());
        await c.VagaRepo.DidNotReceiveWithAnyArgs().OcuparAsync(default, default, default, default);
    }

    [Fact]
    public async Task SemPedirDesconto_SaiSemDesconto_MesmoComALojaA10Porcento()
    {
        var c = Loja();

        var reservado = await c.Servico().CriarPedidoComReservaAsync(Pedido(c, chave: null));

        reservado.Pedido.Desconto.Should().Be(0m);
        reservado.Pedido.DescontoPrimeiroPedidoChave.Should().BeNull();
        reservado.Total.Should().Be(130m);
    }

    [Fact]
    public async Task LojaSemPercentual_RecusaQuandoPedido()
    {
        var c = Loja(percentual: null);

        var act = () => c.Servico().CriarPedidoComReservaAsync(Pedido(c));

        await act.Should().ThrowAsync<DescontoPrimeiroPedidoIndisponivelException>();
        await c.PedidoRepo.DidNotReceive().AddAsync(Arg.Any<Pedido>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PromocaoVencida_RecusaQuandoPedido()
    {
        var c = Loja(ate: new DateOnly(2026, 5, 31)); // hoje no cenário é 01/06/2026

        var act = () => c.Servico().CriarPedidoComReservaAsync(Pedido(c));

        await act.Should().ThrowAsync<DescontoPrimeiroPedidoIndisponivelException>();
        await c.PedidoRepo.DidNotReceive().AddAsync(Arg.Any<Pedido>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DescontoVistoDivergente_Recusa_ENadaECriado()
    {
        var c = Loja();

        var act = () => c.Servico().CriarPedidoComReservaAsync(Pedido(c, visto: 10m));

        var erro = (await act.Should().ThrowAsync<DescontoPrimeiroPedidoIndisponivelException>()).Which;
        erro.DescontoAtual.Should().Be(12.50m);
        await c.PedidoRepo.DidNotReceive().AddAsync(Arg.Any<Pedido>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DescontoVistoIgual_Aplica()
    {
        var c = Loja();

        var reservado = await c.Servico().CriarPedidoComReservaAsync(Pedido(c, visto: 12.50m));

        reservado.Pedido.Desconto.Should().Be(12.50m);
    }
}
