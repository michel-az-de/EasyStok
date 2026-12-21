using EasyStock.Application.Events.Pedidos;
using EasyStock.Application.UseCases.RegistrarPagamentoPedido;
using EasyStock.Domain.Enums.Pagamentos;
using EasyStock.Domain.Sales;

namespace EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;

/// <summary>#3920: a cobrança manual registra só o que a loja recebeu; o que o cliente pagou no iFood não sai como dinheiro.</summary>
public class QuitacaoManualComIfoodTests
{
    /// <summary>Pedido de R$ 25 na fila, com a parte paga no iFood.</summary>
    private static CobrancaPedidoFixture ComIfood(decimal ifood)
    {
        var f = new CobrancaPedidoFixture(StatusPedidoMapper.Aguardando);
        if (ifood > 0) f.AdicionarPagamento("IFOOD-1", ifood, metodo: "ifood");
        return f;
    }

    private static Task Receber(CobrancaPedidoFixture f, decimal valor, bool excedente = false) =>
        f.RegistrarManual().ExecuteAsync(new RegistrarPagamentoPedidoCommand(f.EmpresaId, f.Pedido.Id, "dinheiro", valor, PermitirExcedente: excedente));

    [Fact]
    public async Task Dinheiro_que_completa_o_ifood_vira_cobranca_manual_so_do_dinheiro()
    {
        var f = ComIfood(15m);

        await Receber(f, 10m);

        var manual = f.Cobrancas.Should().ContainSingle().Which;
        manual.Status.Should().Be(StatusCobrancaPedido.Paga);
        manual.MetodoPagamento.Should().Be("dinheiro");
        manual.Valor.Should().Be(10m);
        manual.ValorPago.Should().Be(10m);
        await f.Publicador.Received(1).PublicarAsync(f.EmpresaId, PedidoPagoEvent.TipoEvento, "pedido", f.Pedido.Id,
            Arg.Is<PedidoPagoEvent>(e => e.ValorPago == 10m), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>());
        f.Pedido.TotalPago.Should().Be(25m);
        f.Pedido.RecebidoPeloIfood.Should().Be(15m);
    }

    [Fact]
    public async Task Cobranca_na_entrega_pendente_recebe_so_o_dinheiro()
    {
        var f = ComIfood(15m);
        var pendente = f.AdicionarNaEntrega();

        await Receber(f, 10m);

        f.Cobrancas.Should().ContainSingle();
        pendente.ValorPago.Should().Be(10m);
        pendente.Valor.Should().Be(10m, "a esteira só libera a cobrança paga pelo valor dela");
    }

    [Fact]
    public async Task Ifood_mercado_pago_e_dinheiro_no_mesmo_pedido_deixam_na_cobranca_manual_so_o_dinheiro()
    {
        var f = ComIfood(10m);
        f.AdicionarOnline(valor: 5m).MarcarPaga("MP-1", 5m, "pix", CobrancaPedidoFixture.Agora);
        f.AdicionarPagamento("MP-1", 5m);

        await Receber(f, 10m);

        var manual = f.Cobrancas.Should().ContainSingle(c => !c.EhOnline).Which;
        manual.Valor.Should().Be(10m);
        manual.ValorPago.Should().Be(10m);
    }

    [Fact]
    public async Task Gorjeta_em_pedido_todo_pago_no_ifood_e_aceita_e_registra_so_a_gorjeta()
    {
        var f = ComIfood(25m);

        await Receber(f, 5m, excedente: true);

        var manual = f.Cobrancas.Should().ContainSingle().Which;
        manual.Valor.Should().Be(5m);
        manual.ValorPago.Should().Be(5m);
    }

    [Fact]
    public async Task Sem_ifood_a_cobranca_manual_continua_com_o_pedido_inteiro()
    {
        var f = ComIfood(0m);

        await Receber(f, 10m);
        await Receber(f, 15m);

        var manual = f.Cobrancas.Should().ContainSingle().Which;
        manual.Valor.Should().Be(25m);
        manual.ValorPago.Should().Be(25m);
    }
}
