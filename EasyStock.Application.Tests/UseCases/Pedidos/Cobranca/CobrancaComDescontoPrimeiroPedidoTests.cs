using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.UseCases.Pedidos.Cobranca;

namespace EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;

/// <summary>#3545: o link do Mercado Pago cobra o valor com desconto; as linhas dos pratos somariam mais que o cobrado.</summary>
public class CobrancaComDescontoPrimeiroPedidoTests
{
    /// <summary>Pedido do fixture (2 x R$ 10 + frete R$ 5) com 10% sobre os pratos: desconto R$ 2,00, total R$ 23,00.</summary>
    private static CobrancaPedidoFixture ComDesconto()
    {
        var f = new CobrancaPedidoFixture();
        f.Pedido.AplicarDescontoPrimeiroPedido(20m, 10m, "hash-do-numero");
        f.Pedido.Total = CobrancaPedidoFixture.Reais(23m);
        return f;
    }

    [Fact]
    public async Task SemSinal_CobraOTotalComDesconto_EmLinhaUnica()
    {
        var f = ComDesconto();

        var cobranca = await f.Gerar().ExecuteAsync(new GerarCobrancaPedidoInput(f.EmpresaId, f.Pedido.Id));

        cobranca.Valor.Should().Be(23m);
        var preferencia = f.Preferencias.Should().ContainSingle().Subject;
        preferencia.ValorTotal.Should().Be(23m);
        preferencia.Items.Should().ContainSingle().Which.PrecoUnitario.Should().Be(23m);
    }

    [Fact]
    public async Task ComSinal_CobraMetadeDoTotalComDesconto_EmLinhaUnica()
    {
        var f = ComDesconto();
        f.Pedido.CriadoEm = CobrancaPedidoFixture.Agora;
        f.Pedido.AgendadoParaEm = CobrancaPedidoFixture.Agora.AddDays(2);

        var cobranca = await f.Gerar().ExecuteAsync(new GerarCobrancaPedidoInput(f.EmpresaId, f.Pedido.Id));

        cobranca.Valor.Should().Be(PlanoPagamentoEncomenda.Sinal(23m));
        var preferencia = f.Preferencias.Should().ContainSingle().Subject;
        preferencia.ValorTotal.Should().Be(cobranca.Valor);
        preferencia.Items.Should().ContainSingle().Which.PrecoUnitario.Should().Be(cobranca.Valor);
    }
}
