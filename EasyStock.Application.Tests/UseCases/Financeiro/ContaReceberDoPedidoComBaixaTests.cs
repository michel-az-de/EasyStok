using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.UseCases.Financeiro.Integracao;
using EasyStock.Application.UseCases.Financeiro.Pagamentos;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using EasyStock.Domain.ValueObjects;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Application.Tests.UseCases.Financeiro;

/// <summary>#3783: a conta do pedido com baixa própria cobra o que o pedido deve menos o que ela já recebeu.</summary>
public class ContaReceberDoPedidoComBaixaTests
{
    private static readonly Guid Empresa = Guid.NewGuid();
    private static readonly Guid Usuario = Guid.NewGuid();

    private sealed class Cenario
    {
        public required Pedido Pedido { get; init; }
        public required ContaReceber Conta { get; init; }
        public required IContaReceberRepository Contas { get; init; }
        public List<ContaFinanceiraEvento> Eventos { get; } = [];
        public List<string> PixARemover { get; } = [];

        public Task AjustarAsync() =>
            ContaReceberDoPedido.AjustarAoSaldoAsync(Contas, null, Pedido, Usuario, PixARemover, CancellationToken.None);

        public void PagarPeloPedido(decimal valor) => Pedido.Pagamentos.Add(new PedidoPagamento
        {
            Id = Guid.NewGuid(), PedidoId = Pedido.Id, Metodo = "dinheiro", Valor = valor, PagoEm = DateTime.UtcNow
        });
    }

    private static Cenario Montar(decimal baixa, bool vencida = false, string? txid = null)
    {
        var pedido = Pedido.Criar(Empresa, lojaId: Guid.NewGuid());
        pedido.Total = Dinheiro.FromDecimal(100m);
        var conta = ContaReceber.Criar(Empresa, clienteId: null, Guid.NewGuid(), "Cliente", DateTime.UtcNow,
            origem: OrigemContaFinanceira.Pedido, origemRefId: pedido.Id);
        var parcela = conta.AdicionarParcela(1, 100m, DateTime.UtcNow.AddDays(vencida ? -2 : 7));
        conta.Emitir();
        parcela.EfiTxid = txid;
        if (baixa > 0m)
        {
            parcela.RegistrarPagamento(PagamentoParcela.CriarConfirmado(Empresa, TipoLadoFinanceiro.Receber, baixa, "pix", DateTime.UtcNow), DateTime.UtcNow);
            conta.AtualizarStatusPorParcelas();
        }
        parcela.MarcarVencidaSeAplicavel(DateTime.UtcNow);
        conta.MarcarVencidaSeAplicavel(DateTime.UtcNow);
        parcela.Pagamentos.Clear(); // a conta lida pela origem vem sem os pagamentos das parcelas

        var contas = Substitute.For<IContaReceberRepository>();
        contas.GetByOrigemAsync(Empresa, OrigemContaFinanceira.Pedido, pedido.Id, Arg.Any<CancellationToken>()).Returns(conta);
        var cenario = new Cenario { Pedido = pedido, Conta = conta, Contas = contas };
        contas.When(r => r.AddEventoAsync(Arg.Any<ContaFinanceiraEvento>(), Arg.Any<CancellationToken>()))
            .Do(ci => cenario.Eventos.Add(ci.Arg<ContaFinanceiraEvento>()));
        return cenario;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // vencida: o cancelamento lançava no meio do pagamento do pedido
    public async Task Pedido_pago_inteiro_fecha_a_conta_no_que_ela_ja_recebeu(bool vencida)
    {
        var c = Montar(baixa: 40m, vencida);
        c.PagarPeloPedido(100m);

        await c.AjustarAsync();

        c.Conta.Status.Should().Be(StatusContaFinanceira.Paga);
        (c.Conta.Pendente, c.Conta.TotalRecebido, c.Conta.ValorTotal).Should().Be((0m, 40m, 40m));
        c.Conta.Parcelas.Should().ContainSingle().Which.Status.Should().Be(StatusParcela.Paga);
        var evento = c.Eventos.Should().ContainSingle().Subject;
        (evento.TipoEvento, evento.UsuarioId, evento.ValorAntes, evento.ValorDepois)
            .Should().Be((TipoEventoContaFinanceira.ParcelaAjustada, (Guid?)Usuario, "100.00", "40.00"));
        evento.Descricao.Should().Contain("não deve mais").And.Contain("40,00 a mais");
    }

    [Fact]
    public async Task Resto_pago_no_pedido_fecha_a_conta_sem_falar_em_recebimento_a_mais()
    {
        var c = Montar(baixa: 40m);
        c.PagarPeloPedido(60m);

        await c.AjustarAsync();

        (c.Conta.Status, c.Conta.Pendente).Should().Be((StatusContaFinanceira.Paga, 0m));
        c.Eventos.Should().ContainSingle().Which.Descricao.Should().NotContain("a mais");
    }

    [Fact]
    public async Task Pedido_ainda_com_saldo_deixa_a_conta_cobrando_so_a_diferenca()
    {
        var c = Montar(baixa: 40m);
        c.PagarPeloPedido(30m);

        await c.AjustarAsync();

        (c.Conta.Status, c.Conta.TotalRecebido, c.Conta.Pendente).Should().Be((StatusContaFinanceira.ParcialmentePaga, 40m, 30m));
        c.Conta.Parcelas.Should().ContainSingle().Which.Valor.Should().Be(70m);
    }

    [Fact]
    public async Task Pix_do_resto_sai_quando_a_conta_fecha()
    {
        var c = Montar(baixa: 40m, txid: "cr-resto-60");
        c.PagarPeloPedido(100m);

        await c.AjustarAsync();

        c.PixARemover.Should().Equal("cr-resto-60");
        c.Conta.Parcelas.Single().EfiTxid.Should().BeNull();
    }

    [Fact]
    public async Task Saldo_que_volta_reabre_a_conta_fechada_com_o_que_falta()
    {
        var c = Montar(baixa: 40m);
        c.PagarPeloPedido(100m);
        await c.AjustarAsync();
        c.Eventos.Clear();

        c.Pedido.Pagamentos.Clear(); // estorno do pagamento do pedido
        await c.AjustarAsync();

        (c.Conta.Status, c.Conta.TotalRecebido, c.Conta.Pendente).Should().Be((StatusContaFinanceira.ParcialmentePaga, 40m, 60m));
        c.Conta.Parcelas.Should().ContainSingle(p => p.Status == StatusParcela.Pendente && p.Valor == 60m);
        c.Eventos.Should().ContainSingle(e => e.TipoEvento == TipoEventoContaFinanceira.Reaberta && e.UsuarioId == Usuario);
    }

    [Fact]
    public async Task Total_que_sobe_depois_do_fechamento_volta_a_ser_cobrado_na_entrega()
    {
        var c = Montar(baixa: 40m);
        c.PagarPeloPedido(60m);
        await c.AjustarAsync();
        c.Pedido.Total = Dinheiro.FromDecimal(130m);

        var gerar = new GerarContaReceberDePedidoUseCase(c.Contas, null!, null!, null!,
            NullLogger<GerarContaReceberDePedidoUseCase>.Instance, uow: Substitute.For<IUnitOfWork>());
        await gerar.ExecuteAsync(new GerarContaReceberDePedidoCommand(Empresa, c.Pedido));

        c.Conta.Pendente.Should().Be(30m);
    }

    [Fact]
    public async Task Conta_recebida_inteira_por_ela_mesma_nao_reabre()
    {
        var c = Montar(baixa: 100m);

        await c.AjustarAsync();

        (c.Conta.Status, c.Conta.Parcelas.Count).Should().Be((StatusContaFinanceira.Paga, 1));
        c.Eventos.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(40)]
    public async Task Devolucao_em_pedido_cancelado_nao_volta_a_cobrar(decimal baixa)
    {
        var c = Montar(baixa);
        c.PagarPeloPedido(100m);
        await c.AjustarAsync();
        c.Eventos.Clear();
        c.Pedido.Status = "cancelado";
        c.Pedido.Pagamentos.Clear(); // a devolução ao cliente

        await c.AjustarAsync();

        c.Conta.Pendente.Should().Be(0m);
        c.Eventos.Should().BeEmpty();
    }

    [Fact]
    public async Task Estorno_da_baixa_da_conta_de_pedido_pago_nao_volta_a_cobrar()
    {
        var c = Montar(baixa: 40m);
        c.PagarPeloPedido(100m);
        await c.AjustarAsync();
        var parcela = c.Conta.Parcelas.Single();
        parcela.ContaReceber = c.Conta;
        var baixa = PagamentoParcela.CriarConfirmado(Empresa, TipoLadoFinanceiro.Receber, 40m, "pix", DateTime.UtcNow);
        parcela.Pagamentos.Add(baixa);
        c.Contas.GetParcelaWithContaAsync(Empresa, parcela.Id, Arg.Any<CancellationToken>()).Returns(parcela);
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.GetByIdWithDetailsAsync(Empresa, c.Pedido.Id).Returns(c.Pedido);

        var estorno = new EstornarPagamentoParcelaReceberUseCase(c.Contas, Substitute.For<ICaixaRepository>(), Substitute.For<IUnitOfWork>(),
            NullLogger<EstornarPagamentoParcelaReceberUseCase>.Instance, pedidos);
        await estorno.ExecuteAsync(new EstornarPagamentoParcelaReceberCommand(Empresa, parcela.Id, baixa.Id, "Baixa em dobro", Usuario));

        (c.Conta.Status, c.Conta.TotalRecebido, c.Conta.Pendente).Should().Be((StatusContaFinanceira.Cancelada, 0m, 0m));
        c.Conta.MotivoCancelamento.Should().Be(GerarContaReceberDePedidoUseCase.MotivoQuitadoPeloPedido);
    }
}
