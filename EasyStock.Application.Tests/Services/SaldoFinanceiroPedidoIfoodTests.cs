using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Services.Pedidos;

namespace EasyStock.Application.Tests.Services;

/// <summary>C2-1: o teto da loja desconta o iFood liquido (pagamento menos o que o iFood ja devolveu), nao o bruto.</summary>
public class SaldoFinanceiroPedidoIfoodTests
{
    [Fact]
    public async Task Devolucao_do_ifood_gravada_como_estorno_nao_desconta_duas_vezes_e_a_loja_devolve_o_dinheiro()
    {
        var pedido = Domain.Entities.Pedido.Criar(Guid.NewGuid());
        var ifood = new Domain.Entities.PedidoPagamento { Id = Guid.NewGuid(), PedidoId = pedido.Id, Metodo = "ifood", Valor = 60m };
        pedido.Pagamentos.Add(ifood);
        pedido.Pagamentos.Add(new Domain.Entities.PedidoPagamento { Id = Guid.NewGuid(), PedidoId = pedido.Id, Metodo = "dinheiro", Valor = 40m });

        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.ListarEstornosManuaisAsync(default, default, default).ReturnsForAnyArgs(
            [new Domain.Entities.PedidoEstornoManual { Id = Guid.NewGuid(), PedidoId = pedido.Id, PagamentoId = ifood.Id, Valor = 60m }]);
        var online = Substitute.For<IEstornoOnlineRepository>();
        online.ListarAsync(default, default, default).ReturnsForAnyArgs([]);
        online.RecebimentosAsync(default, default, default).ReturnsForAnyArgs([]);
        var creditos = Substitute.For<ICreditoClienteComandaRepository>();
        creditos.TotaisDoPedidoAsync(default, default, default).ReturnsForAnyArgs((0m, 0m));

        var saldo = await new SaldoFinanceiroPedido(pedidos, online, creditos).ConsultarAsync(pedido, CancellationToken.None);

        saldo.DevolvidoDoIfood.Should().Be(60m);
        pedido.TotalDevolvivelPelaLoja(saldo.DinheiroDisponivel, saldo.DevolvidoDoIfood).Should().Be(40m);
    }
}
