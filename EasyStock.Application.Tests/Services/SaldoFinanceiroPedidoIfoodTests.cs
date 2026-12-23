using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Services.Pedidos;

namespace EasyStock.Application.Tests.Services;

/// <summary>C2-1: o teto da loja desconta o iFood liquido (pagamento menos o que o iFood ja devolveu), nao o bruto.</summary>
public class SaldoFinanceiroPedidoIfoodTests
{
    [Theory]
    [InlineData(60, 0, 60, 40)]   // devolucao total do iFood: sobram os 40 em dinheiro
    [InlineData(30, 0, 30, 40)]   // parcial: o iFood ainda segura 30, a loja continua com 40
    [InlineData(0, 60, 0, 0)]     // estorno online Pendente nao conta como devolvido pelo iFood (e fica reservado)
    public async Task Teto_da_loja_desconta_so_o_ifood_liquido(decimal manualIfood, decimal onlinePendente, decimal esperadoDoIfood, decimal esperadoTeto)
    {
        var pedido = Domain.Entities.Pedido.Criar(Guid.NewGuid());
        var ifood = new Domain.Entities.PedidoPagamento { Id = Guid.NewGuid(), PedidoId = pedido.Id, Metodo = "ifood", Valor = 60m };
        pedido.Pagamentos.Add(ifood);
        pedido.Pagamentos.Add(new Domain.Entities.PedidoPagamento { Id = Guid.NewGuid(), PedidoId = pedido.Id, Metodo = "dinheiro", Valor = 40m });

        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.ListarEstornosManuaisAsync(default, default, default).ReturnsForAnyArgs(manualIfood == 0m ? []
            : [new Domain.Entities.PedidoEstornoManual { Id = Guid.NewGuid(), PedidoId = pedido.Id, PagamentoId = ifood.Id, Valor = manualIfood }]);
        var online = Substitute.For<IEstornoOnlineRepository>();
        online.ListarAsync(default, default, default).ReturnsForAnyArgs(onlinePendente == 0m ? []
            : [new Domain.Entities.PedidoEstornoOnline { Id = Guid.NewGuid(), PedidoId = pedido.Id, PagamentoId = ifood.Id, Valor = onlinePendente, Situacao = Domain.Entities.PedidoEstornoOnline.Pendente }]);
        online.RecebimentosAsync(default, default, default).ReturnsForAnyArgs([]);
        var creditos = Substitute.For<ICreditoClienteComandaRepository>();
        creditos.TotaisDoPedidoAsync(default, default, default).ReturnsForAnyArgs((0m, 0m));

        var saldo = await new SaldoFinanceiroPedido(pedidos, online, creditos, Substitute.For<IContaReceberRepository>()).ConsultarAsync(pedido, CancellationToken.None);

        saldo.DevolvidoDoIfood.Should().Be(esperadoDoIfood);
        pedido.TotalDevolvivelPelaLoja(saldo.DinheiroDisponivel, saldo.DevolvidoDoIfood).Should().Be(esperadoTeto);
    }
}
