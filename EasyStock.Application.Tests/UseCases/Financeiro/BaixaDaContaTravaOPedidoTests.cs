using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.UseCases.Financeiro.Pagamentos;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using Microsoft.Extensions.Logging;

namespace EasyStock.Application.Tests.UseCases.Financeiro;

/// <summary>#4032 (A): a baixa da conta gerada de pedido toma a trava do pedido, sempre depois da do Caixa, e decide com o que releu.</summary>
public class BaixaDaContaTravaOPedidoTests
{
    private const string Txid = "cr1234560123456789abcdef01";
    private static readonly Guid Empresa = Guid.NewGuid();
    private static readonly Guid PedidoId = Guid.NewGuid();

    private readonly IContaReceberRepository _contas = Substitute.For<IContaReceberRepository>();
    private readonly ICaixaRepository _caixa = Substitute.For<ICaixaRepository>();
    private readonly IPedidoRepository _pedidos = Substitute.For<IPedidoRepository>();
    private readonly List<MovimentoCaixa> _movimentos = [];
    private readonly List<ContaFinanceiraEvento> _eventos = [];
    private ContaReceber _conta = null!;
    private ParcelaReceber _parcela = null!;

    private void Montar(OrigemContaFinanceira origem = OrigemContaFinanceira.Pedido)
    {
        _conta = ContaReceber.Criar(Empresa, null, Guid.NewGuid(), "Pedido", DateTime.UtcNow,
            origem: origem, origemRefId: PedidoId);
        _parcela = _conta.AdicionarParcela(1, 100m, DateTime.UtcNow.AddDays(10));
        _conta.Emitir();
        _parcela.ContaReceber = _conta;
        _parcela.AssociarPix(Txid, "copia", "qr", DateTime.UtcNow.AddHours(1));
        _contas.GetParcelaWithContaAsync(Empresa, _parcela.Id, Arg.Any<CancellationToken>()).Returns(_parcela);
        _contas.GetParcelaByEfiTxidAsync(Txid, Arg.Any<CancellationToken>()).Returns(_parcela);
        _caixa.AddMovimentoAsync(Arg.Do<MovimentoCaixa>(_movimentos.Add));
        _contas.AddEventoAsync(Arg.Do<ContaFinanceiraEvento>(_eventos.Add), Arg.Any<CancellationToken>());
        _contas.ExisteEventoAposMarcoAsync(Empresa, _conta.Id, TipoEventoContaFinanceira.PixReconciliado,
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(c => _eventos.Any(e => e.Descricao!.Contains(c.ArgAt<string>(3))));
    }

    // O que outra operação gravou enquanto a baixa esperava a trava: só aparece na releitura.
    private void AoReler(Action mudanca) =>
        _contas.When(r => r.RecarregarContaAsync(_conta, Arg.Any<CancellationToken>())).Do(_ => mudanca());

    private void Baixar(decimal valor, string? txid = null) => _parcela.RegistrarPagamento(
        PagamentoParcela.CriarConfirmado(Empresa, TipoLadoFinanceiro.Receber, valor, "pix", DateTime.UtcNow,
            txid is null ? "Manual" : "EfiPix", txid, null, null, null), DateTime.UtcNow);

    private Task<RegistrarPagamentoResult?> Receber(decimal valor) =>
        new RegistrarPagamentoParcelaReceberUseCase(_contas, _caixa,
                Substitute.For<IUnitOfWork>().SetupExecuteInTransactionSemRetry<RegistrarPagamentoResult?>(),
                Substitute.For<ILogger<RegistrarPagamentoParcelaReceberUseCase>>(), _pedidos)
            .ExecuteAsync(new RegistrarPagamentoParcelaReceberCommand(Empresa, _parcela.Id, valor, "pix"));

    private Task<ReconciliarPixResult> Pix(decimal valor = 100m) =>
        new ReconciliarPixParcelaReceberUseCase(_contas, _caixa, Substitute.For<IEfiPixService>(),
                Substitute.For<IUnitOfWork>().SetupExecuteInTransactionSemRetry<ReconciliarPixResult>(),
                Substitute.For<ILogger<ReconciliarPixParcelaReceberUseCase>>(), _pedidos)
            .ExecuteAsync(new ReconciliarPixParcelaReceberCommand(Txid, valor, DateTime.UtcNow));

    private void ConferirOrdemDasTravas() => Received.InOrder(() =>
    {
        _caixa.TravarSaidasAsync(Empresa, _conta.LojaId, Arg.Any<CancellationToken>());
        _pedidos.TravarAsync(Empresa, PedidoId, Arg.Any<CancellationToken>());
        _contas.RecarregarContaAsync(_conta, Arg.Any<CancellationToken>());
    });

    [Fact]
    public async Task Recebimento_manual_toma_caixa_depois_pedido_e_so_entao_rele()
    {
        Montar();

        await Receber(40m);

        ConferirOrdemDasTravas();
    }

    [Fact]
    public async Task Pix_toma_caixa_depois_pedido_e_so_entao_rele()
    {
        Montar();

        await Pix();

        ConferirOrdemDasTravas();
    }

    [Fact]
    public async Task Conta_que_nao_e_de_pedido_nao_trava_pedido()
    {
        Montar(OrigemContaFinanceira.Manual);

        await Receber(40m);
        await Pix(60m);

        await _pedidos.DidNotReceive().TravarAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Pix_aplica_so_o_saldo_relido_e_registra_o_excedente()
    {
        Montar();
        AoReler(() => Baixar(40m));

        var r = await Pix();

        r.Reconciliado.Should().BeTrue(r.Motivo);
        _movimentos.Should().ContainSingle().Which.Valor.Should().Be(60m);
        await _contas.Received(1).AddEventoAsync(
            Arg.Is<ContaFinanceiraEvento>(e => e.Descricao!.Contains("excedente")), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Pix_com_parcela_quitada_registra_o_excedente_uma_vez_e_sem_caixa()
    {
        Montar();
        AoReler(() => { if (_parcela.Saldo > 0m) Baixar(100m); });

        var r = await Pix();

        (r.Reconciliado, r.Motivo).Should().Be((false, "saldo zero"));
        // O job de hora em hora volta com o mesmo txid: nenhum pagamento o grava, só o evento.
        (await Pix()).Motivo.Should().Be("saldo zero");
        _movimentos.Should().BeEmpty();
        _eventos.Should().ContainSingle().Which.Descricao.Should()
            .Contain("excedente de R$").And.Contain("100,00").And.Contain($"(txid={Txid})");
    }

    [Fact]
    public async Task Pix_que_outro_processo_baixou_na_espera_nao_entra_duas_vezes()
    {
        Montar();
        AoReler(() => Baixar(40m, Txid));

        var r = await Pix(40m);

        (r.Reconciliado, r.Motivo).Should().Be((false, "ja reconciliado"));
        _movimentos.Should().BeEmpty();
    }

    [Fact]
    public async Task Pix_de_pedido_cancelado_na_espera_e_barrado_pela_parcela()
    {
        Montar();
        AoReler(() => _conta.Cancelar("Pedido cancelado", null));

        var r = await Pix();

        r.Reconciliado.Should().BeFalse();
        r.Motivo.Should().Contain("cancelada");
        _movimentos.Should().BeEmpty();
    }
}
