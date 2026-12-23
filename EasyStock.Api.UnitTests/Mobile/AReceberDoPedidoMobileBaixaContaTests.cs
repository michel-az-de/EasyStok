using EasyStock.Api.Mobile.Services;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Domain.Entities;
using EasyStock.Domain.ValueObjects;
using FluentAssertions;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Mobile;

/// <summary>#3802: o app não oferece cobrança do que a baixa da conta a receber do pedido já quitou, nem quando o pedido não tem pagamento.</summary>
public class AReceberDoPedidoMobileBaixaContaTests
{
    private static SaldoFinanceiroPedido Saldos(decimal recebidoDaConta)
    {
        var contas = Substitute.For<IContaReceberRepository>();
        contas.RecebidoDaContaDoPedidoAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(recebidoDaConta);
        var estornos = Substitute.For<IEstornoOnlineRepository>();
        estornos.ListarAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns([]);
        estornos.RecebimentosAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns([]);
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.ListarEstornosManuaisAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns([]);
        var creditos = Substitute.For<ICreditoClienteComandaRepository>();
        creditos.TotaisDoPedidoAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((0m, 0m));
        return new SaldoFinanceiroPedido(pedidos, estornos, creditos, contas);
    }

    private static Pedido PedidoDe100()
    {
        var pedido = Pedido.Criar(Guid.NewGuid());
        pedido.Status = "entregue";
        pedido.Total = Dinheiro.FromDecimal(100m);
        return pedido;
    }

    [Fact]
    public async Task Pedido_sem_pagamento_com_40_baixados_na_conta_deve_60()
    {
        (await AReceberDoPedidoMobile.CalcularAsync(PedidoDe100(), Saldos(40m), CancellationToken.None)).Should().Be(60m);
    }

    [Fact]
    public async Task Pedido_sem_pagamento_e_sem_conta_deve_o_total()
    {
        (await AReceberDoPedidoMobile.CalcularAsync(PedidoDe100(), Saldos(0m), CancellationToken.None)).Should().Be(100m);
    }
}
