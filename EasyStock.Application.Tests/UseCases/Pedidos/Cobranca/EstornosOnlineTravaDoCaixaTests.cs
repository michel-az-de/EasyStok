using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Sales;

namespace EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;

/// <summary>
/// #378: a devolução confirmada pelo provedor é uma saída do Caixa e espera o fechamento em curso, com o Caixa travado
/// antes do pedido (#4032). A reserva não grava no Caixa e roda com o pedido já travado (alteração da comanda):
/// tomar a trava do Caixa ali inverteria a ordem.
/// </summary>
public class EstornosOnlineTravaDoCaixaTests
{
    private readonly CobrancaPedidoFixture _f = new(StatusPedidoMapper.Cancelado);
    private readonly List<string> _ordem = [];
    private readonly List<PedidoEstornoOnline> _estornos = [];
    private readonly Guid _pagamentoId;
    private readonly EstornosOnlineService _servico;

    public EstornosOnlineTravaDoCaixaTests()
    {
        _f.AdicionarPagamento("MP-1", 25m, metodo: "pix");
        _pagamentoId = _f.Pedido.Pagamentos.Single(p => p.Referencia == "MP-1").Id;
        _f.PedidoRepo.ListarEstornosManuaisAsync(_f.EmpresaId, _f.Pedido.Id, Arg.Any<CancellationToken>())
            .Returns(new List<PedidoEstornoManual>());
        _f.Estornos.RecebimentosAsync(_f.EmpresaId, _f.Pedido.Id, Arg.Any<CancellationToken>())
            .Returns(new List<RecebimentoOnline> { new(_pagamentoId, Guid.NewGuid(), "987", 25m, "pix", _f.Relogio.Agora, null, false) });
        _f.Estornos.ListarAsync(_f.EmpresaId, _f.Pedido.Id, Arg.Any<CancellationToken>()).Returns(_ => _estornos.ToList());
        _f.Estornos.When(r => r.AdicionarAsync(Arg.Any<PedidoEstornoOnline>(), Arg.Any<CancellationToken>()))
            .Do(ci => _estornos.Add(ci.Arg<PedidoEstornoOnline>()));
        _f.Uow.SetupExecuteInTransactionSemRetry<PedidoEstornoOnline>().SetupExecuteInTransactionSemRetry<bool>();

        _f.CaixaRepo.When(c => c.TravarSaidasAsync(_f.EmpresaId, Arg.Any<Guid?>(), Arg.Any<CancellationToken>())).Do(_ => _ordem.Add("caixa"));
        _f.PedidoRepo.When(p => p.TravarAsync(_f.EmpresaId, _f.Pedido.Id, Arg.Any<CancellationToken>())).Do(_ => _ordem.Add("pedido"));
        _f.CaixaRepo.When(c => c.AddMovimentoAsync(Arg.Any<MovimentoCaixa>())).Do(_ => _ordem.Add("saida"));
        _servico = new EstornosOnlineService(_f.PedidoRepo, _f.Estornos, _f.CobrancaRepo, _f.MpClient, _f.CaixaRepo, _f.Uow,
            _f.Tenant, _f.Relogio, _f.Saldos());
    }

    private SolicitarEstornoOnlineInput Entrada => new(_f.EmpresaId, _f.Pedido.Id, Guid.NewGuid(), _pagamentoId, 25m,
        "Desistência", Guid.NewGuid(), "Dona", NivelAcesso.Admin);

    private static EstornoMercadoPagoResult Aprovado => new("555", 25m, "approved", "987");

    private PagamentoMercadoPago Pagamento(string status, decimal devolvido) =>
        new("987", status, null, _f.Pedido.Id.ToString(), 25m, _f.Relogio.Agora, "pix", "bank_transfer", devolvido);

    [Fact]
    public async Task Devolucao_aprovada_trava_o_caixa_antes_do_pedido_e_so_entao_lanca_a_saida()
    {
        _f.MpClient.ConsultarPagamentoAsync("987", Arg.Any<CancellationToken>()).Returns(Pagamento(PagamentoMercadoPago.Approved, 0m));
        _f.MpClient.ListarEstornosAsync("987", Arg.Any<CancellationToken>()).Returns(new List<EstornoMercadoPagoResult>());
        _f.MpClient.EstornarAsync("987", 25m, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Aprovado);

        (await _servico.SolicitarAsync(Entrada)).Situacao.Should().Be(PedidoEstornoOnline.Confirmado);

        _ordem.TakeLast(3).Should().Equal("caixa", "pedido", "saida");
    }

    [Fact]
    public async Task Devolucao_importada_do_provedor_tambem_trava_o_caixa_antes_do_pedido()
    {
        _f.MpClient.ListarEstornosAsync("987", Arg.Any<CancellationToken>()).Returns(new List<EstornoMercadoPagoResult> { Aprovado });

        (await _servico.SincronizarPagamentoAsync(Pagamento(PagamentoMercadoPago.Approved, 25m))).Should().BeTrue();

        _ordem.Should().Equal("caixa", "pedido", "saida");
    }

    [Fact]
    public async Task Contestacao_confirmada_tambem_trava_o_caixa_antes_do_pedido()
    {
        _f.MpClient.ListarEstornosAsync("987", Arg.Any<CancellationToken>()).Returns(new List<EstornoMercadoPagoResult>());

        (await _servico.SincronizarPagamentoAsync(Pagamento(PagamentoMercadoPago.ChargedBack, 0m))).Should().BeTrue();

        _ordem.TakeLast(3).Should().Equal("caixa", "pedido", "saida");
    }

    [Fact]
    public async Task Reserva_nao_toma_a_trava_do_caixa()
    {
        await _servico.ReservarAsync(Entrada);

        _ordem.Should().Equal("pedido");
    }
}
