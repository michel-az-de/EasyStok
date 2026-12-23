using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.Tests.Services;

/// <summary>#3802: o que entrou pela baixa da conta a receber do pedido cobre o pedido, mas não é dinheiro do pedido.</summary>
public class SaldoFinanceiroPedidoContaTests
{
    private static readonly Guid Empresa = Guid.NewGuid();

    private static (SaldoFinanceiroPedido Servico, Pedido Pedido) Montar(decimal pagoNoPedido, Func<Guid, Guid, decimal> recebidoPelaConta)
    {
        var pedido = Pedido.Criar(Empresa);
        pedido.Total = Dinheiro.FromDecimal(100m);
        if (pagoNoPedido > 0m)
            pedido.Pagamentos.Add(new PedidoPagamento { Id = Guid.NewGuid(), PedidoId = pedido.Id, Metodo = "dinheiro", Valor = pagoNoPedido });
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.ListarEstornosManuaisAsync(default, default, default).ReturnsForAnyArgs([]);
        var online = Substitute.For<IEstornoOnlineRepository>();
        online.ListarAsync(default, default, default).ReturnsForAnyArgs([]);
        online.RecebimentosAsync(default, default, default).ReturnsForAnyArgs([]);
        var creditos = Substitute.For<ICreditoClienteComandaRepository>();
        creditos.TotaisDoPedidoAsync(default, default, default).ReturnsForAnyArgs((0m, 0m));
        var contas = Substitute.For<IContaReceberRepository>();
        contas.RecebidoDaContaDoPedidoAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ci => recebidoPelaConta(ci.ArgAt<Guid>(0), ci.ArgAt<Guid>(1)));
        return (new SaldoFinanceiroPedido(pedidos, online, creditos, contas), pedido);
    }

    [Fact]
    public async Task Baixa_de_40_na_conta_mais_60_no_pedido_quita_sem_virar_dinheiro_do_pedido()
    {
        var (servico, pedido) = Montar(60m, (_, _) => 40m);

        var saldo = await servico.ConsultarAsync(pedido, CancellationToken.None);

        saldo.RecebidoPelaConta.Should().Be(40m);
        saldo.Alocado.Should().Be(100m);
        saldo.AlocadoPeloPedido.Should().Be(60m);
        saldo.Recebido.Should().Be(60m, "a baixa da conta não é pagamento do pedido");
        saldo.DinheiroDisponivel.Should().Be(60m, "o teto de estorno em dinheiro é só o que o pedido recebeu");
        (await servico.AReceberAsync(pedido, CancellationToken.None)).Should().Be(0m);
        (await servico.AReceberPeloPedidoAsync(pedido, CancellationToken.None)).Should().Be(40m,
            "a conta cobra o saldo do pedido sem a própria baixa, senão desconta duas vezes");
    }

    [Fact]
    public async Task Estorno_da_baixa_devolve_os_40_ao_pedido()
    {
        var recebido = 40m;
        var (servico, pedido) = Montar(60m, (_, _) => recebido);
        (await servico.AReceberAsync(pedido, CancellationToken.None)).Should().Be(0m);

        recebido = 0m; // a baixa estornada sai do ValorPago da parcela
        (await servico.AReceberAsync(pedido, CancellationToken.None)).Should().Be(40m);
    }

    [Fact]
    public async Task Conta_de_outra_empresa_com_o_mesmo_pedido_nao_conta()
    {
        var (servico, pedido) = Montar(60m, (empresa, _) => empresa == Empresa ? 0m : 40m);

        (await servico.AReceberAsync(pedido, CancellationToken.None)).Should().Be(40m);
        (await servico.ConsultarAsync(pedido.EmpresaId, pedido.Id, 60m, CancellationToken.None)).RecebidoPelaConta.Should().Be(0m);
    }

    [Fact]
    public async Task Consulta_sempre_pergunta_a_conta_da_empresa_do_pedido()
    {
        Guid? empresaPerguntada = null;
        var (servico, pedido) = Montar(60m, (empresa, _) => { empresaPerguntada = empresa; return 0m; });

        await servico.ConsultarAsync(pedido, CancellationToken.None);

        empresaPerguntada.Should().Be(Empresa);
    }
}
