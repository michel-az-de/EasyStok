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

    private static SaldoFinanceiroPedido SaldosEmLote(Guid empresaId, Guid pedidoId, decimal recebidoDaConta, out ISaldosFinanceirosEmLote lote, out IContaReceberRepository contas)
    {
        contas = Substitute.For<IContaReceberRepository>();
        lote = Substitute.For<ISaldosFinanceirosEmLote>();
        // Só responde para a empresa do pedido: outra empresa lê vazio e a prova falha.
        lote.ConsultarAsync(empresaId, Arg.Any<IReadOnlyCollection<(Guid Id, decimal TotalPago)>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, SaldoFinanceiroComanda> { [pedidoId] = new(0m, 0m, 0m, 0m, 0m, RecebidoPelaConta: recebidoDaConta) });
        return new SaldoFinanceiroPedido(Substitute.For<IPedidoRepository>(), Substitute.For<IEstornoOnlineRepository>(),
            Substitute.For<ICreditoClienteComandaRepository>(), contas, lote);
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

    [Fact]
    public async Task Em_lote_pedido_sem_pagamento_com_40_baixados_na_conta_deve_60_sem_leitura_por_pedido()
    {
        var pedido = PedidoDe100();
        var saldos = SaldosEmLote(pedido.EmpresaId, pedido.Id, 40m, out var lote, out var contas);

        var resultado = await AReceberDoPedidoMobile.CalcularEmLoteAsync([pedido], saldos, CancellationToken.None);

        resultado[pedido.Id].Should().Be(60m);
        await lote.Received(1).ConsultarAsync(pedido.EmpresaId, Arg.Any<IReadOnlyCollection<(Guid Id, decimal TotalPago)>>(), Arg.Any<CancellationToken>());
        await contas.DidNotReceiveWithAnyArgs().RecebidoDaContaDoPedidoAsync(default, default, default);
    }

    [Fact]
    public async Task Em_lote_pedido_ausente_na_resposta_do_lote_cai_na_leitura_por_pedido()
    {
        // #3802: sem o saldo do lote o pedido é lido sozinho (com o pago e a baixa da conta), nunca com saldo vazio.
        var pedido = PedidoDe100();
        var lote = Substitute.For<ISaldosFinanceirosEmLote>();
        lote.ConsultarAsync(Arg.Any<Guid>(), Arg.Any<IReadOnlyCollection<(Guid Id, decimal TotalPago)>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, SaldoFinanceiroComanda>());
        var contas = Substitute.For<IContaReceberRepository>();
        contas.RecebidoDaContaDoPedidoAsync(pedido.EmpresaId, pedido.Id, Arg.Any<CancellationToken>()).Returns(40m);
        var saldos = new SaldoFinanceiroPedido(Substitute.For<IPedidoRepository>(), Substitute.For<IEstornoOnlineRepository>(),
            Substitute.For<ICreditoClienteComandaRepository>(), contas, lote);

        (await AReceberDoPedidoMobile.CalcularEmLoteAsync([pedido], saldos, CancellationToken.None))[pedido.Id].Should().Be(60m);
        await contas.Received(1).RecebidoDaContaDoPedidoAsync(pedido.EmpresaId, pedido.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Em_lote_uma_consulta_para_varios_pedidos_e_quitado_do_historico_nao_consulta()
    {
        var a = PedidoDe100();
        var b = PedidoDe100();
        var historico = PedidoDe100();
        historico.MarcarQuitadoHistorico(DateTime.UtcNow);
        var empresa = a.EmpresaId;
        b.EmpresaId = empresa;
        historico.EmpresaId = empresa;
        var saldos = SaldosEmLote(empresa, a.Id, 40m, out var lote, out _);
        lote.ConsultarAsync(empresa, Arg.Any<IReadOnlyCollection<(Guid Id, decimal TotalPago)>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, SaldoFinanceiroComanda>
            {
                [a.Id] = new(0m, 0m, 0m, 0m, 0m, RecebidoPelaConta: 40m),
                [b.Id] = new(0m, 0m, 0m, 0m, 0m),
            });

        var resultado = await AReceberDoPedidoMobile.CalcularEmLoteAsync([a, b, historico], saldos, CancellationToken.None);

        resultado[a.Id].Should().Be(60m);
        resultado[b.Id].Should().Be(100m);
        resultado[historico.Id].Should().Be(0m);
        await lote.Received(1).ConsultarAsync(empresa, Arg.Is<IReadOnlyCollection<(Guid Id, decimal TotalPago)>>(l => l.Count == 2), Arg.Any<CancellationToken>());
    }
}
