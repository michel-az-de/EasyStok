using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Sales;

namespace EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;

/// <summary>
/// #3888: a consulta de devolução manual mostra o mesmo teto que o registro aceita quando há cupom convertido.
/// </summary>
public class ConsultarEstornosManuaisCupomTests
{
    private static (CobrancaPedidoFixture F, List<PedidoEstornoManual> Estornos) Montar(string status, decimal cupom = 0m)
    {
        var f = new CobrancaPedidoFixture(status);
        var estornos = new List<PedidoEstornoManual>();
        f.PedidoRepo.ListarEstornosManuaisAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>())
            .Returns(_ => estornos.ToList());
        f.PedidoRepo.When(r => r.AdicionarEstornoManualAsync(Arg.Any<PedidoEstornoManual>()))
            .Do(ci => estornos.Add(ci.Arg<PedidoEstornoManual>()));
        f.Creditos.TotaisDoPedidoAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>()).Returns((cupom, 0m));
        f.Uow.SetupExecuteInTransactionSemRetry<PedidoEstornoManual>();
        return (f, estornos);
    }

    private static ConsultarEstornosManuaisUseCase Consulta(CobrancaPedidoFixture f) =>
        new(f.PedidoRepo, f.CobrancaRepo, f.Saldos());

    private static RegistrarEstornoManualUseCase Registro(CobrancaPedidoFixture f) =>
        new(f.PedidoRepo, f.CobrancaRepo, f.CaixaRepo, f.Uow, f.Relogio, f.Saldos());

    private static RegistrarEstornoManualInput Devolver(CobrancaPedidoFixture f, Guid pagamentoId, decimal valor) =>
        new(f.EmpresaId, f.Pedido.Id, Guid.NewGuid(), pagamentoId, valor, "dinheiro", "Desistência", null, true,
            Guid.NewGuid(), "Dona", NivelAcesso.Admin);

    private static decimal DisponivelDe(EstornosManuaisResult r, Guid pagamentoId) =>
        r.Pagamentos.Single(p => p.Id == pagamentoId).Disponivel;

    /// <summary>Pedido com dois dinheiros manuais (60 e 40) e R$ 60 convertidos em cupom: o pedido devolve só R$ 40.</summary>
    private static (CobrancaPedidoFixture F, Guid A, Guid B) ComDoisDinheirosECupom(string status = StatusPedidoMapper.AguardandoPagamento)
    {
        var (f, _) = Montar(status, cupom: 60m);
        f.AdicionarPagamento(null, 60m, metodo: "dinheiro");
        f.AdicionarPagamento(null, 40m, metodo: "dinheiro");
        return (f, f.Pedido.Pagamentos.ElementAt(0).Id, f.Pedido.Pagamentos.ElementAt(1).Id);
    }

    [Fact]
    public async Task Com_cupom_cada_dinheiro_mostra_o_teto_do_pedido_e_a_releitura_reduz_o_outro()
    {
        var (f, a, b) = ComDoisDinheirosECupom();

        var antes = await Consulta(f).ExecuteAsync(f.EmpresaId, f.Pedido.Id);
        DisponivelDe(antes, a).Should().Be(40m);
        DisponivelDe(antes, b).Should().Be(40m);

        await Registro(f).ExecuteAsync(Devolver(f, a, 40m));

        var depois = await Consulta(f).ExecuteAsync(f.EmpresaId, f.Pedido.Id);
        DisponivelDe(depois, a).Should().Be(0m);
        DisponivelDe(depois, b).Should().Be(0m);
    }

    [Fact]
    public async Task O_disponivel_mostrado_e_aceito_e_um_centavo_acima_e_recusado_com_409()
    {
        var (f, a, _) = ComDoisDinheirosECupom();
        var disponivel = DisponivelDe(await Consulta(f).ExecuteAsync(f.EmpresaId, f.Pedido.Id), a);

        (await Registro(f).ExecuteAsync(Devolver(f, a, disponivel))).Valor.Should().Be(disponivel);

        var (g, ga, _) = ComDoisDinheirosECupom();
        (await FluentActions.Invoking(() => Registro(g).ExecuteAsync(Devolver(g, ga, disponivel + 0.01m)))
            .Should().ThrowAsync<CobrancaPedidoConflitoException>())
            .Which.Codigo.Should().Be("valor_ja_destinado");
    }

    [Fact]
    public async Task Pedido_ativo_com_cupom_limita_o_disponivel_sem_devolucao_automatica()
    {
        var (f, a, b) = ComDoisDinheirosECupom(StatusPedidoMapper.AguardandoPagamento);

        var r = await Consulta(f).ExecuteAsync(f.EmpresaId, f.Pedido.Id);

        DisponivelDe(r, a).Should().Be(40m);
        DisponivelDe(r, b).Should().Be(40m);
        r.ADevolver.Should().Be(0m);
    }

    [Fact]
    public async Task Estorno_online_pendente_reserva_o_dinheiro_e_entra_no_teto()
    {
        // Dinheiro 70 e cartão 30 (pago online, estorno pendente de 30); R$ 20 viraram cupom: sobram R$ 50.
        var (f, _) = Montar(StatusPedidoMapper.AguardandoPagamento, cupom: 20m);
        f.AdicionarPagamento(null, 70m, metodo: "dinheiro");
        f.AdicionarPagamento("MP-1", 30m, metodo: "cartao");
        var cartao = f.Pedido.Pagamentos.ElementAt(1);
        cartao.RegistradoPorNome = "Mercado Pago";
        f.Estornos.ListarAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>()).Returns(new List<PedidoEstornoOnline>
        {
            new() { PagamentoId = cartao.Id, Valor = 30m, Situacao = PedidoEstornoOnline.Pendente },
        });

        var r = await Consulta(f).ExecuteAsync(f.EmpresaId, f.Pedido.Id);

        DisponivelDe(r, f.Pedido.Pagamentos.ElementAt(0).Id).Should().Be(50m);
        DisponivelDe(r, cartao.Id).Should().Be(0m);
    }

    [Fact]
    public async Task Pagamento_ifood_no_pedido_com_cupom_tira_a_parte_do_ifood_do_teto()
    {
        // Dinheiro 40 e iFood 60; R$ 30 viraram cupom: o iFood devolve os 60 e a loja só tem R$ 10 a devolver.
        var (f, _) = Montar(StatusPedidoMapper.AguardandoPagamento, cupom: 30m);
        f.AdicionarPagamento(null, 40m, metodo: "dinheiro");
        f.AdicionarPagamento("IFOOD-1", 60m, metodo: "ifood");
        var dinheiro = f.Pedido.Pagamentos.ElementAt(0).Id;

        var r = await Consulta(f).ExecuteAsync(f.EmpresaId, f.Pedido.Id);

        DisponivelDe(r, dinheiro).Should().Be(10m);
    }

    [Fact]
    public async Task Sem_cupom_o_disponivel_continua_valor_menos_devolvido()
    {
        var (f, _) = Montar(StatusPedidoMapper.AguardandoPagamento);
        f.AdicionarPagamento(null, 60m, metodo: "dinheiro");
        f.AdicionarPagamento(null, 40m, metodo: "dinheiro");
        var a = f.Pedido.Pagamentos.ElementAt(0).Id;
        var b = f.Pedido.Pagamentos.ElementAt(1).Id;

        var r = await Consulta(f).ExecuteAsync(f.EmpresaId, f.Pedido.Id);
        DisponivelDe(r, a).Should().Be(60m);
        DisponivelDe(r, b).Should().Be(40m);

        await Registro(f).ExecuteAsync(Devolver(f, a, 10m));
        var depois = await Consulta(f).ExecuteAsync(f.EmpresaId, f.Pedido.Id);
        DisponivelDe(depois, a).Should().Be(50m);
        DisponivelDe(depois, b).Should().Be(40m);
    }
}
