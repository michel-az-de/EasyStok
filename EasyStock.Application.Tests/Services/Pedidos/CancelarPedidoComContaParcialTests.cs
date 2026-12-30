using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Application.Tests.Services.Pedidos;

/// <summary>
/// #3776 e #4031: cancelar o pedido encerra a conta a receber dele no que ja entrou pela baixa (a baixa nao e pagamento do
/// pedido, #3802): parcela com baixa fecha no recebido, as demais cancelam, a conta nao segue cobrando o resto.
/// </summary>
public class CancelarPedidoComContaParcialTests
{
    private static readonly Guid Usuario = Guid.NewGuid();

    private sealed class Cenario
    {
        public Guid EmpresaId { get; } = Guid.NewGuid();
        public Pedido Pedido { get; }
        public ContaReceber Conta { get; }
        public IContaReceberRepository Repo { get; } = Substitute.For<IContaReceberRepository>();
        public List<ContaFinanceiraEvento> Eventos { get; } = [];

        public Cenario()
        {
            Pedido = Pedido.Criar(EmpresaId, null, Guid.NewGuid(), "web");
            Conta = ContaReceber.Criar(EmpresaId, null, Guid.NewGuid(), "Pedido", DateTime.UtcNow,
                origem: OrigemContaFinanceira.Pedido, origemRefId: Pedido.Id);
            Repo.GetByOrigemAsync(EmpresaId, OrigemContaFinanceira.Pedido, Pedido.Id, Arg.Any<CancellationToken>()).Returns(Conta);
            Repo.AddEventoAsync(Arg.Do<ContaFinanceiraEvento>(Eventos.Add), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        }

        public ILogger<EfeitosCancelamentoPedido> Log { get; } = Substitute.For<ILogger<EfeitosCancelamentoPedido>>();

        public int AvisosDeFechamento => Log.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(ILogger.Log)
            && c.GetArguments()[2]!.ToString()!.Contains("fecha nesse valor"));

        public ParcelaReceber Parcela(int numero, decimal valor, decimal baixa = 0m)
        {
            var parcela = Conta.AdicionarParcela(numero, valor, DateTime.UtcNow.AddDays(numero));
            Conta.Emitir();
            Baixar(parcela, baixa);
            return parcela;
        }

        public void Baixar(ParcelaReceber parcela, decimal baixa)
        {
            if (baixa > 0m)
                parcela.RegistrarPagamento(
                    PagamentoParcela.CriarConfirmado(EmpresaId, TipoLadoFinanceiro.Receber, baixa, "pix", DateTime.UtcNow), DateTime.UtcNow);
        }

        public Task<EfeitosCancelamentoPedido.Resultado> CancelarAsync(string? motivo = "cliente desistiu")
        {
            Pedido.Cancelar();
            var efeitos = new EfeitosCancelamentoPedido(Repo, Substitute.For<IVagaOcupadaRepository>(), Log, SaldoComBaixaDaConta.SemEstorno(contas: Repo));
            return efeitos.AplicarAsync(Pedido, motivo, Usuario);
        }
    }

    [Fact]
    public async Task Conta_com_parcela_parcialmente_paga_fecha_no_recebido_e_nao_segue_cobrando()
    {
        var c = new Cenario();
        var parcela = c.Parcela(1, 100m, baixa: 30m);
        parcela.Status.Should().Be(StatusParcela.ParcialmentePaga);

        var r = await c.CancelarAsync();

        parcela.Status.Should().Be(StatusParcela.Paga);
        parcela.Valor.Should().Be(30m);
        c.Conta.Status.Should().Be(StatusContaFinanceira.Paga);
        c.Conta.Pendente.Should().Be(0m);
        r.ContaCancelada.Should().BeFalse("a conta tem baixa: fecha no recebido, nao cancela");
        r.Aviso.Should().Contain(30m.ToString("C", Cultura.PtBr));
        await c.Repo.Received(1).UpdateAsync(c.Conta, Arg.Any<CancellationToken>());
        var evento = c.Eventos.Should().ContainSingle(e => e.TipoEvento == TipoEventoContaFinanceira.ParcelaAjustada).Subject;
        evento.UsuarioId.Should().Be(Usuario);
        evento.Descricao.Should().Contain("cliente desistiu", "o motivo original do pedido fica na trilha da conta");
    }

    [Fact]
    public async Task Conta_sem_baixa_e_cancelada_com_o_motivo_do_pedido_cancelado()
    {
        var c = new Cenario();
        var parcela = c.Parcela(1, 100m);

        var r = await c.CancelarAsync();

        r.ContaCancelada.Should().BeTrue();
        r.Aviso.Should().BeNull();
        parcela.Status.Should().Be(StatusParcela.Cancelada);
        c.Conta.Status.Should().Be(StatusContaFinanceira.Cancelada);
        c.Conta.MotivoCancelamento.Should().Be(ContaReceberDoPedido.MotivoPedidoCancelado);
        c.Conta.CanceladaPorUserId.Should().Be(Usuario);
        c.Eventos.Should().ContainSingle(e => e.TipoEvento == TipoEventoContaFinanceira.Cancelada && e.UsuarioId == Usuario
            && e.Descricao!.Contains("cliente desistiu"));
    }

    [Fact]
    public async Task Conta_ja_paga_pelo_cliente_fica_intacta_e_avisa()
    {
        var c = new Cenario();
        var parcela = c.Parcela(1, 100m, baixa: 100m);
        parcela.Status.Should().Be(StatusParcela.Paga);
        c.Conta.AtualizarStatusPorParcelas();

        var r = await c.CancelarAsync();

        c.Conta.Status.Should().Be(StatusContaFinanceira.Paga);
        parcela.Valor.Should().Be(100m);
        r.ContaCancelada.Should().BeFalse();
        r.Aviso.Should().Contain(100m.ToString("C", Cultura.PtBr));
        await c.Repo.DidNotReceive().UpdateAsync(Arg.Any<ContaReceber>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Conta_com_uma_parcela_quitada_e_outra_aberta_fecha_no_quitado_e_cancela_a_aberta()
    {
        var c = new Cenario();
        var quitada = c.Conta.AdicionarParcela(1, 50m, DateTime.UtcNow.AddDays(1));
        var aberta = c.Conta.AdicionarParcela(2, 50m, DateTime.UtcNow.AddDays(5));
        c.Conta.Emitir();
        c.Baixar(quitada, 50m);
        quitada.Status.Should().Be(StatusParcela.Paga);

        var r = await c.CancelarAsync();

        r.ContaCancelada.Should().BeFalse();
        r.Aviso.Should().Contain(50m.ToString("C", Cultura.PtBr));
        quitada.Status.Should().Be(StatusParcela.Paga);
        aberta.Status.Should().Be(StatusParcela.Cancelada);
        c.Conta.Status.Should().Be(StatusContaFinanceira.Paga);
        c.Conta.ValorTotal.Should().Be(50m);
        await c.Repo.Received(1).UpdateAsync(c.Conta, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Pix_do_resto_sai_da_parcela_e_volta_para_remover_na_efi_depois_do_commit()
    {
        var c = new Cenario();
        var parcela = c.Parcela(1, 100m, baixa: 40m);
        parcela.AssociarPix("txid-resto", "copia", "qr", DateTime.UtcNow.AddHours(1));

        var r = await c.CancelarAsync();

        parcela.EfiTxid.Should().BeNull();
        r.CobrancasPixARemover.Should().ContainSingle().Which.Should().Be(new EasyStock.Application.UseCases.Financeiro.Pagamentos.CobrancaPixObsoleta(c.EmpresaId, parcela.Id, "txid-resto"));
        c.Eventos.Should().Contain(e => e.TipoEvento == TipoEventoContaFinanceira.PixLimpado);
    }

    // #4032 (E): o log só afirma o fechamento quando a conta mudou e ficou Paga.
    [Theory]
    [InlineData(30, 1)]
    [InlineData(100, 0)]
    public async Task Log_de_fechamento_so_sai_quando_a_conta_fecha_agora(int baixa, int esperado)
    {
        var c = new Cenario();
        c.Parcela(1, 100m, baixa);
        c.Conta.AtualizarStatusPorParcelas(); // com 100 a conta já chega Paga e nada muda no cancelamento

        await c.CancelarAsync();

        c.AvisosDeFechamento.Should().Be(esperado);
    }

    [Fact]
    public async Task Pix_da_parcela_cancelada_sem_baixa_tambem_e_retirado()
    {
        var c = new Cenario();
        var parcela = c.Parcela(1, 100m);
        parcela.AssociarPix("txid-aberto", "copia", "qr", DateTime.UtcNow.AddHours(1));

        var r = await c.CancelarAsync();

        r.CobrancasPixARemover.Should().ContainSingle(p => p.Txid == "txid-aberto" && p.EmpresaId == c.EmpresaId);
    }

    [Fact]
    public async Task Pedido_ainda_nao_cancelado_nao_encerra_a_conta()
    {
        var c = new Cenario();
        c.Parcela(1, 100m, baixa: 30m);
        var efeitos = new EfeitosCancelamentoPedido(c.Repo, Substitute.For<IVagaOcupadaRepository>(),
            NullLogger<EfeitosCancelamentoPedido>.Instance, SaldoComBaixaDaConta.SemEstorno());

        var act = () => efeitos.AplicarAsync(c.Pedido, "x", null);

        await act.Should().ThrowAsync<InvalidOperationException>();
        await c.Repo.DidNotReceive().UpdateAsync(Arg.Any<ContaReceber>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Conta_de_outra_empresa_nao_e_tocada()
    {
        var c = new Cenario();
        c.Parcela(1, 100m, baixa: 30m);
        var outra = new Cenario();
        outra.Parcela(1, 100m);

        await outra.CancelarAsync();

        c.Conta.Status.Should().NotBe(StatusContaFinanceira.Cancelada);
        c.Conta.Parcelas.Single().Status.Should().Be(StatusParcela.ParcialmentePaga);
        await c.Repo.DidNotReceive().UpdateAsync(Arg.Any<ContaReceber>(), Arg.Any<CancellationToken>());
    }
}
