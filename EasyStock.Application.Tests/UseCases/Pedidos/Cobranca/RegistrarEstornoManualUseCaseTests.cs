using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.Tests.Services.Pedidos;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Sales;

namespace EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;

/// <summary>
/// #1686 (item 10): devolução em dinheiro não tem comprovante; exigir referência obrigava a inventar
/// um texto. Nos outros meios (Pix direto, cartão, transferência) a referência continua obrigatória.
/// </summary>
public class RegistrarEstornoManualUseCaseTests
{
    private static RegistrarEstornoManualInput Entrada(CobrancaPedidoFixture f, string metodo, string? referencia) =>
        new(f.EmpresaId, f.Pedido.Id, Guid.NewGuid(), f.Pedido.Pagamentos.Single().Id, 10m, metodo, "Desistência",
            referencia, true, Guid.NewGuid(), "Dona", NivelAcesso.Admin);

    private static (CobrancaPedidoFixture F, RegistrarEstornoManualUseCase Caso) Montar()
    {
        var f = new CobrancaPedidoFixture(StatusPedidoMapper.Cancelado);
        f.AdicionarPagamento(referencia: null);
        f.PedidoRepo.ListarEstornosManuaisAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>())
            .Returns(new List<PedidoEstornoManual>());
        f.Uow.SetupExecuteInTransactionSemRetry<PedidoEstornoManual>();
        return (f, new RegistrarEstornoManualUseCase(f.PedidoRepo, f.CobrancaRepo, f.CaixaRepo, f.Uow, f.Relogio, SaldoComBaixaDaConta.SemEstorno()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Devolucao_em_dinheiro_registra_sem_referencia(string? referencia)
    {
        var (f, caso) = Montar();

        var estorno = await caso.ExecuteAsync(Entrada(f, "dinheiro", referencia));

        estorno.Referencia.Should().BeEmpty();
        estorno.Metodo.Should().Be("dinheiro");
        await f.PedidoRepo.Received(1).AdicionarEstornoManualAsync(Arg.Any<PedidoEstornoManual>());
        await f.Uow.Received(1).CommitAsync();
    }

    [Theory]
    [InlineData("pix")]
    [InlineData("transferencia")]
    [InlineData("credito")]
    public async Task Outros_meios_continuam_exigindo_referencia(string metodo)
    {
        var (f, caso) = Montar();

        await FluentActions.Invoking(() => caso.ExecuteAsync(Entrada(f, metodo, "  ")))
            .Should().ThrowAsync<UseCaseValidationException>().WithMessage("*comprovante ou referência*");
        await f.Uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task Devolucao_em_dinheiro_repetida_sem_referencia_devolve_o_mesmo_registro()
    {
        var (f, caso) = Montar();
        var entrada = Entrada(f, "dinheiro", null);
        var primeiro = await caso.ExecuteAsync(entrada);
        f.PedidoRepo.ListarEstornosManuaisAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>())
            .Returns(new List<PedidoEstornoManual> { primeiro });

        var repetido = await caso.ExecuteAsync(entrada);

        repetido.Should().BeSameAs(primeiro);
    }

    // #378: a devolução é uma saída do Caixa, então espera o fechamento em curso. Caixa sempre antes do pedido (#4032).
    [Fact]
    public async Task Devolucao_trava_o_caixa_antes_do_pedido_e_ve_o_fechamento_que_esperou()
    {
        var (f, caso) = Montar();
        var ordem = new List<string>();
        FechamentoCaixa? fechamento = null;
        f.CaixaRepo.GetFechamentoDoDiaAsync(f.EmpresaId, Arg.Any<DateOnly>(), Arg.Any<Guid?>()).Returns(_ => fechamento);
        f.CaixaRepo.When(c => c.TravarSaidasAsync(f.EmpresaId, Arg.Any<Guid?>(), Arg.Any<CancellationToken>())).Do(_ =>
        {
            ordem.Add("caixa");
            fechamento = FechamentoCaixa.Criar(f.EmpresaId, DateOnly.FromDateTime(CobrancaPedidoFixture.Agora), 0m, 0m, 0m, 0m, 0m);
        });
        f.PedidoRepo.When(p => p.TravarAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>())).Do(_ => ordem.Add("pedido"));

        await FluentActions.Invoking(() => caso.ExecuteAsync(Entrada(f, "dinheiro", null)))
            .Should().ThrowAsync<UseCaseValidationException>().WithMessage("*já foi fechado*");

        ordem.Should().Equal("caixa", "pedido");
        await f.CaixaRepo.DidNotReceive().AddMovimentoAsync(Arg.Any<MovimentoCaixa>());
    }

    [Fact]
    public async Task Pagamento_ifood_nao_se_devolve_na_mao_e_responde_409_com_codigo_proprio()
    {
        var (f, caso) = Montar();
        f.Pedido.Pagamentos.Clear();
        f.AdicionarPagamento("IFOOD-123", 25m, metodo: "ifood");

        var chamada = () => caso.ExecuteAsync(Entrada(f, "dinheiro", null));

        (await chamada.Should().ThrowAsync<CobrancaPedidoConflitoException>())
            .Which.Codigo.Should().Be("estorno_ifood");
        await f.Uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task Com_ifood_e_cupom_a_loja_so_devolve_o_que_ainda_e_dela()
    {
        // iFood 60 + dinheiro 40, e R$ 30 viraram cupom: o iFood devolve os 60 e a loja só tem R$ 10 a devolver.
        var (f, _) = Montar();
        f.Pedido.Pagamentos.Clear();
        f.AdicionarPagamento("IFOOD-1", 60m, metodo: "ifood");
        f.AdicionarPagamento(null, 40m, metodo: "dinheiro");
        var creditos = Substitute.For<ICreditoClienteComandaRepository>();
        creditos.TotaisDoPedidoAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>()).Returns((30m, 0m));
        var caso = new RegistrarEstornoManualUseCase(f.PedidoRepo, f.CobrancaRepo, f.CaixaRepo, f.Uow, f.Relogio,
            new SaldoFinanceiroPedido(f.PedidoRepo, Substitute.For<IEstornoOnlineRepository>(), creditos, Substitute.For<IContaReceberRepository>()));
        var dinheiro = f.Pedido.Pagamentos.Single(p => p.Metodo == "dinheiro").Id;
        RegistrarEstornoManualInput Devolver(decimal valor) => new(f.EmpresaId, f.Pedido.Id, Guid.NewGuid(), dinheiro, valor,
            "dinheiro", "Desistência", null, true, Guid.NewGuid(), "Dona", NivelAcesso.Admin);

        (await FluentActions.Invoking(() => caso.ExecuteAsync(Devolver(40m))).Should().ThrowAsync<CobrancaPedidoConflitoException>())
            .Which.Codigo.Should().Be("valor_ja_destinado");
        (await caso.ExecuteAsync(Devolver(10m))).Valor.Should().Be(10m);
    }

    [Fact]
    public async Task Depois_do_ifood_devolver_os_60_a_loja_devolve_os_40_em_dinheiro()
    {
        // C2-1: a devolucao do iFood gravada como estorno nao pode ser descontada duas vezes do teto da loja.
        var (f, _) = Montar();
        f.Pedido.Pagamentos.Clear();
        f.AdicionarPagamento("IFOOD-1", 60m, metodo: "ifood");
        f.AdicionarPagamento(null, 40m, metodo: "dinheiro");
        var ifood = f.Pedido.Pagamentos.Single(p => p.Metodo == "ifood").Id;
        f.PedidoRepo.ListarEstornosManuaisAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>())
            .Returns(new List<PedidoEstornoManual> { new() { Id = Guid.NewGuid(), PedidoId = f.Pedido.Id, PagamentoId = ifood, Valor = 60m } });
        var online = Substitute.For<IEstornoOnlineRepository>();
        online.ListarAsync(default, default, default).ReturnsForAnyArgs([]);
        online.RecebimentosAsync(default, default, default).ReturnsForAnyArgs([]);
        var creditos = Substitute.For<ICreditoClienteComandaRepository>();
        creditos.TotaisDoPedidoAsync(default, default, default).ReturnsForAnyArgs((0m, 0m));
        var caso = new RegistrarEstornoManualUseCase(f.PedidoRepo, f.CobrancaRepo, f.CaixaRepo, f.Uow, f.Relogio,
            new SaldoFinanceiroPedido(f.PedidoRepo, online, creditos, Substitute.For<IContaReceberRepository>()));
        var dinheiro = f.Pedido.Pagamentos.Single(p => p.Metodo == "dinheiro").Id;

        var estorno = await caso.ExecuteAsync(new(f.EmpresaId, f.Pedido.Id, Guid.NewGuid(), dinheiro, 40m,
            "dinheiro", "Desistência", null, true, Guid.NewGuid(), "Dona", NivelAcesso.Admin));

        estorno.Valor.Should().Be(40m);
    }
}
