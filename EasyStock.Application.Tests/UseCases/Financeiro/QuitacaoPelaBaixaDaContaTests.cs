using EasyStock.Application.Events.Pedidos;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;
using EasyStock.Application.UseCases.Financeiro.Pagamentos;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using EasyStock.Domain.Enums.Pagamentos;
using EasyStock.Domain.Sales;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Application.Tests.UseCases.Financeiro;

/// <summary>#4044: a baixa da conta a receber do pedido que zera o saldo dele quita o pedido, uma vez só.</summary>
public class QuitacaoPelaBaixaDaContaTests
{
    private const string Txid = "cr404401234567890abcdef012";

    private CobrancaPedidoFixture _f = null!;
    private ContaReceber _conta = null!;
    private ParcelaReceber _parcela = null!;
    private decimal _gravadoNaConta;
    private readonly IContaReceberRepository _contas = Substitute.For<IContaReceberRepository>();
    private readonly IUnitOfWork _uow = Substitute.For<IUnitOfWork>();

    private void Montar(string status = StatusPedidoMapper.Aguardando, string origem = "whatsapp", decimal total = 25m, decimal? naConta = null)
    {
        var empresa = Guid.NewGuid();
        var pedido = Pedido.Criar(empresa, origem: origem);
        pedido.Status = status;
        pedido.Itens.Add(new PedidoItem { Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = "Massa", Quantidade = 1, PrecoUnitario = total, Subtotal = total });
        pedido.RecalcularTotal();
        _f = new CobrancaPedidoFixture(pedido: pedido);
        _f.PedidoRepo.ExisteEventoAsync(empresa, pedido.Id, QuitacaoPedido.Marco, Arg.Any<CancellationToken>())
            .Returns(_ => _f.Eventos.Any(e => e.Tipo == QuitacaoPedido.Marco));
        _f.PedidoRepo.ListarEstornosManuaisAsync(empresa, pedido.Id, Arg.Any<CancellationToken>()).Returns([]);

        _conta = ContaReceber.Criar(empresa, null, Guid.NewGuid(), "Pedido", DateTime.UtcNow,
            origem: OrigemContaFinanceira.Pedido, origemRefId: pedido.Id);
        _parcela = _conta.AdicionarParcela(1, naConta ?? total, DateTime.UtcNow.AddDays(10));
        _conta.Emitir();
        _parcela.ContaReceber = _conta;
        _parcela.AssociarPix(Txid, "copia", "qr", DateTime.UtcNow.AddHours(1));
        _contas.GetParcelaWithContaAsync(empresa, _parcela.Id, Arg.Any<CancellationToken>()).Returns(_parcela);
        _contas.GetParcelaByEfiTxidAsync(Txid, Arg.Any<CancellationToken>()).Returns(_parcela);
        // Como o repositório real: o saldo lê o BANCO, então só vê a baixa depois do commit.
        _f.ContasDoSaldo.RecebidoDaContaDoPedidoAsync(empresa, pedido.Id, Arg.Any<CancellationToken>()).Returns(_ => _gravadoNaConta);
        _uow.When(u => u.CommitAsync()).Do(_ => _gravadoNaConta = _parcela.ValorPago);
        _uow.SetupExecuteInTransactionSemRetry<RegistrarPagamentoResult?>();
        _uow.SetupExecuteInTransactionSemRetry<ReconciliarPixResult>();
    }

    private Lazy<QuitacaoPedido> Quitacao() => new(() => QuitacaoPedidoTeste.Criar(_f.PedidoRepo, _f.CobrancaRepo, _f.ConversaRepo,
        _f.ImpressaoRepo, _f.Publicador, _f.OperacaoEventos, _f.PrazoQueries, _f.Expiracao(), _f.Saldos(), _f.Notificador));

    private Task<RegistrarPagamentoResult?> Receber(decimal valor) =>
        new RegistrarPagamentoParcelaReceberUseCase(_contas, Substitute.For<ICaixaRepository>(), _uow,
                NullLogger<RegistrarPagamentoParcelaReceberUseCase>.Instance, _f.PedidoRepo, Quitacao())
            .ExecuteAsync(new RegistrarPagamentoParcelaReceberCommand(_conta.EmpresaId, _parcela.Id, valor, "pix"));

    private Task<ReconciliarPixResult> Pix(decimal valor = 25m) =>
        new ReconciliarPixParcelaReceberUseCase(_contas, Substitute.For<ICaixaRepository>(), Substitute.For<IEfiPixService>(), _uow,
                NullLogger<ReconciliarPixParcelaReceberUseCase>.Instance, _f.PedidoRepo, Quitacao(), _f.Tenant)
            .ExecuteAsync(new ReconciliarPixParcelaReceberCommand(Txid, valor, DateTime.UtcNow));

    private int Publicados() => _f.Publicador.ReceivedCalls()
        .Count(c => c.GetArguments().Contains(PedidoPagoEvent.TipoEvento));

    private bool TemMarco() => _f.Eventos.Any(e => e.Tipo == QuitacaoPedido.Marco);

    private void Estornar()
    {
        var pagamento = _parcela.Pagamentos.Single(p => p.Status == StatusPagamentoParcela.Confirmado);
        pagamento.Estornar(null, "baixa errada");
        _conta.ReavaliarParcelaAposEstorno(_parcela, DateTime.UtcNow);
        _gravadoNaConta = 0m;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Baixa_que_zera_o_saldo_quita_e_publica_uma_vez(bool pix)
    {
        Montar();
        var pendente = _f.AdicionarNaEntrega();
        var online = _f.AdicionarOnline();

        if (pix) await Pix(); else await Receber(25m);

        TemMarco().Should().BeTrue();
        Publicados().Should().Be(1);
        pendente.Status.Should().Be(StatusCobrancaPedido.Paga);
        (pendente.Valor, pendente.ValorPago).Should().Be((25m, 0m), "o que entrou pela conta não vira valor pago da cobrança");
        _f.Eventos.Single(e => e.Tipo == QuitacaoPedido.Marco).Origem.Should().Be("conta_receber");
        pendente.PagamentoExternoId.Should().StartWith("conta-");
        online.Status.Should().Be(StatusCobrancaPedido.Cancelada);
        await _f.OperacaoEventos.Received(1).PublicarAsync(EventosOperacao.PedidoPago, _conta.EmpresaId,
            Arg.Any<PedidoPagoOperacao>(), Arg.Any<CancellationToken>());
        await _f.ImpressaoRepo.ReceivedWithAnyArgs(1).AddAsync(default!, default);
    }

    [Fact]
    public async Task Baixa_parcial_nao_quita_e_a_final_quita()
    {
        Montar();

        await Receber(10m);
        (TemMarco(), Publicados()).Should().Be((false, 0));

        await Receber(15m);
        (TemMarco(), Publicados()).Should().Be((true, 1));
        _f.Cobrancas.Single().ValorPago.Should().Be(0m);
    }

    [Fact]
    public async Task Webhook_reenviado_com_o_mesmo_txid_nao_republica()
    {
        Montar();

        await Pix();
        await Pix();

        Publicados().Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Estorno_seguido_de_nova_baixa_nao_republica_e_o_marco_fica(bool pix)
    {
        Montar();
        await Receber(25m);

        Estornar();
        TemMarco().Should().BeTrue("o estorno mantém o marco (decisão 2a)");
        if (pix) await Pix(); else await Receber(25m);

        Publicados().Should().Be(1);
        _f.Eventos.Count(e => e.Tipo == QuitacaoPedido.Marco).Should().Be(1);
    }

    [Theory]
    [InlineData(StatusPedidoMapper.Aguardando, "balcao")]
    [InlineData(StatusPedidoMapper.Cancelado, "whatsapp")]
    public async Task Balcao_e_cancelado_nao_quitam_pela_conta(string status, string origem)
    {
        Montar(status, origem);

        await Receber(25m);

        (TemMarco(), Publicados()).Should().Be((false, 0));
        _f.Cobrancas.Should().BeEmpty();
    }

    [Fact]
    public async Task Quitado_historico_nao_quita_pela_conta()
    {
        Montar(StatusPedidoMapper.Entregue);
        _f.Pedido.MarcarQuitadoHistorico(DateTime.UtcNow);

        await Receber(25m);

        (TemMarco(), Publicados()).Should().Be((false, 0));
    }

    [Fact]
    public async Task Pedido_entregue_quita_sem_imprimir()
    {
        Montar(StatusPedidoMapper.Entregue);

        await Receber(25m);

        (TemMarco(), Publicados()).Should().Be((true, 1));
        await _f.ImpressaoRepo.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }

    [Fact]
    public async Task Estorno_da_baixa_nao_deixa_a_troca_de_forma_responder_pedido_ja_pago()
    {
        Montar(total: 50m, naConta: 40m);
        _f.AdicionarPagamento(null, 10m, "dinheiro");
        await Receber(40m);
        _f.Cobrancas.Single().ValorPago.Should().Be(10m);

        Estornar();
        _conta.Status.Should().NotBe(StatusContaFinanceira.Paga);
        var trocar = () => _f.Trocar(saldos: _f.Saldos()).ExecuteAsync(new(_conta.EmpresaId, _f.Pedido.Id, "na_entrega"));

        await trocar.Should().NotThrowAsync("há 40 devidos");
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Falha_na_quitacao_nao_desfaz_a_baixa_e_descarta_o_que_ficou_rastreado(bool pix, bool regraDeDominio)
    {
        // Revisão da PR 4088: a quitação falhar não pode desfazer o Pix (a Efí reenviaria sem fim) nem o recebimento.
        Montar();
        Exception falha = regraDeDominio
            ? new EasyStock.Domain.Exceptions.RegraDeDominioVioladaException("recusa")
            : new InvalidOperationException("outbox fora");
        _f.ImpressaoRepo.When(r => r.AddAsync(Arg.Any<EasyStock.Domain.Entities.Operacao.ImpressaoPendente>(), Arg.Any<CancellationToken>()))
            .Do(_ => throw falha);

        if (pix) (await Pix()).Reconciliado.Should().BeTrue();
        else (await Receber(25m)).Should().NotBeNull();

        _gravadoNaConta.Should().Be(25m, "a baixa foi gravada antes da quitação");
        // O outbox e o marco ficaram só no rastreador, que o descarte limpa; o aviso pós-commit não sai.
        _uow.Received(1).DescartarAlteracoesPendentes();
        await _f.OperacaoEventos.DidNotReceive().PublicarAsync(EventosOperacao.PedidoPago, Arg.Any<Guid>(),
            Arg.Any<PedidoPagoOperacao>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Pedido_de_outra_empresa_nao_e_quitado()
    {
        Montar();
        var alheio = Pedido.Criar(Guid.NewGuid());
        _f.PedidoRepo.GetByIdWithDetailsAsync(_conta.EmpresaId, _f.Pedido.Id).Returns(alheio);
        alheio.Itens.Add(new PedidoItem { Id = Guid.NewGuid(), PedidoId = alheio.Id, Nome = "Massa", Quantidade = 1, PrecoUnitario = 25m, Subtotal = 25m });
        alheio.RecalcularTotal();
        _f.ContasDoSaldo.RecebidoDaContaDoPedidoAsync(alheio.EmpresaId, alheio.Id, Arg.Any<CancellationToken>()).Returns(25m);

        await Pix();

        Publicados().Should().Be(0);
    }

    [Fact]
    public async Task Pix_define_a_empresa_da_conta_antes_de_ler_o_pedido()
    {
        Montar();

        await Pix();

        Received.InOrder(() =>
        {
            _f.Tenant.SetCurrentTenant(_conta.EmpresaId);
            _f.PedidoRepo.GetByIdWithDetailsAsync(_conta.EmpresaId, _f.Pedido.Id);
        });
    }
}
