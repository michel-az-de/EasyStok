namespace EasyStock.Application.Tests.UseCases.Atendimento.Comanda;

/// <summary>
/// #3545: a alteração da comanda (<c>ConfirmarAlteracaoComandaUseCase</c>) calcula o novo total por <c>TotalComPratos</c> e regrava as linhas
/// com <c>RecalcularTotal</c>. Os dois usam o desconto fixo do pedido; o frete fica fora da base. O use case inteiro não é montado aqui.
/// </summary>
public class AlteracaoDePedidoComDescontoTests
{
    private static PedidoItem Linha(string nome, decimal qtd, decimal preco) => new()
    {
        Id = Guid.NewGuid(), Nome = nome, CardapioItemId = nome.StartsWith(PedidoItem.PrefixoDoFrete) ? null : Guid.NewGuid(), Quantidade = qtd, PrecoUnitario = preco, Subtotal = qtd * preco,
    };

    private static Pedido ComDesconto()
    {
        var pedido = new Pedido { Id = Guid.NewGuid() };
        pedido.Itens.Add(Linha("Brigadeiro", 5, 25m));
        pedido.Itens.Add(Linha(PedidoItem.PrefixoDoFrete + "SP", 1, 5m));
        pedido.AplicarDescontoPrimeiroPedido(125m, 10m, "hash-do-numero");
        pedido.RecalcularTotal();
        return pedido;
    }

    [Fact]
    public void NovoTotalComMaisPratos_MantemODescontoDoPedido()
    {
        var pedido = ComDesconto();

        pedido.TotalComPratos(150m).Should().Be(142.50m); // 150 - 12,50 + frete 5

        pedido.Desconto.Should().Be(12.50m);
    }

    [Fact]
    public void RecalcularDepoisDeTrocarAsLinhas_MantemODescontoEOFreteForaDaBase()
    {
        var pedido = ComDesconto();
        pedido.Total.Valor.Should().Be(117.50m);
        pedido.Itens.Remove(pedido.Itens.Single(i => !i.EhLinhaDeFrete));
        pedido.Itens.Add(Linha("Brigadeiro", 6, 25m));

        pedido.RecalcularTotal();

        pedido.Desconto.Should().Be(12.50m);
        pedido.Total.Valor.Should().Be(142.50m);
    }
}
