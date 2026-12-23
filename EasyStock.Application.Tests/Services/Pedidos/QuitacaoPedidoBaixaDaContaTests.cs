using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Sales;

namespace EasyStock.Application.Tests.Services.Pedidos;

/// <summary>#3802: o que entrou pela baixa da conta a receber do pedido não é cobrado de novo pela cobrança manual da quitação.</summary>
public class QuitacaoPedidoBaixaDaContaTests
{
    [Fact]
    public async Task Cobranca_manual_pendente_passa_a_valer_so_o_que_o_pedido_recebe_depois_da_baixa_da_conta()
    {
        var f = new CobrancaPedidoFixture(StatusPedidoMapper.Aguardando); // pedido de R$ 25
        var pendente = f.AdicionarNaEntrega();
        f.PedidoRepo.ListarEstornosManuaisAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>()).Returns([]);
        f.ContasDoSaldo.RecebidoDaContaDoPedidoAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>()).Returns(10m);
        f.AdicionarPagamento(null, 15m, "dinheiro");
        var pagamento = f.Pedido.Pagamentos.Single();
        f.CobrancaRepo.ListarDoPedidoAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>()).Returns(f.Cobrancas);
        var quitacao = QuitacaoPedidoTeste.Criar(f.PedidoRepo, cobrancas: f.CobrancaRepo, saldos: f.Saldos());

        var efeitos = await quitacao.ConcluirManualAsync(f.Pedido, pagamento, CancellationToken.None);

        efeitos.Should().NotBeNull("10 da conta e 15 do pedido quitam o pedido de 25");
        pendente.Valor.Should().Be(15m, "a cobrança manual vale só o que o pedido recebeu; os 10 entraram pela conta");
        pendente.ValorPago.Should().Be(15m);
    }

    [Fact]
    public async Task Sem_baixa_na_conta_a_cobranca_manual_segue_valendo_o_pedido_inteiro()
    {
        var f = new CobrancaPedidoFixture(StatusPedidoMapper.Aguardando);
        var pendente = f.AdicionarNaEntrega();
        f.PedidoRepo.ListarEstornosManuaisAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>()).Returns([]);
        f.AdicionarPagamento(null, 25m, "dinheiro");
        f.CobrancaRepo.ListarDoPedidoAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>()).Returns(f.Cobrancas);
        var quitacao = QuitacaoPedidoTeste.Criar(f.PedidoRepo, cobrancas: f.CobrancaRepo, saldos: f.Saldos());

        await quitacao.ConcluirManualAsync(f.Pedido, f.Pedido.Pagamentos.Single(), CancellationToken.None);

        pendente.Valor.Should().Be(25m);
        pendente.ValorPago.Should().Be(25m);
    }
}
